using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

/// <summary>Cópias isoladas e integração, com um repositório git temporário e o agente a fingir.</summary>
public sealed class IsolatedCopyTests
{
    private sealed class Scene(TestHub hub, TestRunner runner, string team) : IAsyncDisposable
    {
        public TestHub Hub => hub;
        public string Repo { get; } = Path.Combine(hub.Folder, "repo");
        public string Copies { get; } = Path.Combine(hub.Folder, "dev", ".worktrees", "demo");

        public static async Task<Scene> Start()
        {
            var hub = await TestHub.Start();
            await hub.CreateAccount();
            var pair = await hub.PairTeam();
            var options = TestRunner.WriteLocalData(hub);
            var settings = Path.Combine(options.DataRoot, "settings.json");
            var devRoot = JsonSerializer.Serialize(Path.Combine(hub.Folder, "dev"));
            File.WriteAllText(settings, $$"""{ "devRoot": {{devRoot}}, "docsDirs": ["docs", ""] }""");
            var repo = Path.Combine(hub.Folder, "repo");
            File.WriteAllText(Path.Combine(repo, "docs", "tasks", "003-other.md"), "---\nid: 003\ntitle: Other task\nstatus: pronta\n---\nBody");
            File.WriteAllText(Path.Combine(repo, "shared.txt"), "start\n");
            Git(repo, "init", "-b", "main");
            Commit(repo, "Start");
            var runner = await TestRunner.Start(hub, pair, options);
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
            return new Scene(hub, runner, pair.TeamId);
        }

        public Task<HttpResponseMessage> Request(StartSessionRequest request) => hub.Http.PostAsJsonAsync($"/api/teams/{team}/sessions", request);

        public async Task<LaunchPreview> Preview(StartSessionRequest request) => await Read<LaunchPreview>(await hub.Http.PostAsJsonAsync($"/api/teams/{team}/sessions/preview", request));

        public async Task<SessionInfo> StartTask(string file) => await Read<SessionInfo>(await Request(new("demo", SessionKind.Task, "fake", "default", file, Isolated: true)));

