using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;
using Orchestrator.Runner;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

/// <summary>Os papéis: quais existem, o que mudam num agente e a edição a partir do Hub.</summary>
public sealed class RoleTests
{
    /// <summary>O agente a fingir passa a ter modelos e definições por sessão, como o Claude Code.</summary>
    private static RunnerOptions WithModels(TestHub hub)
    {
        var options = TestRunner.WriteLocalData(hub);
        var file = Path.Combine(options.DataRoot, "agents.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        var fake = json["agents"]!["fake"]!;
        fake["models"] = new JsonArray("opus", "haiku");
        fake["efforts"] = new JsonArray("low", "high");
        fake["activityHooks"] = true;
        foreach (var kind in new[] { "launch", "resume" })
            foreach (var group in new JsonArray[] { new("--model", "{model}"), new("--effort", "{effort}"), new("--settings", "{settings}") })
                fake["args"]![kind]!.AsArray().Add(group);
        File.WriteAllText(file, json.ToJsonString());
        Directory.CreateDirectory(Path.Combine(options.DataRoot, "global", "modes"));
        File.WriteAllText(Path.Combine(options.DataRoot, "global", "modes", "detail.md"), "# Detail");
        return options;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    [Fact]
    public async Task A_role_gives_the_model_and_the_tools_of_an_agent()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = WithModels(hub);
        // Estes dados locais não têm nenhum papel: valem os que vêm com o programa.
        Assert.False(Directory.Exists(Path.Combine(options.DataRoot, "global", "roles")));
        await using var runner = await TestRunner.Start(hub, pair, options);
        var team = await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        Assert.Equal(
            [("developer", "opus", true), ("reviewer", "sonnet", false), ("architect", "opus", true), ("designer", "opus", true), ("tests", "sonnet", true), ("documentation", "haiku", true), ("manager", "sonnet", false)],
            team.Roles.Select(r => (r.Id, r.Model!, r.CanEdit)));
        var api = $"/api/teams/{pair.TeamId}/sessions";
        async Task<LaunchPreview> Preview(StartSessionRequest request) => await Read<LaunchPreview>(await hub.Http.PostAsJsonAsync($"{api}/preview", request));

        var task = new StartSessionRequest("demo", SessionKind.Task, "fake", "default", "001-ready.md");
        var preview = await Preview(task);
        Assert.Equal("developer", preview.Role);
        Assert.Contains("--model opus", preview.Command);
        Assert.Contains("# Role: Developer", preview.Instructions);
        Assert.Contains("--model haiku", (await Preview(task with { Model = "haiku" })).Command);
        Assert.Contains("--model haiku", (await Preview(task with { Role = "documentation" })).Command);
        Assert.Equal("architect", (await Preview(task with { Kind = SessionKind.Detail })).Role);
        var free = await Preview(new StartSessionRequest("demo", SessionKind.Free, "fake", "default"));
        Assert.Null(free.Role);
        Assert.DoesNotContain("--model", free.Command);
        // A conta não tem o Sonnet: fica o modelo dela.
        Assert.DoesNotContain("--model", (await Preview(task with { Role = "tests" })).Command);
        foreach (var unknown in new[] { "nobody", "../core", "..\\modes\\detail" })
            Assert.Contains("role_not_found", await (await hub.Http.PostAsJsonAsync($"{api}/preview", task with { Role = unknown })).Content.ReadAsStringAsync());

        // Sem edição, também depois de retomado e mesmo que o papel tenha mudado.
        List<string> Denied(SessionInfo session)
        {
            var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(options.SessionsDir, session.Id, "agent-settings.json")))!;
            return settings["permissions"]?["deny"]?.AsArray().Select(x => (string)x!).ToList() ?? [];
        }
        var reviewer = await Read<SessionInfo>(await hub.Http.PostAsJsonAsync(api, new StartSessionRequest("demo", SessionKind.Free, "fake", "default", Role: "reviewer")));
        Assert.Equal("reviewer", reviewer.Role);
        Assert.Equal(["Edit", "Write", "NotebookEdit"], Denied(reviewer));
        await hub.Http.PostAsync($"{api}/{reviewer.Id}/stop", null);
        await hub.WaitForTeam(t => t.Sessions.Any(s => s.Id == reviewer.Id && s.Status == SessionStatus.Ended));
        Directory.CreateDirectory(Path.Combine(options.DataRoot, "global", "roles"));
        File.WriteAllText(Path.Combine(options.DataRoot, "global", "roles", "reviewer.md"), "---\nname: Reviewer\ncanEdit: true\n---\nText");
        var resumed = await Read<SessionInfo>(await hub.Http.PostAsync($"{api}/{reviewer.Id}/resume", null));
        Assert.Equal(("reviewer", 3), (resumed.Role, Denied(resumed).Count));
        await hub.Http.PostAsync($"{api}/{resumed.Id}/stop", null);
        await hub.WaitForTeam(t => t.Sessions.All(s => s.Status == SessionStatus.Ended));

