using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrator.Contracts;

namespace Orchestrator.Runner.Sessions;

public sealed record ActivityState(AgentActivity Activity, string? Message);

/// <summary>
/// Estado do agente a partir dos hooks do Claude Code. O Claude Code corre "Orchestrator.Runner hook {pasta}"
/// em cada evento, e esse processo escreve activity.json, que o runner lê. Não gasta tokens.
/// </summary>
public static class ActivityHook
{
    public const string Command = "hook";
    private const string FileName = "activity.json";
    private const int TimeoutSeconds = 10;
    private static readonly string[] Events = ["SessionStart", "UserPromptSubmit", "PostToolUse", "Notification", "Stop"];

    /// <summary>Corre dentro do processo do hook. Nunca falha: um erro aqui não pode atrapalhar o agente.</summary>
    public static void Handle(string directory, string input)
    {
        try
        {
            if (Interpret(input) is { } state) Save(directory, state);
        }
        catch (Exception)
        {
            // Fica o estado anterior.
        }
    }

    /// <summary>Nunca falha, pela mesma razão.</summary>
    public static void Save(string directory, ActivityState state)
    {
        try
        {
            // Escreve ao lado e troca, para o runner nunca ler um ficheiro a meio.
            var temporary = Path.Combine(directory, $"{FileName}.{Environment.ProcessId}");
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, Path.Combine(directory, FileName), true);
        }
        catch (Exception)
        {
            // Fica o estado anterior.
        }
    }

    public static ActivityState? Interpret(string input)
    {
        var data = JsonNode.Parse(input);
        var message = (string?)data?["message"];
        return (string?)data?["hook_event_name"] switch
        {
            "UserPromptSubmit" or "PreToolUse" or "PostToolUse" => new(AgentActivity.Working, null),
            "Stop" or "SessionStart" => new(AgentActivity.Waiting, null),
            // "waiting for your input" = acabou a vez; o resto (permissões, perguntas) precisa do utilizador.
            "Notification" when message?.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase) == true => new(AgentActivity.Waiting, null),
            "Notification" => new(AgentActivity.NeedsAttention, message),
            _ => null,
        };
    }

    public static ActivityState? Read(string directory)
    {
        try
        {
            var file = Path.Combine(directory, FileName);
            return File.Exists(file) ? JsonSerializer.Deserialize<ActivityState>(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Definições do projecto (se houver) com os hooks acrescentados e sem assinatura nos commits.</summary>
    public static string BuildSettings(string? projectSettings, string executable, string sessionDirectory)
    {
        var settings = (projectSettings is null ? null : JsonNode.Parse(projectSettings) as JsonObject) ?? [];
        var hooks = settings["hooks"] as JsonObject;
        if (hooks is null) settings["hooks"] = hooks = [];
        foreach (var name in Events)
        {
            var list = hooks[name] as JsonArray;
            if (list is null) hooks[name] = list = [];
            var entry = new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = CommandFor(executable, sessionDirectory), ["timeout"] = TimeoutSeconds }),
            };
            if (name == "PostToolUse") entry["matcher"] = "*";
            list.Add(entry);
        }
        settings["attribution"] = new JsonObject { ["commit"] = "", ["pr"] = "" };
        return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string CommandFor(string executable, string directory)
    {
        static string Quoted(string path) => $"\"{path.Replace('\\', '/')}\"";
        return $"{Quoted(executable)} {Command} {Quoted(directory)}";
    }
}
