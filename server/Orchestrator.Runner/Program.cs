using System.Net.Http.Json;
using Microsoft.Extensions.Configuration.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Setup;
using Orchestrator.Runner.Workspace;

// O hook corre a cada ferramenta que o agente usa: sai antes de carregar o resto da aplicação.
if (args is [ActivityHook.Command, var sessionDirectory])
{
    ActivityHook.Handle(sessionDirectory, await Console.In.ReadToEndAsync());
    return 0;
}

// Este fica à espera da resposta do utilizador.
if (args is [AgentRequests.Command, var requestDirectory])
{
    await AgentRequests.Ask(requestDirectory, await Console.In.ReadToEndAsync(), Console.Out);
    return 0;
}

// As ferramentas do gestor: corre enquanto a sessão dele durar.
if (args is [ManagerServer.Command, var managerDirectory])
{
    await ManagerServer.Run(managerDirectory);
    return 0;
}

// Cada sessão corre num processo destes, para os agentes não pararem quando o runner pára.
if (args is [SessionHost.Command, var hostedDirectory]) return await new SessionHost(hostedDirectory).Run();

var isCommand = args.Length > 0 && !args[0].StartsWith('-');
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = isCommand ? [] : args, ContentRootPath = AppContext.BaseDirectory });
var options = ReadOptions();
// As definições deste PC ficam fora da pasta do programa, que cada actualização substitui. Valem mais do que o
// appsettings.json e menos do que as variáveis de ambiente e a linha de comandos.
var sources = builder.Configuration.Sources;
var settingsSource = new JsonConfigurationSource { Path = options.SettingsFile, Optional = true };
settingsSource.ResolveFileProvider();
sources.Insert(sources.IndexOf(sources.Last(s => s is JsonConfigurationSource)) + 1, settingsSource);
options = ReadOptions();
var store = new PairingStore(options);

if (isCommand)
{
    switch (args)
    {
        case ["pair", var address, var code]: return await Pair(address, code);
        case ["setup", var folder]: return SetUp(folder);
        case ["autostart", "on"]: return Report(await Autostart.Enable(options), "The runner starts when you sign in and is running now.");
        case ["autostart", "off"]: return Report(await Autostart.Disable(options), "The runner is stopped and no longer starts when you sign in.");
        case ["status"]: return Status();
        case ["stop-agents"]: return Report(await StopAgents(), "No agents are running.");
        default:
            Console.Error.WriteLine("""
                Usage: Orchestrator.Runner [command]
                  (none)                      connect to the hub
                  setup <folder>              use this Orchestrator folder and create the files it lacks
                  pair <hub address> <code>   connect this PC to a hub
                  autostart on|off            start when you sign in and now / stop and do not start again
                  status                      show the folders and the hub; fails if something is not set yet
                  stop-agents                 stop every running agent
                """);
            return 2;
    }
}

using var fileLog = new FileLog(options.LogFile, options.LogMaxBytes);
if (store.Load() is not { } saved)
    return Refuse("This PC is not paired yet. Create a code in the hub (Add PC) and run: Orchestrator.Runner pair <hub address> <code>");
if (!File.Exists(Path.Combine(options.DataRoot, "agents.json")))
    return Refuse("The Orchestrator folder (the one with agents.json and projects) is not set. Run: Orchestrator.Runner setup <folder>");

// Dois runners com o mesmo emparelhamento roubavam a ligação um ao outro.
FileStream instance;
try
{
    options.CreateStateDir();
    instance = ProcessLock.Take(options.LockFile);
}
catch (IOException)
{
    return Refuse("The runner is already running on this PC.");
}

using (instance)
{
    builder.Logging.AddProvider(fileLog);
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(saved);
    builder.Services.AddSingleton<LocalData>();
    builder.Services.AddSingleton<Prompts>();
    builder.Services.AddSingleton<Roles>();
    builder.Services.AddSingleton<Accounts>();
    builder.Services.AddSingleton<ModelCatalog>();
    builder.Services.AddSingleton<TaskChoices>();
    builder.Services.AddSingleton<AgentLimits>();
    builder.Services.AddSingleton<UsageHistory>();
    builder.Services.AddSingleton<TaskBoard>();
    builder.Services.AddSingleton<ManagerPlans>();
    builder.Services.AddSingleton<HostProgram>();
    builder.Services.AddSingleton<SessionManager>();
    builder.Services.AddHostedService<HubLink>();
    await builder.Build().RunAsync();
}
return 0;

RunnerOptions ReadOptions() => builder.Configuration.GetSection(RunnerOptions.Section).Get<RunnerOptions>() ?? new RunnerOptions();

// O runner instalado não tem consola: o motivo tem de ficar também no log.
int Refuse(string reason)
{
    Console.Error.WriteLine(reason);
    fileLog.Write(LogLevel.Error, "Runner", reason);
    return 1;
}

static int Report(string? error, string success)
{
    if (error is null) Console.WriteLine(success);
    else Console.Error.WriteLine(error);
    return error is null ? 0 : 1;
}

int Status()
{
    var hasData = File.Exists(Path.Combine(options.DataRoot, "agents.json"));
    var pairing = store.Load();
    Console.WriteLine($"""
        Orchestrator folder: {(hasData ? options.DataRoot : "not set")}
        Hub: {pairing?.HubUrl ?? "not paired"}
        State folder: {options.ResolvedStateDir}
        Runner: {(ProcessLock.IsHeld(options.LockFile) ? "running" : "stopped")}
        """);
    return hasData && pairing is not null ? 0 : 1;
}

int SetUp(string folder)
{
    if (!Path.IsPathFullyQualified(folder)) return Report("Use the full path of the folder.", "");
    try
    {
        var created = LocalDataSetup.EnsureData(folder, LocalDataSetup.ExamplesDir);
        LocalDataSetup.SaveDataRoot(options.SettingsFile, folder);
        return Report(null, created.Count == 0 ? $"Using {folder}." : $"Using {folder}. Created: {string.Join(", ", created)}.");
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    {
        return Report(e.Message, "");
    }
}

async Task<string?> StopAgents()
{
    if (!Directory.Exists(options.SessionsDir)) return null;
    var running = Directory.EnumerateDirectories(options.SessionsDir).Where(HostFiles.IsAlive).ToList();
    // Terminar o host leva o agente e tudo o que ele lançou.
    var stopped = await Task.WhenAll(running.Select(HostFiles.Kill));
    return stopped.All(ok => ok) ? null : "Some agents could not be stopped.";
}

async Task<int> Pair(string address, string code)
{
    if (!Uri.TryCreate(address, UriKind.Absolute, out var hub) || !(hub.Scheme == Uri.UriSchemeHttps || (hub.Scheme == Uri.UriSchemeHttp && hub.IsLoopback)))
        return Report("The hub address must use https (http is accepted only on this PC).", "");
    var url = hub.GetLeftPart(UriPartial.Authority);
    using var http = new HttpClient();
    try
    {
        var response = await http.PostAsJsonAsync(url + HubRoutes.Pair, new PairRequest(code, Environment.MachineName));
        if (!response.IsSuccessStatusCode) return Report($"The hub rejected the code ({(int)response.StatusCode}). Create a new one and try again.", "");
        var team = (await response.Content.ReadFromJsonAsync<PairResponse>())!;
        store.Save(new Pairing(url, team.TeamId, team.Token));
        return Report(null, "Paired.");
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    {
        return Report($"Could not reach the hub: {e.Message}", "");
    }
}
