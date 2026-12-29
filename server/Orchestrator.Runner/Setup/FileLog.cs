using System.Text;

namespace Orchestrator.Runner.Setup;

/// <summary>
/// Log em ficheiro, porque o runner instalado não tem consola. Ao chegar ao limite, o ficheiro passa a
/// runner.old.log e começa outro: nunca ocupa mais do que o dobro do limite.
/// </summary>
public sealed class FileLog(string file, long maxBytes) : ILoggerProvider
{
    private readonly Lock _lock = new();

    public ILogger CreateLogger(string category) => new Logger(this, category);

    public void Write(LogLevel level, string category, string message)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (File.Exists(file) && new FileInfo(file).Length >= maxBytes) File.Move(file, Path.ChangeExtension(file, ".old.log"), true);
                File.AppendAllText(file, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {level} {category}: {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Um problema no log não pode parar o runner.
        }
    }

    public void Dispose() { }

    private sealed class Logger(FileLog log, string category) : ILogger
    {
        private readonly string _name = category[(category.LastIndexOf('.') + 1)..];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => level != LogLevel.None;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            var message = formatter(state, exception);
            log.Write(level, _name, exception is null ? message : $"{message}{Environment.NewLine}{exception}");
        }
    }
}
