using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Sessions;

/// <summary>Uma chamada do gestor recusada. A mensagem é para ele ler, por isso é em inglês.</summary>
public sealed class ManagerRefusal(string message) : Exception(message);

public sealed record ManagerCall(string Id, string Tool, JsonElement Arguments);

public sealed record ManagerReply(string Text, bool Failed);

/// <summary>
/// As ferramentas do gestor. O Claude Code lança "Orchestrator.Runner manager {pasta}", um servidor MCP que só passa cada
/// chamada ao runner por ficheiros na pasta da sessão, como os pedidos de permissão. Quem decide é o runner.
/// </summary>
public static class ManagerServer
{
    public const string Command = "manager";
    public const string Name = "orchestrator";
    private const string DefaultProtocol = "2025-06-18";
    private const int PollMilliseconds = 100;
    /// <summary>Com o runner parado, o gestor tem de o saber em vez de ficar à espera.</summary>
    private static readonly TimeSpan PickUpTime = TimeSpan.FromSeconds(60);
    /// <summary>Criar um branch ou lançar um agente pode demorar.</summary>
    private static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(5);
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>
    /// As únicas ferramentas do próprio Claude Code: ler, e perguntar ao utilizador. Sem linha de comandos nem subagentes,
    /// só lança agentes por aqui. As ligações da conta não são abrangidas, por decisão do utilizador.
    /// </summary>
    public static readonly IReadOnlyList<string> BuiltInTools = ["Read", "Grep", "Glob", "AskUserQuestion", "ToolSearch"];

    private static string Folder(string directory) => Path.Combine(directory, "manager-calls");
    private static string CallFile(string directory, string id) => Path.Combine(Folder(directory), id + ".json");
    private static string ReplyFile(string directory, string id) => Path.Combine(Folder(directory), id + ".reply");

    // ---------------------------------------------------------------- dentro do processo lançado pelo Claude Code

    public static async Task Run(string directory)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Utf8);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
        using var writing = new SemaphoreSlim(1, 1);
        async Task Send(JsonObject message)
        {
            await writing.WaitAsync();
            try
            {
                await output.WriteAsync(message.ToJsonString() + "\n");
            }
            finally
            {
                writing.Release();
            }
        }
        while (await input.ReadLineAsync() is { } line)
        {
            JsonNode? request;
            try
            {
                request = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }
            // Sem id é um aviso, que não tem resposta.
            if (request is not JsonObject || request["id"] is not { } id) continue;
            _ = Reply(directory, request, id.DeepClone(), Send);
        }
    }

    private static async Task Reply(string directory, JsonNode request, JsonNode id, Func<JsonObject, Task> send)
    {
        var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id };
        try
        {
            JsonNode? result = (string?)request["method"] switch
            {
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = (string?)request["params"]?["protocolVersion"] ?? DefaultProtocol,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = Name, ["version"] = "1" },
                },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = JsonNode.Parse(ManagerToolList.Json) },
                "tools/call" => await Call(directory, (string?)request["params"]?["name"] ?? "", request["params"]?["arguments"]),
                _ => null,
            };
            if (result is not null) response["result"] = result;
            else response["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
        }
        catch (Exception e)
        {
            response["error"] = new JsonObject { ["code"] = -32603, ["message"] = e.GetType().Name };
        }
        await send(response);
    }

    private static async Task<JsonNode> Call(string directory, string tool, JsonNode? arguments)
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Folder(directory));
        HostFiles.WriteWhole(CallFile(directory, id), JsonSerializer.Serialize(new ManagerCall(id, tool, JsonSerializer.SerializeToElement(arguments ?? new JsonObject()))));
        var reply = await WaitForReply(directory, id);
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply.Text }),
            ["isError"] = reply.Failed,
        };
    }

    private static async Task<ManagerReply> WaitForReply(string directory, string id)
    {
        var start = DateTime.UtcNow;
        var end = start + AnswerTime;
        for (; DateTime.UtcNow < end; await Task.Delay(PollMilliseconds))
        {
            var file = ReplyFile(directory, id);
            if (File.Exists(file))
            {
                var reply = JsonSerializer.Deserialize<ManagerReply>(await File.ReadAllTextAsync(file))!;
                File.Delete(file);
                return reply;
            }
            if (DateTime.UtcNow - start < PickUpTime || !File.Exists(CallFile(directory, id))) continue;
            // Quem conseguir mudar-lhe o nome fica com ela: o runner já não a executa mais tarde.
            if (Claim(directory, id)) return new ManagerReply("The Orchestrator is not running on this PC. Nothing was done. Tell the user and stop.", true);
        }
        return new ManagerReply("The Orchestrator did not answer in time. Use list_work to see what was done before trying again.", true);
    }

    private static bool Claim(string directory, string id)
    {
        var claimed = CallFile(directory, id) + ".taken";
        try
        {
            File.Move(CallFile(directory, id), claimed);
            File.Delete(claimed);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- no runner

    /// <summary>As chamadas por atender, que só são entregues uma vez.</summary>
    public static IEnumerable<ManagerCall> Take(string directory)
    {
        if (!Directory.Exists(Folder(directory))) yield break;
        foreach (var file in new DirectoryInfo(Folder(directory)).EnumerateFiles("*.json").OrderBy(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToList())
        {
            ManagerCall? call = null;
            try
            {
                call = JsonSerializer.Deserialize<ManagerCall>(File.ReadAllText(file));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // Desistiu entretanto.
            }
            if (call is not null && call.Id == Path.GetFileNameWithoutExtension(file) && Claim(directory, call.Id)) yield return call;
        }
    }

    public static void Answer(string directory, string id, ManagerReply reply) => HostFiles.WriteWhole(ReplyFile(directory, id), JsonSerializer.Serialize(reply));

    /// <summary>O ficheiro para o --mcp-config: os servidores do projecto, se houver, mais este.</summary>
    public static string BuildConfig(string? projectConfig, string executable, string directory)
    {
        var config = (projectConfig is null ? null : JsonNode.Parse(projectConfig) as JsonObject) ?? [];
        if (config["mcpServers"] is not JsonObject servers) config["mcpServers"] = servers = [];
        servers[Name] = new JsonObject { ["command"] = executable, ["args"] = new JsonArray(Command, directory) };
        return config.ToJsonString();
    }
}
