using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Orchestrator.Runner.Workspace;

public sealed record GitResult(int Code, string Output, string Error)
{
    public bool Ok => Code == 0;
    public string Text => Output.Trim();
    public IReadOnlyList<string> Lines => Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
}

/// <summary>O git falhou de uma forma que não se esperava. A mensagem pode ter caminhos: fica no log do PC.</summary>
public sealed class GitException(string message) : Exception(message);

public static class Git
{
    private static readonly TimeSpan BranchTimeout = TimeSpan.FromSeconds(5);
    /// <summary>Largo, porque criar uma cópia ou um merge pode demorar num repositório grande ou com hooks.</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(3);

    public static async Task<string?> Branch(string repository)
    {
        try
        {
            var result = await Run(repository, BranchTimeout, "branch", "--show-current");
            return result.Ok && result.Text.Length > 0 ? result.Text : null;
        }
        catch (GitException)
        {
            return null;
        }
    }

    public static Task<GitResult> Run(string folder, params string[] arguments) => Run(folder, CommandTimeout, arguments);

    /// <summary>O mesmo, mas falha se o git devolver um erro.</summary>
    public static async Task<GitResult> Check(string folder, params string[] arguments)
    {
        var result = await Run(folder, arguments);
        return result.Ok ? result : throw new GitException($"git {arguments[0]}: {(result.Error + result.Output).Trim()}");
    }

    private static async Task<GitResult> Run(string folder, TimeSpan limit, params string[] arguments)
    {
        // longpaths: as cópias ficam mais fundo do que o repositório. quotepath: nomes com acentos tal como são.
        var start = new ProcessStartInfo("git", ["-c", "core.longpaths=true", "-c", "core.quotepath=off", .. arguments])
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // Ninguém está a ver: em vez de ficar à espera de uma resposta, falha.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(limit);
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return new GitResult(process.ExitCode, await output, await error);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                throw new GitException($"git {arguments[0]} did not finish in time");
            }
        }
        catch (Win32Exception e)
        {
            throw new GitException($"git could not be started: {e.Message}");
        }
    }
}
