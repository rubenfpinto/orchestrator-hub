using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Terminal;

/// <summary>Monta a linha de comandos de um agente a partir do agents.json.</summary>
public static partial class CommandLine
{
    /// <summary>O Windows aceita 32 767 caracteres; fica margem.</summary>
    private const int MaxLength = 30000;
    /// <summary>O Linux aceita 128 KB em cada argumento, contando o fim.</summary>
    private const int MaxArgumentBytes = 128 * 1024 - 1;

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    /// <summary>Os .cmd criados pelo npm só chamam o node com um .js.</summary>
    [GeneratedRegex("\"%(?:~)?dp0%?\\\\?([^\"%]+?\\.[cm]?js)\"", RegexOptions.IgnoreCase)]
    private static partial Regex NpmShim();

    /// <summary>Um grupo de argumentos só entra se todos os seus marcadores {x} tiverem valor.</summary>
    public static List<string> Fill(IEnumerable<IEnumerable<string>> groups, IReadOnlyDictionary<string, string?> values)
    {
        var result = new List<string>();
        foreach (var group in groups)
        {
            var complete = true;
            var filled = group.Select(arg => Placeholder().Replace(arg, m =>
            {
                var value = values.GetValueOrDefault(m.Groups[1].Value);
                if (string.IsNullOrEmpty(value)) complete = false;
                return value ?? "";
            })).ToList();
            if (complete) result.AddRange(filled);
        }
        return result;
    }

    public static bool IsInstalled(string command) => Find(command) is not null;

    /// <summary>O que o host tem de lançar: uma linha em Windows, uma lista de argumentos nos outros sistemas.</summary>
    public static (string Line, IReadOnlyList<string>? Arguments) Build(string command, IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows())
        {
            var program = Find(command) ?? throw new CommandException(ErrorCodes.AgentNotInstalled, command);
            if (arguments.Any(a => Encoding.UTF8.GetByteCount(a) > MaxArgumentBytes)) throw new CommandException(ErrorCodes.InvalidRequest, "Command line too long");
            IReadOnlyList<string> all = [program, .. arguments];
            return (Join(all), all);
        }
        var (file, rest) = Resolve(command, arguments);
        var line = $"{Quote(file)} {rest}".TrimEnd();
        return line.Length <= MaxLength ? (line, null) : throw new CommandException(ErrorCodes.InvalidRequest, "Command line too long");
    }

    /// <summary>Para lançar sem terminal.</summary>
    public static ProcessStartInfo StartInfo(string command, IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows()) return new ProcessStartInfo(Find(command) ?? throw new CommandException(ErrorCodes.AgentNotInstalled, command), arguments);
        var (file, line) = Resolve(command, arguments);
        return new ProcessStartInfo(file, line);
    }

    /// <summary>O programa a lançar em Windows e a linha de argumentos dele.</summary>
    private static (string File, string Arguments) Resolve(string command, IReadOnlyList<string> arguments)
    {
        var path = Find(command) ?? throw new CommandException(ErrorCodes.AgentNotInstalled, command);
        return Path.GetExtension(path).ToLowerInvariant() is ".cmd" or ".bat" ? ResolveScript(path, arguments) : (path, Join(arguments));
    }

    private static (string, string) ResolveScript(string path, IReadOnlyList<string> arguments)
    {
        // Lançar o .js directamente evita as regras de aspas do cmd.exe.
        var shim = NpmShim().Match(File.ReadAllText(path));
        if (shim.Success && Find("node") is { } node)
        {
            var script = Path.GetFullPath(shim.Groups[1].Value, Path.GetDirectoryName(path)!);
            if (File.Exists(script)) return (node, Join([script, .. arguments]));
        }
        if (arguments.Any(a => a.IndexOfAny(['"', '%', '\r', '\n']) >= 0))
            throw new CommandException(ErrorCodes.InvalidRequest, $"{Path.GetFileName(path)} does not accept these arguments");
        return ("cmd.exe", $"/d /s /c \"{string.Join(' ', arguments.Prepend(path).Select(a => $"\"{a}\""))}\"");
    }

    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public static string? Find(string command)
    {
        string[] extensions = OperatingSystem.IsWindows() ? [".exe", ".com", ".cmd", ".bat"] : [];
        var directories = Path.IsPathFullyQualified(command)
            ? [""]
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var directory in directories)
        {
            var name = Path.Combine(directory, command);
            if (!OperatingSystem.IsWindows() && File.Exists(name) && (File.GetUnixFileMode(name) & AnyExecute) != 0) return name;
            if (extensions.Contains(Path.GetExtension(name).ToLowerInvariant()) && File.Exists(name)) return name;
            foreach (var extension in extensions)
                if (File.Exists(name + extension)) return name + extension;
        }
        return null;
    }

    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    /// <summary>Regras de aspas do CommandLineToArgvW: as barras só se duplicam antes de umas aspas.</summary>
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"')) return argument;
        var result = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            result.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return result.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
