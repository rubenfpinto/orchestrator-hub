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
    private const int ReplaceAttempts = 100;
    private const int ReplaceDelayMilliseconds = 10;
    private static readonly string[] Events = ["SessionStart", "UserPromptSubmit", "PostToolUse", "PostToolUseFailure", "Notification", "Interrupt", "Stop"];

    /// <summary>Corre dentro do processo do hook. Nunca falha: um erro aqui não pode atrapalhar o agente.</summary>
    public static void Handle(string directory, string input)
    {
        try
        {
            AgentRequests.CloseAnswered(directory, input);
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
            Replace(temporary, Path.Combine(directory, FileName));
        }
        catch (Exception)
        {
            // Fica o estado anterior.
        }
    }

    /// <summary>O Windows recusa a troca enquanto alguém lê o ficheiro. Desistir logo perdia, por exemplo, o aviso de que o agente parou.</summary>
    private static void Replace(string source, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, target, true);
                return;
            }
            catch (Exception e) when (attempt < ReplaceAttempts && (e is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(ReplaceDelayMilliseconds);
            }
        }
    }

    public static ActivityState? Interpret(string input)
    {
        var data = JsonNode.Parse(input);
        var message = (string?)data?["message"];
        return (string?)data?["hook_event_name"] switch
        {
            "UserPromptSubmit" or "PreToolUse" or "PostToolUse" or "PostToolUseFailure" => new(AgentActivity.Working, null),
            "Stop" or "SessionStart" or "Interrupt" => new(AgentActivity.Waiting, null),
            // "waiting for your input" = acabou a vez; o resto (permissões, perguntas) precisa do utilizador.
            "Notification" when message?.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase) == true => new(AgentActivity.Waiting, null),
            "Notification" => new(AgentActivity.NeedsAttention, message),
            _ => null,
        };
    }

    /// <summary>Sem impedir que o ficheiro seja trocado entretanto.</summary>
    private static string ReadShared(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    public static ActivityState? Read(string directory)
    {
        try
        {
            var file = Path.Combine(directory, FileName);
            return File.Exists(file) ? JsonSerializer.Deserialize<ActivityState>(ReadShared(file)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>As ferramentas que um papel sem edição não pode usar. Por comandos ainda se podem mudar ficheiros.</summary>
    private static readonly string[] EditingTools = ["Edit", "Write", "NotebookEdit"];

    /// <summary>O gestor só lança agentes e comandos pelo Orchestrator. Já não recebe estas ferramentas; isto garante-o se isso mudar.</summary>
    private static readonly string[] ManagerForbidden = ["Bash", "PowerShell", "Agent", "Task", "Workflow", "Monitor"];

    /// <summary>Definições do projecto (se houver) com os hooks acrescentados e sem assinatura nos commits.</summary>
    public static string BuildSettings(string? projectSettings, string executable, string sessionDirectory, bool readOnly = false, bool manager = false)
    {
        var settings = (projectSettings is null ? null : JsonNode.Parse(projectSettings) as JsonObject) ?? [];
        var hooks = settings["hooks"] as JsonObject;
        if (hooks is null) settings["hooks"] = hooks = [];
        void Add(string name, string command, int timeout, bool matcher)
        {
            var list = hooks[name] as JsonArray;
            if (list is null) hooks[name] = list = [];
            var entry = new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = CommandFor(executable, command, sessionDirectory), ["timeout"] = timeout }),
            };
            if (matcher) entry["matcher"] = "*";
            list.Add(entry);
        }
        foreach (var name in Events) Add(name, Command, TimeoutSeconds, name.StartsWith("PostToolUse", StringComparison.Ordinal));
        Add(AgentRequests.HookEvent, AgentRequests.Command, AgentRequests.TimeoutSeconds, true);
        void Rule(string list, IEnumerable<string> tools)
        {
            if (settings["permissions"] is not JsonObject permissions) settings["permissions"] = permissions = [];
            if (permissions[list] is not JsonArray rules) permissions[list] = rules = [];
            foreach (var tool in tools) rules.Add(tool);
        }
        if (readOnly) Rule("deny", EditingTools);
        if (manager)
        {
            Rule("deny", ManagerForbidden);
            // O que cada uma pode fazer é verificado no runner: perguntar aqui outra vez não protegia nada.
            Rule("allow", [$"mcp__{ManagerServer.Name}"]);
        }
        settings["attribution"] = new JsonObject { ["commit"] = "", ["pr"] = "" };
        return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string CommandFor(string executable, string command, string directory)
    {
        static string Quoted(string path) => $"\"{path.Replace('\\', '/')}\"";
        return $"{Quoted(executable)} {command} {Quoted(directory)}";
    }
}