        // Guarda-se o que se escolheu, e não o que o papel deu.
        var started = await Read<SessionInfo>(await hub.Http.PostAsJsonAsync(api, task with { Isolated = false, Role = "designer", Kind = SessionKind.Detail }));
        Assert.Equal(("designer", "opus"), (started.Role, started.Model));
        Assert.Empty(Denied(started));
        var choice = (await hub.Http.GetFromJsonAsync<TaskDetail>($"/api/teams/{pair.TeamId}/projects/demo/tasks/001-ready.md"))!.LastChoice!;
        Assert.Equal(("designer", null), (choice.Role, choice.Model));

        // Os tokens contam para o papel.
        var stored = JsonSerializer.Deserialize<StoredSession>(File.ReadAllText(Path.Combine(options.SessionsDir, started.Id, "session.json")))!;
        var conversation = ClaudeUsage.ConversationFile(Path.Combine(options.DataRoot, "profile-a"), stored.WorkingDirectory, stored.AgentSessionId!);
        Directory.CreateDirectory(Path.GetDirectoryName(conversation)!);
        File.WriteAllText(conversation, JsonSerializer.Serialize(new
        {
            type = "assistant", timestamp = DateTimeOffset.UtcNow, requestId = "r1",
            message = new { id = "m1", model = "opus", usage = new { input_tokens = 7, output_tokens = 2 } },
        }) + "\n");
        var usage = (await hub.WaitForTeam(t => t.Usage?.Roles is { Count: > 0 })).Usage!.Roles!;
        Assert.Equal(("designer", 7L, 2L), (usage.Single().Role, usage[0].Tokens.Input, usage[0].Tokens.Output));
        await hub.Http.PostAsync($"{api}/{started.Id}/stop", null);
        await hub.WaitForTeam(t => t.Sessions.All(s => s.Status == SessionStatus.Ended));
    }

    [Fact]
    public async Task A_role_is_edited_from_the_hub_within_fixed_limits()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = WithModels(hub);
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var url = $"/api/teams/{pair.TeamId}/roles";
        var file = Path.Combine(options.DataRoot, "global", "roles", "developer.md");

        var before = (await hub.Http.GetFromJsonAsync<RoleDetail>($"{url}/developer"))!;
        Assert.False(before.CanRestore);
        var change = new RoleChange("Programador", "haiku", null, true, "Secret instruction.\r\nSecond line: ação", before.Version);
        var saved = await Read<RoleDetail>(await hub.Http.PutAsJsonAsync($"{url}/developer", change));
        Assert.Equal((true, "Programador", "haiku", "Secret instruction.\nSecond line: ação"), (saved.CanRestore, saved.Role.Name, saved.Role.Model, saved.Instructions));
        Assert.Contains("Secret instruction.", File.ReadAllText(file));
        await hub.WaitForTeam(t => t.Roles[0].Name == "Programador");
        var preview = await Read<LaunchPreview>(await hub.Http.PostAsJsonAsync($"/api/teams/{pair.TeamId}/sessions/preview", new StartSessionRequest("demo", SessionKind.Task, "fake", "default", "001-ready.md")));
        Assert.Contains("--model haiku", preview.Command);
        Assert.Contains("Secret instruction.", preview.Instructions);

        // Com a versão antiga, apagava o que não se viu.
        Assert.Equal(HttpStatusCode.Conflict, (await hub.Http.PutAsJsonAsync($"{url}/developer", change)).StatusCode);
        var valid = change with { Version = saved.Version };
        foreach (var wrong in new[]
        {
            valid with { Name = "" }, valid with { Name = "a\nmodel: x" }, valid with { Name = "a # b" }, valid with { Model = "--dangerously-skip-permissions" },
            valid with { Model = "opus\ncanEdit: true" }, valid with { Effort = "high low" }, valid with { Instructions = "a\0b" }, valid with { Instructions = new string('a', 20_001) },
        }) Assert.Equal(HttpStatusCode.BadRequest, (await hub.Http.PutAsJsonAsync($"{url}/developer", wrong)).StatusCode);
        foreach (var id in new[] { "nobody", "..%5Ccore", "..%2Fcore", "Developer." })
            Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.PutAsJsonAsync($"{url}/{id}", valid)).StatusCode);
        Assert.Equal("# Core rules", File.ReadAllText(Path.Combine(options.DataRoot, "global", "core.md")));
        Assert.Equal(["developer.md"], Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName));

        var restored = await Read<RoleDetail>(await hub.Http.PostAsync($"{url}/developer/restore", null));
        Assert.Equal((before.Version, false), (restored.Version, restored.CanRestore));
        Assert.False(File.Exists(file));
        // Um papel que só existe neste PC aparece, mas não tem original a que voltar.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "security.md"), "---\nname: Security\n---\nText");
        await hub.WaitForTeam(t => t.Roles.Any(r => r is { Id: "security", CanEdit: true, Model: null }));
        Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.PostAsync($"{url}/security/restore", null)).StatusCode);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(file)!, "security.md")));

        using var scope = hub.Services.CreateScope();
        var audit = await scope.ServiceProvider.GetRequiredService<HubDb>().AuditEntries.AsNoTracking().ToListAsync();
        Assert.Contains(audit, a => JsonSerializer.Serialize(a) is var line && line.Contains("role_change") && line.Contains("developer"));
        Assert.DoesNotContain("Secret instruction", JsonSerializer.Serialize(audit));
    }
}
