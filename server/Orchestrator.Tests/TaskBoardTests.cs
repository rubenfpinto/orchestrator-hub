using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Hub.Teams;
using Orchestrator.Runner;
using Orchestrator.Runner.Sessions;

namespace Orchestrator.Tests;

/// <summary>O quadro de tasks e o branch de cada uma, com um repositório temporário e agentes a fingir.</summary>
public sealed class TaskBoardTests
{
    private const string First = "001-ready.md", Idea = "002-idea.md", Second = "003-other.md";

    private sealed class Scene(TestHub hub, PairResponse pair, RunnerOptions options) : IAsyncDisposable
    {
        private TestRunner? _runner;
        public TestHub Hub => hub;
        public string Repo { get; } = Path.Combine(hub.Folder, "repo");
        private string Api => $"/api/teams/{pair.TeamId}";

        public static async Task<Scene> Start(bool git = true)
        {
            var hub = await TestHub.Start();
            await hub.CreateAccount();
            var pair = await hub.PairTeam();
            var scene = new Scene(hub, pair, TestRunner.WriteLocalData(hub));
            File.WriteAllText(Path.Combine(scene.Repo, "docs", "tasks", Second), "---\nid: 003\ntitle: Other task\nstatus: pronta\n---\nBody");
            scene.Write("shared.txt", "start\n");
            if (git)
            {
                scene.Git("init", "-b", "main");
                scene.Git("config", "user.name", "Test");
                scene.Git("config", "user.email", "test@example.com");
                scene.Commit("Start");
            }
            await scene.Connect();
            return scene;
        }

        public async Task Connect()
        {
            _runner = await TestRunner.Start(hub, pair, options);
            await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        }

        public async Task Restart()
        {
            await _runner!.DisposeAsync();
            await hub.WaitForTeam(t => !t.Online);
            await Connect();
        }

        public void Write(string file, string text) => File.WriteAllText(Path.Combine(Repo, file), text);
        public bool Has(string file) => File.Exists(Path.Combine(Repo, file));

