using Orchestrator.Hub;

var app = await HubApp.Build(args);
await app.RunAsync();
