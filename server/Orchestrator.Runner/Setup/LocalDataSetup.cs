using System.Text.Json;
using System.Text.Json.Nodes;
using Orchestrator.Runner.Hosting;

namespace Orchestrator.Runner.Setup;

/// <summary>Prepara um PC: dados locais do Orchestrator e definições deste PC, fora da pasta do programa.</summary>
public static class LocalDataSetup
{
    /// <summary>Os mesmos nomes que a versão 1 cria no primeiro arranque.</summary>
    private static readonly string[] FromExamples = ["settings.json", "agents.json", "global"];

    public static string ExamplesDir => Path.Combine(AppContext.BaseDirectory, "examples");

    /// <summary>Cria o que faltar a partir dos exemplos. O que já existe nunca é alterado. Devolve o que criou.</summary>
    public static IReadOnlyList<string> EnsureData(string dataRoot, string examplesDir)
    {
        Directory.CreateDirectory(dataRoot);
        var created = new List<string>();
        foreach (var name in FromExamples)
        {
            var (source, target) = (Path.Combine(examplesDir, name), Path.Combine(dataRoot, name));
            if (File.Exists(target) || Directory.Exists(target)) continue;
            if (File.Exists(source)) File.Copy(source, target);
            else CopyDirectory(source, target);
            created.Add(name);
        }
        var projects = Path.Combine(dataRoot, "projects");
        if (!Directory.Exists(projects))
        {
            Directory.CreateDirectory(projects);
            created.Add("projects");
        }
        return created;
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    /// <summary>Guarda a pasta dos dados nas definições deste PC, sem mexer nas outras que lá estejam.</summary>
    public static void SaveDataRoot(string settingsFile, string dataRoot)
    {
        var settings = (File.Exists(settingsFile) ? JsonNode.Parse(File.ReadAllText(settingsFile)) as JsonObject : null) ?? [];
        if (settings[RunnerOptions.Section] is not JsonObject section) settings[RunnerOptions.Section] = section = [];
        section[nameof(RunnerOptions.DataRoot)] = dataRoot;
        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
        HostFiles.WriteWhole(settingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
