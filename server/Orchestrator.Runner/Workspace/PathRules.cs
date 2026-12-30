namespace Orchestrator.Runner.Workspace;

/// <summary>Em Linux, "Docs" e "docs" são pastas diferentes; em Windows e, por omissão, em macOS, são a mesma.</summary>
public static class PathRules
{
    public static StringComparison Comparison { get; } = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    public static StringComparer Comparer { get; } = StringComparer.FromComparison(Comparison);
    /// <summary>Os nomes das variáveis de ambiente só ignoram as maiúsculas em Windows.</summary>
    public static StringComparer Variables { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