        public async Task Stop(string id)
        {
            (await hub.Http.PostAsync($"/api/teams/{team}/sessions/{id}/stop", null)).EnsureSuccessStatusCode();
            await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == id && s.Status == SessionStatus.Ended));
        }

        public Task<HttpResponseMessage> Merge(string id) => hub.Http.PostAsync($"/api/teams/{team}/sessions/{id}/copy/merge", null);
        public Task<HttpResponseMessage> Remove(string id, bool force) => hub.Http.PostAsJsonAsync($"/api/teams/{team}/sessions/{id}/copy/remove", new { force });
        public async Task<CopyDetail> Detail(string id) => await Read<CopyDetail>(await hub.Http.GetAsync($"/api/teams/{team}/sessions/{id}/copy"));

        public async ValueTask DisposeAsync()
        {
            await runner.DisposeAsync();
            // O git marca os objectos como só de leitura, e assim a pasta não se apagava.
            foreach (var file in Directory.EnumerateFiles(hub.Folder, "*", SearchOption.AllDirectories).Where(f => f.Contains(".git")))
                File.SetAttributes(file, FileAttributes.Normal);
            await hub.DisposeAsync();
        }
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    private static string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. arguments])
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return output.Trim();
    }

    private static void Commit(string folder, string message)
    {
        // O runner faz merges neste repositório: precisa de um autor, mesmo num PC sem git configurado.
        Git(folder, "config", "user.name", "Test");
        Git(folder, "config", "user.email", "test@example.com");
        Git(folder, "add", "-A");
        Git(folder, "commit", "-m", message);
    }

    [Fact]
    public async Task Two_agents_work_apart_and_their_work_is_integrated()
    {
        await using var scene = await Scene.Start();
        var first = await scene.StartTask("001-ready.md");
        var second = await scene.StartTask("003-other.md");
        Assert.Equal(new IsolatedCopy("orch/001-ready", "main"), first.Copy);
        Assert.Equal(new IsolatedCopy("orch/003-other", "main"), second.Copy);
        var (a, b) = (Path.Combine(scene.Copies, "001-ready"), Path.Combine(scene.Copies, "003-other"));
        Assert.Equal("orch/001-ready", Git(a, "branch", "--show-current"));

        File.WriteAllText(Path.Combine(a, "first.txt"), "first");
        Commit(a, "First work");
        File.WriteAllText(Path.Combine(b, "second.txt"), "second");
        Assert.False(File.Exists(Path.Combine(b, "first.txt")));
        Assert.False(File.Exists(Path.Combine(scene.Repo, "first.txt")));
        Assert.Equal("", Git(scene.Repo, "status", "--porcelain"));

        // Com o agente a trabalhar, nada se integra nem se apaga.
        await Refused(await scene.Merge(first.Id), HttpStatusCode.Conflict, ErrorCodes.CopyBusy);
        await Refused(await scene.Remove(first.Id, true), HttpStatusCode.Conflict, ErrorCodes.CopyBusy);
        await scene.Stop(first.Id);

        var detail = await scene.Detail(first.Id);
        Assert.EndsWith("First work", Assert.Single(detail.Commits));
        Assert.Equal(["A\tfirst.txt"], detail.Files);
        Assert.Empty(detail.Uncommitted);
        Assert.False(detail.MainHasChanges);

        // O repositório principal com alterações por commitar fica intocado.
        File.WriteAllText(Path.Combine(scene.Repo, "shared.txt"), "mine\n");
        await Refused(await scene.Merge(first.Id), HttpStatusCode.Conflict, ErrorCodes.MainHasChanges);
        Assert.False(File.Exists(Path.Combine(scene.Repo, "first.txt")));
        Git(scene.Repo, "checkout", "--", "shared.txt");

        Git(scene.Repo, "checkout", "-b", "elsewhere");
        await Refused(await scene.Merge(first.Id), HttpStatusCode.Conflict, ErrorCodes.MainOnAnotherBranch);
        Git(scene.Repo, "checkout", "main");

        var merged = await Read<SessionInfo>(await scene.Merge(first.Id));
        Assert.NotNull(merged.Copy!.MergedAt);
        Assert.True(File.Exists(Path.Combine(scene.Repo, "first.txt")));
        Assert.Empty((await scene.Detail(first.Id)).Commits);

        // Integrada: apaga-se sem segunda confirmação, e já não se retoma.
        var removed = await Read<SessionInfo>(await scene.Remove(first.Id, false));
        Assert.True(removed.Copy!.Removed);
        Assert.False(removed.CanResume);
        Assert.False(Directory.Exists(a));
        Assert.Equal("", Git(scene.Repo, "branch", "--list", "orch/001-ready"));

        // Trabalho por commitar também conta como trabalho por integrar.
        await scene.Stop(second.Id);
        await Refused(await scene.Remove(second.Id, false), HttpStatusCode.Conflict, ErrorCodes.CopyHasWork);
        Assert.True(File.Exists(Path.Combine(b, "second.txt")));
        await Read<SessionInfo>(await scene.Remove(second.Id, true));
        Assert.False(Directory.Exists(b));

        using var scope = scene.Hub.Services.CreateScope();
        var actions = await scope.ServiceProvider.GetRequiredService<HubDb>().AuditEntries.Select(e => e.Action).ToListAsync();
        Assert.Contains("copy_merge", actions);
        Assert.Contains("copy_remove", actions);
        Assert.Contains("copy_remove_forced", actions);
    }

    [Fact]
    public async Task Merge_with_conflicts_changes_nothing_and_an_agent_can_integrate()
    {
        await using var scene = await Scene.Start();
        var session = await scene.StartTask("001-ready.md");
        var copy = Path.Combine(scene.Copies, "001-ready");
        File.WriteAllText(Path.Combine(copy, "shared.txt"), "copy\n");
        Commit(copy, "Copy side");
        File.WriteAllText(Path.Combine(scene.Repo, "shared.txt"), "main\n");
        Commit(scene.Repo, "Main side");
        var integrate = new StartSessionRequest("demo", SessionKind.Integrate, "fake", "default", IntegrateSessionId: session.Id);
        await Refused(await scene.Request(integrate), HttpStatusCode.Conflict, ErrorCodes.CopyBusy);
        await scene.Stop(session.Id);

        var head = Git(scene.Repo, "rev-parse", "HEAD");
        await Refused(await scene.Merge(session.Id), HttpStatusCode.Conflict, ErrorCodes.MergeConflict);
        Assert.Equal(head, Git(scene.Repo, "rev-parse", "HEAD"));
        Assert.Equal("", Git(scene.Repo, "status", "--porcelain"));
        Assert.Equal("main", File.ReadAllText(Path.Combine(scene.Repo, "shared.txt")).Trim());

        var integration = await Read<SessionInfo>(await scene.Request(integrate));
        Assert.Equal("Demo · orch/001-ready → main", integration.Title);
        Assert.Null(integration.Copy);
        Assert.Equal(integration.Title, (await scene.Detail(session.Id)).MainBusy);
        await scene.Stop(integration.Id);

        // Retomar continua na mesma cópia, e a cópia fica ocupada para as duas sessões.
        var resumed = await Read<SessionInfo>(await scene.Hub.Http.PostAsync($"/api/teams/{(await scene.Hub.WaitForTeam(t => t.Online)).Id}/sessions/{session.Id}/resume", null));
        Assert.Equal(session.Copy, resumed.Copy);
        await Refused(await scene.Remove(session.Id, true), HttpStatusCode.Conflict, ErrorCodes.CopyBusy);
        await scene.Stop(resumed.Id);
    }

    [Fact]
    public async Task Copy_needs_a_committed_task_and_a_free_name()
    {
        await using var scene = await Scene.Start();
        File.WriteAllText(Path.Combine(scene.Repo, "docs", "tasks", "004-new.md"), "---\nid: 004\ntitle: New\nstatus: pronta\n---\n");
        await Refused(await scene.Request(new("demo", SessionKind.Task, "fake", "default", "004-new.md", Isolated: true)), HttpStatusCode.BadRequest, ErrorCodes.TaskNotCommitted);
        Assert.False(Directory.Exists(Path.Combine(scene.Copies, "004-new")));

        Git(scene.Repo, "branch", "orch/001-ready");
        // A pré-visualização diz o nome certo, e não cria a cópia.
        var preview = await scene.Preview(new("demo", SessionKind.Task, "fake", "default", "001-ready.md", Isolated: true));
        Assert.Equal(("orch/001-ready-2", "main"), (preview.Copy!.Branch, preview.Copy.BaseBranch));
        Assert.Contains("authorised in advance", preview.Instructions);
        Assert.False(Directory.Exists(Path.Combine(scene.Copies, "001-ready-2")));
        var session = await scene.StartTask("001-ready.md");
        Assert.Equal("orch/001-ready-2", session.Copy!.Branch);
        await scene.Stop(session.Id);
    }

    [Theory]
    [InlineData("005-Integração de cópias.md", "005-integracao-de-copias")]
    [InlineData("../..", "session")]
    public void Copy_names_are_safe(string label, string expected) => Assert.Equal(expected, IsolatedCopies.Slug(label));

    [Fact]
    public void Agents_may_commit_only_in_isolated_copies()
    {
        var copy = new IsolatedCopy("orch/x", "main");
        var data = new LocalData(new Orchestrator.Runner.RunnerOptions { DataRoot = Path.GetTempPath() });
        var project = new ProjectDefinition { RepoPath = "x" };
        Assert.Contains("authorised in advance", new Prompts(data).BuildSystemPrompt(project, SessionKind.Task, "docs", copy).Text);
        Assert.DoesNotContain("authorised in advance", new Prompts(data).BuildSystemPrompt(project, SessionKind.Task, "docs").Text);
        var message = Prompts.BuildFirstMessage(new FirstMessageInput(SessionKind.Integrate, "docs", true, null, null, null, [], Integrate: copy));
        Assert.Contains("Integrate branch orch/x into main", message);
        Assert.Contains("Do not push", message);
    }
}
