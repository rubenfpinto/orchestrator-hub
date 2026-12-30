using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrator.Contracts;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <param name="Input">O que o Claude Code passou ao hook, tal como veio.</param>
public sealed record StoredRequest(string Id, DateTimeOffset At, JsonElement Input)
{
    public string Tool => Input.TryGetProperty("tool_name", out var name) ? name.GetString() ?? "" : "";
    public JsonElement ToolInput => Input.TryGetProperty("tool_input", out var input) ? input : default;
    /// <summary>Pedido por um subagente.</summary>
    public bool FromSubagent => Input.TryGetProperty("agent_id", out var id) && id.ValueKind == JsonValueKind.String;
}

/// <summary>
/// Pedidos de permissão e perguntas do Claude Code. Quando precisa de uma resposta, ele corre
/// "Orchestrator.Runner permission {pasta}", que grava o pedido e espera pela resposta do hub. Entretanto a
/// pergunta também está no terminal, e vale a primeira resposta.
/// </summary>
public static class AgentRequests
{
    public const string Command = "permission";
    public const string QuestionTool = "AskUserQuestion", PlanTool = "ExitPlanMode";
    public const string HookEvent = "PermissionRequest";
    /// <summary>Quanto tempo o hook espera. Depois disso só se pode responder no terminal.</summary>
    public const int TimeoutSeconds = 24 * 60 * 60;
    private const int PollMilliseconds = 150, DeliveryMilliseconds = 5000;
    /// <summary>Um pedido maior do que isto não se mostra inteiro, e por isso não se pode permitir a partir do hub.</summary>
    private const int MaxShown = 200_000;
    private const int MaxAnswer = 4000;
    private const int MaxMessageSummary = 140;
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Folder(string directory) => Path.Combine(directory, "requests");
    private static string RequestFile(string directory, string id) => Path.Combine(Folder(directory), id + ".json");
    private static string AnswerFile(string directory, string id) => Path.Combine(Folder(directory), id + ".answer");

    // ---------------------------------------------------------------- dentro do processo do hook

