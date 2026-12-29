using System.Net.Http.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner;
using Orchestrator.Runner.Hosting;
using Orchestrator.Runner.Sessions;
using Orchestrator.Runner.Workspace;

// O hook corre a cada ferramenta que o agente usa: sai antes de carregar o resto da aplicação.
if (args is [ActivityHook.Command, var sessionDirectory])
{
    ActivityHook.Handle(sessionDirectory, await Console.In.ReadToEndAsync());
    return 0;
}

// Cada sessão corre num processo destes, para os agentes não pararem quando o runner pára.
if (args is [SessionHost.Command, var hostedDirectory]) return await new SessionHost(hostedDirectory).Run();

var pairing = args is ["pair", _, _];
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = pairing ? [] : args, ContentRootPath = AppContext.BaseDirectory });
var options = builder.Configuration.GetSection(RunnerOptions.Section).Get<RunnerOptions>() ?? new RunnerOptions();
var store = new PairingStore(options);

if (pairing) return await Pair(args[1], args[2]);

if (store.Load() is not { } saved)
{
    Console.Error.WriteLine("This PC is not paired yet. Create a code in the hub (Add PC) and run:");
    Console.Error.WriteLine("  Orchestrator.Runner pair <hub address> <code>");
    return 1;
}
if (!File.Exists(Path.Combine(options.DataRoot, "agents.json")))
{
    Console.Error.WriteLine("Set Runner:DataRoot in appsettings.json to the Orchestrator folder (the one with agents.json and projects).");
    return 1;
}

// Dois runners com o mesmo emparelhamento roubavam a ligação um ao outro.
FileStream instance;
try
{
    Directory.CreateDirectory(options.ResolvedStateDir);
    instance = new FileStream(Path.Combine(options.ResolvedStateDir, "runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
catch (IOException)
{
    Console.Error.WriteLine("The runner is already running on this PC.");
    return 1;
}

using (instance)
{
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(saved);
    builder.Services.AddSingleton<LocalData>();
    builder.Services.AddSingleton<Prompts>();
    builder.Services.AddSingleton<HostProgram>();
    builder.Services.AddSingleton<SessionManager>();
    builder.Services.AddHostedService<HubLink>();
    await builder.Build().RunAsync();
}
return 0;

async Task<int> Pair(string address, string code)
{
    if (!Uri.TryCreate(address, UriKind.Absolute, out var hub) || !(hub.Scheme == Uri.UriSchemeHttps || (hub.Scheme == Uri.UriSchemeHttp && hub.IsLoopback)))
    {
        Console.Error.WriteLine("The hub address must use https (http is accepted only on this PC).");
        return 1;
    }
    var url = hub.GetLeftPart(UriPartial.Authority);
    using var http = new HttpClient();
    try
    {
        var response = await http.PostAsJsonAsync(url + HubRoutes.Pair, new PairRequest(code, Environment.MachineName));
        if (!response.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"The hub rejected the code ({(int)response.StatusCode}). Create a new one and try again.");
            return 1;
        }
        var team = (await response.Content.ReadFromJsonAsync<PairResponse>())!;
        store.Save(new Pairing(url, team.TeamId, team.Token));
        Console.WriteLine("Paired. Start the runner without arguments to connect.");
        return 0;
    }
    catch (HttpRequestException e)
    {
        Console.Error.WriteLine($"Could not reach the hub: {e.Message}");
        return 1;
    }
}