        public string Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = Repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.Result);
            return output.Trim();
        }

        public string Branch => Git("branch", "--show-current");

        public void Commit(string message)
        {
            Git("add", "-A");
            Git("commit", "-m", message);
        }

        public Task<HttpResponseMessage> Request(string file, SessionKind kind = SessionKind.Task, bool parallel = false) =>
            hub.Http.PostAsJsonAsync($"{Api}/sessions", new StartSessionRequest("demo", kind, "fake", "default", file, Parallel: parallel));

        public async Task<SessionInfo> Launch(string file, SessionKind kind = SessionKind.Task, bool parallel = false)
        {
            var response = await Request(file, kind, parallel);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<SessionInfo>())!;
        }

        public Task<HttpResponseMessage> Move(string file, BoardColumn? column) => hub.Http.PutAsJsonAsync($"{Api}/projects/demo/board/{file}", new MoveTaskRequest(column));

        public async Task Moved(string file, BoardColumn? column)
        {
            var response = await Move(file, column);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public Task Stop(string id) => hub.Http.PostAsync($"{Api}/sessions/{id}/stop", null);

        public async Task<BoardCard?> Card(string file, Func<BoardCard?, bool> condition)
        {
            BoardCard? Find(TeamView team) => team.Projects[0].Board!.FirstOrDefault(c => c.File == file);
            return Find(await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1 && condition(Find(t))));
        }

        public Task<BoardCard?> In(string file, BoardColumn column) => Card(file, c => c?.Column == column);

        public async Task<SessionInfo> Wait(string id, Func<SessionInfo, bool> condition) =>
            (await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == id && condition(s)))).Sessions.First(s => s.Id == id);

        /// <summary>O agente trabalha e pára, como os hooks o escrevem.</summary>
        public async Task Finish(string id)
        {
            foreach (var activity in new[] { AgentActivity.Working, AgentActivity.Waiting })
            {
                ActivityHook.Save(Path.Combine(options.SessionsDir, id), new ActivityState(activity, null));
                await Wait(id, s => s.Activity == activity);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_runner is not null) await _runner.DisposeAsync();
            foreach (var file in Directory.EnumerateFiles(hub.Folder, "*", SearchOption.AllDirectories).Where(f => f.Contains(".git")))
                File.SetAttributes(file, FileAttributes.Normal);
            await hub.DisposeAsync();
        }
    }

    private static async Task Refused(HttpResponseMessage response, string code)
    {
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Each_task_has_its_branch_and_the_next_one_waits_until_it_is_integrated()
    {
        await using var scene = await Scene.Start();
        await Refused(await scene.Move(Idea, BoardColumn.Todo), ErrorCodes.TaskNotReady);
        await scene.Moved(First, BoardColumn.Todo);
        await Refused(await scene.Move(First, BoardColumn.Review), ErrorCodes.TaskNotStarted);
        await Refused(await scene.Move(First, BoardColumn.Done), ErrorCodes.TaskNotStarted);
        await Refused(await scene.Request(First, SessionKind.Review), ErrorCodes.TaskNotStarted);

        var first = await scene.Launch(First);
        Assert.Equal(("orch/001-ready", "orch/001-ready"), (first.Branch, scene.Branch));
        var card = await scene.In(First, BoardColumn.Doing);
        Assert.Equal(("orch/001-ready", "main", true), (card!.Branch, card.BaseBranch, card.Started));
        var second = await scene.Launch(Second);
        Assert.Equal((SessionStatus.Queued, WaitReason.Folder), (second.Status, second.Wait));
        Assert.False((await scene.In(Second, BoardColumn.Doing))!.Started);

        // Parou para perguntar, com trabalho por commitar: ainda não acabou.
        scene.Write("work.txt", "work");
        await scene.Finish(first.Id);
        await Task.Delay(500);
        await scene.In(First, BoardColumn.Doing);
        scene.Commit("Work");
        await scene.Finish(first.Id);
        await scene.In(First, BoardColumn.Review);
        await scene.Wait(second.Id, s => s.Status == SessionStatus.Queued);

        // O quadro e os branches aguentam um reinício.
        await scene.Restart();
        var review = await scene.Launch(First, SessionKind.Review);
        Assert.Equal("orch/001-ready", review.Branch);
        await Refused(await scene.Move(First, BoardColumn.Done), ErrorCodes.TaskHasAgent);
        await scene.Finish(review.Id);
        await scene.Wait(review.Id, s => !s.UsesSlot);
        await scene.Moved(First, BoardColumn.Done);
        await scene.In(First, BoardColumn.Done);

        // Só depois arranca a seguinte, a partir do principal já com o trabalho da primeira.
        await scene.Wait(second.Id, s => s.Status == SessionStatus.Running);
        Assert.Equal("orch/003-other", scene.Branch);
        Assert.True(scene.Has("work.txt"));
        Assert.False(scene.Has($"docs/tasks/{First}"));
        Assert.Equal("Complete task 001 Ready task", scene.Git("log", "-1", "--format=%s", "main"));
        Assert.Equal("", scene.Git("branch", "--list", "orch/001-ready"));
        Assert.Equal("", scene.Git("status", "--porcelain"));
        Assert.Equal("main", (await scene.In(Second, BoardColumn.Doing))!.BaseBranch);
    }

    [Fact]
    public async Task Uncommitted_work_of_the_user_stops_the_launch_and_is_kept()
    {
        await using var scene = await Scene.Start();
        scene.Write("shared.txt", "mine\n");
        await Refused(await scene.Request(First), ErrorCodes.FolderHasChanges);
        await scene.Card(First, c => c is null);
        Assert.Equal("main", scene.Branch);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(scene.Repo, "shared.txt")));
        Assert.Equal("", scene.Git("branch", "--list", "orch/*"));

        // O ficheiro da própria task pode estar por commitar.
        scene.Git("restore", "shared.txt");
        scene.Write($"docs/tasks/{First}", "---\nid: 001\ntitle: Ready task\nstatus: pronta\n---\nMore detail");
        await scene.Launch(First);
        Assert.Equal("orch/001-ready", scene.Branch);
    }

    [Fact]
    public async Task Parallel_tasks_share_the_branch_and_only_the_last_one_integrates()
    {
        await using var scene = await Scene.Start();
        // A segunda fica a ser a última do projecto: ao integrá-la, o git apaga também a pasta das tasks.
        File.Delete(Path.Combine(scene.Repo, "docs", "tasks", Idea));
        scene.Commit("Drop the idea");
        var first = await scene.Launch(First);
        var second = await scene.Launch(Second, parallel: true);
        Assert.Equal((SessionStatus.Running, "orch/001-ready"), (second.Status, second.Branch));
        scene.Write("work.txt", "work");
        scene.Commit("Work");
        await scene.Finish(first.Id);
        await scene.In(First, BoardColumn.Review);
        await scene.Wait(first.Id, s => !s.UsesSlot);
        // A outra ainda trabalha no mesmo branch: acaba a task sem mexer nele.
        await scene.Moved(First, BoardColumn.Done);
        Assert.Equal("orch/001-ready", scene.Branch);
        Assert.False(scene.Has($"docs/tasks/{First}"));
        Assert.True(scene.Has($"docs/tasks/{Second}"));
        await scene.Finish(second.Id);
        await scene.Wait(second.Id, s => !s.UsesSlot);
        await scene.Moved(Second, BoardColumn.Done);
        Assert.Equal("main", scene.Branch);
        Assert.True(scene.Has("work.txt"));
        Assert.False(scene.Has($"docs/tasks/{Second}"));
        Assert.Equal("", scene.Git("branch", "--list", "orch/*"));
    }

    [Fact]
    public async Task A_conflict_leaves_everything_as_it_was()
    {
        await using var scene = await Scene.Start();
        var first = await scene.Launch(First);
        scene.Write("shared.txt", "task\n");
        scene.Commit("Work");
        await scene.Finish(first.Id);
        await scene.Stop(first.Id);
        await scene.In(First, BoardColumn.Review);
        scene.Git("switch", "main");
        scene.Write("shared.txt", "main\n");
        scene.Commit("Main");
        var before = scene.Git("rev-parse", "main", "orch/001-ready");
        await Refused(await scene.Move(First, BoardColumn.Done), ErrorCodes.TaskConflict);
        Assert.Equal(before, scene.Git("rev-parse", "main", "orch/001-ready"));
        Assert.Equal(("main", ""), (scene.Branch, scene.Git("status", "--porcelain")));
        await scene.In(First, BoardColumn.Review);

        // Volta a "Por fazer" sem perder o branch, e continua nele.
        await scene.Moved(First, BoardColumn.Todo);
        Assert.Equal("orch/001-ready", (await scene.Launch(First)).Branch);
        Assert.Equal("task\n", File.ReadAllText(Path.Combine(scene.Repo, "shared.txt")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_project_without_git_has_no_branches()
    {
        await using var scene = await Scene.Start(git: false);
        var first = await scene.Launch(First);
        Assert.Null(first.Branch);
        await scene.Stop(first.Id);
        await scene.In(First, BoardColumn.Review);
        await scene.Moved(First, BoardColumn.Done);
        Assert.False(scene.Has($"docs/tasks/{First}"));
        await scene.Moved(First, null);
        await scene.Card(First, c => c is null);
    }
}