    /// <summary>Grava o pedido e espera. Sem resposta não escreve nada, e o Claude Code segue com o que se responder no terminal.</summary>
    public static async Task Ask(string directory, string input, TextWriter output)
    {
        try
        {
            using var json = JsonDocument.Parse(input);
            var id = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Folder(directory));
            HostFiles.WriteWhole(RequestFile(directory, id), JsonSerializer.Serialize(new StoredRequest(id, DateTimeOffset.UtcNow, json.RootElement)));
            for (; File.Exists(RequestFile(directory, id)); await Task.Delay(PollMilliseconds))
            {
                if (!File.Exists(AnswerFile(directory, id))) continue;
                var answer = await File.ReadAllTextAsync(AnswerFile(directory, id));
                Delete(directory, id);
                await output.WriteAsync(answer);
                return;
            }
        }
        catch (Exception)
        {
            // Um erro aqui não pode atrapalhar o agente: a pergunta continua no terminal.
        }
    }

    /// <summary>Fecha os pedidos que um evento mostra que já foram respondidos no terminal.</summary>
    public static void CloseAnswered(string directory, string hookInput)
    {
        if (!Directory.Exists(Folder(directory))) return;
        using var json = JsonDocument.Parse(hookInput);
        var root = json.RootElement;
        var name = root.TryGetProperty("hook_event_name", out var value) ? value.GetString() : null;
        foreach (var request in Open(directory))
        {
            var answered = name switch
            {
                "PostToolUse" or "PostToolUseFailure" => root.TryGetProperty("tool_name", out var tool) && tool.GetString() == request.Tool
                    && root.TryGetProperty("tool_input", out var input) && JsonElement.DeepEquals(input, request.ToolInput),
                // Acabou a vez do agente principal. Um subagente pode continuar à espera.
                "Stop" or "UserPromptSubmit" or "Interrupt" or "SessionStart" => !request.FromSubagent,
                _ => false,
            };
            if (answered) Delete(directory, request.Id);
        }
    }

    // ---------------------------------------------------------------- no runner

    /// <summary>Os pedidos por responder, do mais antigo para o mais recente.</summary>
    public static IReadOnlyList<StoredRequest> Open(string directory)
    {
        if (!Directory.Exists(Folder(directory))) return [];
        var oldest = DateTimeOffset.UtcNow.AddSeconds(-TimeoutSeconds);
        return Directory.EnumerateFiles(Folder(directory), "*.json").Select(Read).OfType<StoredRequest>().Where(r => r.At > oldest).OrderBy(r => r.At).ToList();
    }

    private static StoredRequest? Read(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredRequest>(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Respondido entretanto.
            return null;
        }
    }

    /// <summary>O hook que estiver à espera dá por isso e acaba.</summary>
    private static void Delete(string directory, string id)
    {
        File.Delete(RequestFile(directory, id));
        File.Delete(AnswerFile(directory, id));
    }

    public static void Close(string directory, StoredRequest request) => Delete(directory, request.Id);

    public static void CloseAll(string directory)
    {
        foreach (var request in Open(directory)) Delete(directory, request.Id);
    }

    /// <summary>Uma linha para as listas e as notificações.</summary>
    public static string Summary(StoredRequest request, string workingDirectory)
    {
        var text = request.Tool == QuestionTool ? Questions(request).FirstOrDefault()?.Text ?? "" : Value(request.ToolInput, "command") ?? ClaudeChat.Summary(request.ToolInput, workingDirectory);
        text = text.ReplaceLineEndings(" ");
        return request.Tool == QuestionTool ? Cut(text) : Cut($"{request.Tool}: {text}");
    }

    private static string Cut(string text) => text.Length <= MaxMessageSummary ? text : text[..MaxMessageSummary] + "…";

    /// <summary>
    /// O pedido tal como se mostra a quem decide. Tudo o que vier no pedido tem de aparecer: o que não tem um
    /// lugar próprio vai em Other. A excepção é o caminho do ficheiro de um plano.
    /// </summary>
    public static AgentRequest Describe(StoredRequest request, string workingDirectory)
    {
        // O agente pode ter mudado de pasta: o mesmo comando faz coisas diferentes noutro sítio.
        var folder = Value(request.Input, "cwd") is { } cwd && ClaudeChat.Relative(cwd, workingDirectory) is var at && at != "." ? at : null;
        if (request.Tool == QuestionTool) return new AgentRequest(request.Id, RequestKind.Question, request.Tool, request.At, folder, [], Questions(request), [], true);

        var parts = new List<RequestPart>();
        var other = new JsonObject();
        if (request.ToolInput.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in request.ToolInput.EnumerateObject())
            {
                RequestPartKind? kind = field.Value.ValueKind != JsonValueKind.String ? null : field.Name switch
                {
                    "command" => RequestPartKind.Command,
                    "file_path" or "notebook_path" => RequestPartKind.File,
                    "old_string" => RequestPartKind.Removed,
                    "new_string" or "content" or "new_source" => RequestPartKind.Added,
                    "description" => RequestPartKind.Description,
                    "plan" when request.Tool == PlanTool => RequestPartKind.Plan,
                    _ => null,
                };
                if (kind is { } k) parts.Add(new RequestPart(k, k == RequestPartKind.File ? ClaudeChat.Relative(field.Value.GetString()!, workingDirectory) : field.Value.GetString()!));
                // Onde o Claude Code guarda o plano; não muda nada a quem decide.
                else if (request.Tool != PlanTool || field.Name != "planFilePath") other[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            }
        }
        if (other.Count > 0) parts.Add(new RequestPart(RequestPartKind.Other, other.ToJsonString(Readable)));
        parts = parts.OrderBy(p => p.Kind).ToList();
        var complete = parts.Sum(p => p.Text.Length) <= MaxShown;
        if (!complete) parts = parts.Select(p => p.Text.Length <= MaxShown / 10 ? p : p with { Text = p.Text[..(MaxShown / 10)] + " …" }).ToList();
        return new AgentRequest(request.Id, request.Tool == PlanTool ? RequestKind.Plan : RequestKind.Permission, request.Tool, request.At, folder, parts, [], SessionRules(request).Select(RuleText).ToList(), complete);
    }

    private static IReadOnlyList<RequestQuestion> Questions(StoredRequest request)
    {
        if (request.ToolInput.ValueKind != JsonValueKind.Object || !request.ToolInput.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        return list.EnumerateArray().Select(q => new RequestQuestion(
            Value(q, "question") ?? "",
            q.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                ? options.EnumerateArray().Select(o => new QuestionOption(Value(o, "label") ?? "", Value(o, "description"))).ToList() : [],
            q.TryGetProperty("multiSelect", out var multiple) && multiple.ValueKind == JsonValueKind.True)).ToList();
    }

    private static string? Value(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>As regras que o próprio Claude Code sugere para não voltar a perguntar. Só as de permitir: nunca mudar o modo de permissões.</summary>
    private static List<JsonElement> SessionRules(StoredRequest request)
    {
        if (!request.Input.TryGetProperty("permission_suggestions", out var suggestions) || suggestions.ValueKind != JsonValueKind.Array) return [];
        return suggestions.EnumerateArray()
            .Where(s => Value(s, "type") == "addRules" && Value(s, "behavior") == "allow" && s.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            .SelectMany(s => s.GetProperty("rules").EnumerateArray()).Where(r => Value(r, "toolName") is not null).ToList();
    }

    private static string RuleText(JsonElement rule) => Value(rule, "ruleContent") is { } content ? $"{Value(rule, "toolName")}({content})" : Value(rule, "toolName")!;

    /// <summary>A resposta no formato do hook. O hub só escolhe: as regras e os dados vêm do pedido que está no PC.</summary>
    public static string Decide(StoredRequest request, RequestAnswer answer)
    {
        var decision = new JsonObject();
        JsonNode Input() => JsonNode.Parse(request.ToolInput.GetRawText())!;
        switch (answer.Choice)
        {
            case RequestChoice.Refuse:
                // Só recusar não chega: o agente pode repetir o mesmo pedido. Assim pára e espera por instruções, como no terminal.
                (decision["behavior"], decision["message"], decision["interrupt"]) = ("deny", "The user refused this request.", true);
                break;
            case RequestChoice.AllowOnce when request.Tool != QuestionTool && Describe(request, "").Complete:
                decision["behavior"] = "allow";
                if (request.Tool == PlanTool) decision["updatedInput"] = Input();
                break;
            case RequestChoice.AllowSession when SessionRules(request) is { Count: > 0 } rules && Describe(request, "").Complete:
                decision["behavior"] = "allow";
                decision["updatedPermissions"] = new JsonArray(new JsonObject
                {
                    ["type"] = "addRules", ["behavior"] = "allow", ["destination"] = "session",
                    ["rules"] = new JsonArray(rules.Select(r => JsonNode.Parse(r.GetRawText())).ToArray()),
                });
                break;
            case RequestChoice.Reply when request.Tool == QuestionTool:
                var questions = Questions(request).Select(q => q.Text).ToList();
                if (answer.Answers is not { } answers || !questions.All(q => answers.TryGetValue(q, out var text) && text is { Length: > 0 and <= MaxAnswer }))
                    throw new CommandException(ErrorCodes.InvalidRequest);
                decision["behavior"] = "allow";
                var input = Input();
                input["answers"] = new JsonObject(questions.Distinct().Select(q => KeyValuePair.Create(q, (JsonNode?)answers[q])));
                decision["updatedInput"] = input;
                break;
            default: throw new CommandException(ErrorCodes.InvalidRequest);
        }
        return new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = HookEvent, ["decision"] = decision } }.ToJsonString();
    }

    /// <summary>Entrega a resposta ao hook. False se ele já não está à espera.</summary>
    public static async Task<bool> Deliver(string directory, string id, string decision)
    {
        HostFiles.WriteWhole(AnswerFile(directory, id), decision);
        for (var waited = 0; waited < DeliveryMilliseconds; waited += PollMilliseconds)
        {
            await Task.Delay(PollMilliseconds);
            if (!File.Exists(RequestFile(directory, id)) && !File.Exists(AnswerFile(directory, id))) return true;
        }
        Delete(directory, id);
        return false;
    }
}
