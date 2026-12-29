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
}
