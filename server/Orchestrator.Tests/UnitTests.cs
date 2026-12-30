using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrator.Contracts;
using Orchestrator.Hub.Data;
using Orchestrator.Hub.Push;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Terminal;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

public sealed class UnitTests
{
    [Fact]
    public async Task The_state_of_an_agent_is_not_lost_while_it_is_being_read()
    {
        var folder = Directory.CreateTempSubdirectory("orchestrator-activity-").FullName;
        try
        {
            using var stop = new CancellationTokenSource();
            var readers = Enumerable.Range(0, 2).Select(_ => Task.Run(() => { while (!stop.IsCancellationRequested) ActivityHook.Read(folder); })).ToList();
            var lost = 0;
            for (var i = 0; i < 300; i++)
            {
                ActivityHook.Save(folder, new ActivityState(AgentActivity.Working, $"{i}"));
                // Lido à parte, para não depender do que se está a testar.
                using var file = new FileStream(Path.Combine(folder, "activity.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (JsonSerializer.Deserialize<ActivityState>(file)!.Message != $"{i}") lost++;
            }
            await stop.CancelAsync();
            await Task.WhenAll(readers);
            Assert.Equal(0, lost);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Argument_groups_without_a_value_are_dropped()
    {
        string[][] groups = [["--model", "{model}"], ["--effort", "{effort}"], ["{firstMessage}"]];
        Assert.Equal(["--effort", "high", "go"], CommandLine.Fill(groups, new Dictionary<string, string?> { ["effort"] = "high", ["firstMessage"] = "go", ["model"] = "" }));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData(@"C:\a b\", "\"C:\\a b\\\\\"")]
    [InlineData("", "\"\"")]
    public void Arguments_are_quoted_for_windows(string argument, string expected) => Assert.Equal(expected, CommandLine.Join([argument]));

    [Fact]
    public void Task_without_a_status_is_not_ready()
    {
        var task = TaskFiles.Parse("007-idea.md", "# An idea\n").Task;
        Assert.Equal(("007", "An idea", TaskFiles.NotReadyStatus), (task.Id, task.Title, task.Status));
    }

    [Theory]
    [InlineData("""{"hook_event_name":"UserPromptSubmit"}""", AgentActivity.Working)]
    [InlineData("""{"hook_event_name":"Stop"}""", AgentActivity.Waiting)]
    [InlineData("""{"hook_event_name":"Notification","message":"Claude is waiting for your input"}""", AgentActivity.Waiting)]
    [InlineData("""{"hook_event_name":"Notification","message":"Claude needs your permission"}""", AgentActivity.NeedsAttention)]
    public void Hook_events_become_activity(string input, AgentActivity expected) => Assert.Equal(expected, ActivityHook.Interpret(input)!.Activity);

    [Fact]
    public void Project_hooks_are_kept_when_ours_are_added()
    {
        var settings = JsonNode.Parse(ActivityHook.BuildSettings("""{"model":"opus","hooks":{"Stop":[{"hooks":[]}]}}""", @"C:\app\runner.exe", @"C:\state\1"))!;
        Assert.Equal("opus", (string?)settings["model"]);
        Assert.Equal(2, settings["hooks"]!["Stop"]!.AsArray().Count);
        Assert.Equal("\"C:/app/runner.exe\" hook \"C:/state/1\"", (string?)settings["hooks"]!["Stop"]![1]!["hooks"]![0]!["command"]);
        Assert.Equal("", (string?)settings["attribution"]!["commit"]);
    }

    [Theory]
    [InlineData(AgentActivity.Working, AgentActivity.NeedsAttention, NotificationKind.NeedsAttention)]
    [InlineData(AgentActivity.Working, AgentActivity.Waiting, NotificationKind.Finished)]
    [InlineData(AgentActivity.Unknown, AgentActivity.Waiting, null)]
    [InlineData(AgentActivity.NeedsAttention, AgentActivity.NeedsAttention, null)]
    [InlineData(AgentActivity.NeedsAttention, AgentActivity.Working, null)]
    public void Notifications_are_sent_only_when_the_user_is_needed(AgentActivity before, AgentActivity after, NotificationKind? expected)
    {
        var team = new Team { Name = "PC", MachineName = "PC", TokenHash = "" };
        var session = new SessionInfo { Id = "1", ProjectId = "p", ProjectName = "P", Title = "T", Kind = SessionKind.Free, Agent = "a", Profile = "d", Activity = before };
        Assert.Equal(expected, Notifications.For(team, session, session with { Activity = after })?.Kind);
    }

    internal static string ClaudeResponse(string id, int input, int cacheWrite, int cacheRead, int output, DateTimeOffset at) => JsonSerializer.Serialize(new
    {
        type = "assistant", timestamp = at,
        message = new
        {
            id, model = "claude-test",
            usage = new { input_tokens = input, cache_creation_input_tokens = cacheWrite, cache_read_input_tokens = cacheRead, output_tokens = output },
        },
    });

    [Fact]
    public void Conversation_is_read_in_pages_without_internal_lines()
    {
        var file = Path.GetTempFileName();
        string Line(string type, object content, object? extra = null)
        {
            var line = JsonSerializer.SerializeToNode(new { type, timestamp = DateTimeOffset.Now, message = new { content } })!.AsObject();
            foreach (var (name, value) in JsonSerializer.SerializeToNode(extra ?? new { })!.AsObject().ToList()) line[name] = value?.DeepClone();
            return line.ToJsonString() + "\n";
        }
        try
        {
            File.WriteAllText(file, string.Concat(Enumerable.Range(0, 100).Select(i => Line("user", $"m{i} é"))));
            var last = ClaudeChat.Last(file, TestShell.Local(@"C:\repo"));
            Assert.Equal((60, "m40 é", "m99 é", true, new FileInfo(file).Length), (last.Items.Count, last.Items[0].Text, last.Items[^1].Text, last.HasEarlier, last.End));
            var earlier = ClaudeChat.Last(file, TestShell.Local(@"C:\repo"), last.Start);
            Assert.Equal((40, "m0 é", "m39 é", false, last.Start), (earlier.Items.Count, earlier.Items[0].Text, earlier.Items[^1].Text, earlier.HasEarlier, earlier.End));

            // Só o que é novo; uma linha a meio fica para a próxima. Uma linha enorme não esconde o resto.
            var end = last.End;
            var answer = Line("assistant", new object[] { new { type = "thinking", thinking = "secret" }, new { type = "text", text = " Olá " }, new { type = "tool_use", id = "t1", name = "Bash", input = new { command = "git status\nls" } } });
            File.AppendAllText(file, Line("assistant", "No response requested.").Replace("\"message\":{", "\"message\":{\"model\":\"<synthetic>\",") + Line("user", "side", new { isSidechain = true }) + Line("user", "meta", new { isMeta = true }) + Line("user", "<command-name>/x</command-name>") + "broken \"message\"\n" + answer
                + Line("user", new object[] { new { type = "tool_result", tool_use_id = "t1", is_error = true, content = new[] { new { type = "text", text = new string('x', 400_000) } } } }) + Line("user", "[Request interrupted by user]") + "{\"type\":\"user\",\"message\"");
            var news = ClaudeChat.After(file, TestShell.Local(@"C:\repo"), end)!;
            Assert.Equal([(ChatRole.Agent, "Olá"), (ChatRole.Tool, "git status"), (ChatRole.Interrupted, "")], news.Items.Select(i => (i.Role, i.Text)));
            Assert.True(news.Results is [{ ToolId: "t1", Failed: true, Text.Length: < 5000 }]);
            Assert.DoesNotContain("secret", JsonSerializer.Serialize(news));
            Assert.Empty(ClaudeChat.After(file, TestShell.Local(@"C:\repo"), news.End)!.Items);
            Assert.Equal(60, ClaudeChat.Last(file, TestShell.Local(@"C:\repo")).Items.Count);

            // Uma recusa no terminal só se vê aqui; o resultado de uma chamada igual, mais antiga, não conta.
            bool Closed(string command, int seconds) => ClaudeChat.HasResult(file, "Bash", JsonSerializer.SerializeToElement(new { command }), DateTimeOffset.Now.AddSeconds(seconds));
            Assert.Equal((true, false, false), (Closed("git status\nls", -60), Closed("git status\nls", 60), Closed("other", -60)));

            // Outra conversa no mesmo ficheiro, e nenhuma.
            File.WriteAllText(file, Line("user", "new"));
            Assert.Null(ClaudeChat.After(file, TestShell.Local(@"C:\repo"), news.End));
            File.Delete(file);
            Assert.Empty(ClaudeChat.Last(file, TestShell.Local(@"C:\repo")).Items);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static StoredRequest Request(string json) => new("1", DateTimeOffset.UtcNow, JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Requests_show_everything_and_answers_come_from_the_request()
    {
        const string rule = """{ "type": "addRules", "behavior": "allow", "destination": "localSettings", "rules": [{ "toolName": "Bash", "ruleContent": "npm *" }] }""";
        var bash = Request($$"""{ "tool_name": "Bash", "tool_input": { "description": "Install", "command": "npm i\nrm x", "run_in_background": true }, "permission_suggestions": [{{rule}}, { "type": "setMode", "mode": "bypassPermissions", "destination": "session" }] }""");
        var shown = AgentRequests.Describe(bash, TestShell.Local(@"C:\repo"));
        Assert.Equal([RequestPartKind.Command, RequestPartKind.Description, RequestPartKind.Other], shown.Parts.Select(p => p.Kind));
        Assert.Equal("npm i\nrm x", shown.Parts[0].Text);
        Assert.Contains("run_in_background", shown.Parts[2].Text);
        Assert.Equal(["Bash(npm *)"], shown.SessionRules);
        Assert.Equal("Bash: npm i rm x", AgentRequests.Summary(bash, TestShell.Local(@"C:\repo")));

        static JsonNode Decision(StoredRequest request, RequestAnswer answer) => JsonNode.Parse(AgentRequests.Decide(request, answer))!["hookSpecificOutput"]!["decision"]!;
        Assert.Equal("""{"behavior":"allow"}""", Decision(bash, new(RequestChoice.AllowOnce)).ToJsonString());
        var session = Decision(bash, new(RequestChoice.AllowSession)).ToJsonString();
        Assert.Contains("\"destination\":\"session\"", session);
        Assert.DoesNotContain("localSettings", session);
        Assert.DoesNotContain("setMode", session);
        Assert.True((bool)Decision(bash, new(RequestChoice.Refuse))["interrupt"]!);

        // Onde corre, se o agente mudou de pasta; e os resumos, que vão nas notificações, sem o caminho do PC.
        string? Folder(string cwd) => AgentRequests.Describe(Request(JsonSerializer.Serialize(new { tool_name = "Bash", cwd, tool_input = new { command = "ls" } })), TestShell.Local(@"C:\repo")).Folder;
        Assert.Equal((null, "web", TestShell.Local(@"C:\other")), (Folder(TestShell.Local(@"C:\repo")), Folder(TestShell.Local(@"C:\repo\web")), Folder(TestShell.Local(@"C:\other"))));
        Assert.Equal(TestShell.Local(@"Write: src\a.ts"), AgentRequests.Summary(Request(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = TestShell.Local(@"C:\repo\src\a.ts") } })), TestShell.Local(@"C:\repo")));

        // Um ficheiro fora da pasta de trabalho aparece com o caminho inteiro.
        string File(string path) => AgentRequests.Describe(Request(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = path, content = "x" } })), TestShell.Local(@"C:\repo")).Parts[0].Text;
        Assert.Equal((TestShell.Local(@"src\a.ts"), TestShell.Local(@"C:\other\a.ts")), (File(TestShell.Local(@"C:\repo\src\a.ts")), File(TestShell.Local(@"C:\other\a.ts"))));

        var plan = AgentRequests.Describe(Request("""{ "tool_name": "ExitPlanMode", "tool_input": { "plan": "- Step", "planFilePath": "C:\\\\plans\\\\a.md" } }"""), "");
        Assert.Equal((RequestKind.Plan, "- Step"), (plan.Kind, Assert.Single(plan.Parts).Text));

        var huge = Request(JsonSerializer.Serialize(new { tool_name = "Write", tool_input = new { file_path = "a", content = new string('x', 300_000) } }));
        Assert.False(AgentRequests.Describe(huge, "").Complete);
        Assert.Throws<CommandException>(() => AgentRequests.Decide(huge, new(RequestChoice.AllowOnce)));
        Assert.Throws<CommandException>(() => AgentRequests.Decide(huge, new(RequestChoice.AllowSession)));

        var question = Request("""{ "tool_name": "AskUserQuestion", "tool_input": { "questions": [{ "question": "Which?", "options": [{ "label": "A" }, { "label": "B" }] }] } }""");
        Assert.Equal(["A", "B"], AgentRequests.Describe(question, "").Questions[0].Options.Select(o => o.Label));
        Assert.Throws<CommandException>(() => AgentRequests.Decide(question, new(RequestChoice.AllowOnce)));
        Assert.Throws<CommandException>(() => AgentRequests.Decide(question, new(RequestChoice.Reply)));
        var reply = Decision(question, new(RequestChoice.Reply, new Dictionary<string, string> { ["Which?"] = "B", ["Other"] = "ignored" }))["updatedInput"]!;
        Assert.Equal("""{"Which?":"B"}""", reply["answers"]!.ToJsonString());
        Assert.NotNull(reply["questions"]);
    }

    [Fact]
    public void Tokens_count_each_response_once_and_include_subagents()
    {
        var root = Directory.CreateTempSubdirectory("orchestrator-usage-").FullName;
        try
        {
            var file = ClaudeUsage.ConversationFile(root, TestShell.Local(@"C:\Dev\My project"), "abc");
            Assert.Equal(Path.Combine(root, "projects", OperatingSystem.IsWindows() ? "C--Dev-My-project" : "-Dev-My-project", "abc.jsonl"), file);
            var (now, yesterday) = (DateTimeOffset.Now, DateTimeOffset.Now.AddDays(-1));
            var subagent = Path.Combine(Path.GetDirectoryName(file)!, "abc", "subagents", "agent-x.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(subagent)!);
            // A mesma resposta em duas linhas, uma linha estragada e uma incompleta no fim, cortada a meio de um "\u00e9".
            var last = System.Text.Encoding.UTF8.GetBytes(ClaudeResponse("m3", 1, 0, 0, 1, now).Replace("claude-test", "claude-\u00e9") + "\n");
            var cut = Array.IndexOf(last, (byte)0xC3) + 1;
            File.WriteAllText(file, string.Join('\n', "{\"type\":\"user\"}", ClaudeResponse("m1", 10, 100, 0, 5, yesterday), ClaudeResponse("m1", 10, 100, 0, 7, yesterday),
                "{\"usage\": broken", ClaudeResponse("m2", 2, 50, 110, 20, now), ""));
            File.AppendAllBytes(file, last[..cut]);
            File.WriteAllText(subagent, ClaudeResponse("s1", 3, 30, 0, 4, now) + "\n");

            var usage = new ClaudeUsage();
            var (total, today) = usage.Read(file, now.AddHours(-1))!.Value;
            Assert.Equal(new TokenUsage(15, 180, 110, 31, 3, 182, "claude-test"), total);
            Assert.Equal(new TokenUsage(5, 80, 110, 24, 2), today);

            File.AppendAllBytes(file, last[cut..]);
            total = usage.Read(file, now)!.Value.Total;
            Assert.Equal((4, 32L, "claude-\u00e9"), (total.Responses, total.Output, total.Model));
            Assert.Null(usage.Read(Path.Combine(root, "missing.jsonl"), now));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Models_come_from_the_catalog_of_the_account_with_the_origin_of_the_defaults()
    {
        var root = Directory.CreateTempSubdirectory("orchestrator-models-").FullName;
        try
        {
            void Write(string path, string text)
            {
                path = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            var args = """{ "launch": [], "resume": [], "login": [] }""";
            var status = $$"""{ "launch": [], "resume": [], "login": [], "status": [{{JsonSerializer.Serialize(TestShell.Show("HOME_DIR", "account.json"))}}] }""";
            Write("settings.json", """{ "envRemove": ["ANTHROPIC_MODEL"] }""");
            Write("projects/demo/project.json", JsonSerializer.Serialize(new { name = "Demo", repoPath = Path.Combine(root, "repo") }));
            Write("listed.txt", "m-one\tModel One\r\nnoise\r\nm-two\tModel Two\r\n");
            Write("agents.json", $$"""
                { "agents": {
                  "claude": { "command": "{{TestShell.Command}}", "configDirEnv": "HOME_DIR", "models": ["listed"], "efforts": ["low"], "usage": "claude-transcript", "args": {{status}}, "profiles": { "a": { "label": "A", "configDir": "login" }, "empty": { "label": "E", "configDir": "none" } } },
                  "probed": { "command": "{{TestShell.Command}}", "efforts": ["low"], "probe": { "args": {{JsonSerializer.Serialize(TestShell.Show("listed.txt"))}}, "notLoggedIn": "sign in" }, "args": {{args}}, "profiles": { "p": { "label": "P" } } }
                } }
                """);
            Write("login/account.json", """{ "loggedIn": true, "orgId": "org-1" }""");
            Write("login/cache/model-catalog/org-1-x-cc.json", """
                { "catalog": { "config": {
                  "models": [
                    { "id": "m-big-2", "name": "Big 2", "section": "main", "runtime": { "effort_levels": ["low", "high"], "default_effort": "low" } },
                    { "id": "m-costly", "name": "Costly", "section": "main", "badge": { "message": "Requires usage credits" }, "runtime": { "default_effort": "high" } },
                    { "id": "m-big-1", "name": "Big 1", "section": "overflow" } ],
                  "provider_alias_targets": { "big": { "default": "m-big-2" } } } } }
                """);
            // Mais recente, mas de outra organização.
            Write("login/cache/model-catalog/org-2-x-cc.json", """{ "catalog": { "config": { "models": [{ "id": "other" }] } } }""");
            Write("login/settings.json", """{ "model": "big[1m]", "modelSettings": { "m-big-2": { "effortLevel": "high" } } }""");

            var data = new LocalData(new Orchestrator.Runner.RunnerOptions { DataRoot = root });
            var catalog = new ModelCatalog(data, new Accounts(data, Microsoft.Extensions.Logging.Abstractions.NullLogger<Accounts>.Instance));
            var list = await catalog.List("demo", "claude", "a");
            Assert.Equal(ModelSource.Catalog, list.Source);
            Assert.Equal([("big", "Big 2", false), ("m-costly", "Costly", false), ("m-big-1", "Big 1 (m-big-1)", true)], list.Models.Select(m => (m.Value, m.Label, m.Older)));
            Assert.Equal(["low", "high"], list.Models[0].Efforts);
            Assert.Equal("Requires usage credits", list.Models[1].Note);
            Assert.Equal(new DefaultValue("high", SettingOrigin.Recommended), list.Models[1].DefaultEffort);
            Assert.Equal(new DefaultValue("big[1m]", SettingOrigin.Profile, Label: "Big 2"), list.DefaultModel);
            Assert.Equal(new DefaultValue("high", SettingOrigin.Profile, ForModel: true), list.DefaultEffort);

            // As definições mais perto do projecto ganham às do perfil.
            Write("repo/.claude/settings.json", """{ "model": "m-costly" }""");
            Write("projects/demo/settings.json", """{ "effortLevel": "medium" }""");
            list = await catalog.List("demo", "claude", "a");
            Assert.Equal(new DefaultValue("m-costly", SettingOrigin.Repository, Label: "Costly"), list.DefaultModel);
            Assert.Equal(new DefaultValue("medium", SettingOrigin.OrchestratorProject), list.DefaultEffort);

            // Sem catálogo fica a lista do agents.json; outros agentes dizem eles próprios os modelos.
            list = await catalog.List("demo", "claude", "empty");
            Assert.Equal((ModelSource.Configuration, "listed"), (list.Source, list.Models.Single().Value));
            list = await catalog.List("demo", "probed", "p");
            Assert.Equal(ModelSource.Agent, list.Source);
            Assert.Equal([("m-one", "Model One"), ("m-two", "Model Two")], list.Models.Select(m => (m.Value, m.Label)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
