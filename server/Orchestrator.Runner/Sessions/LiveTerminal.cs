using System.Text;
using System.Text.RegularExpressions;
using Orchestrator.Contracts;
using Orchestrator.Runner.Terminal;

namespace Orchestrator.Runner.Sessions;

/// <summary>O terminal de uma sessão, dentro do host: guarda a saída recente, grava o log e numera cada pedaço.</summary>
public sealed partial class LiveTerminal(IPseudoTerminal terminal, string directory, Action<long, string> onOutput) : IDisposable
{
    public const string LogFile = "output.log";
    public const int BufferLength = 400_000;
    private const int StartupTail = 8000;
    /// <summary>Diálogo de confiança do Claude Code numa pasta nova. Aparece antes de qualquer hook.</summary>
    private const string TrustPrompt = "Yes,Itrustthisfolder";

    private readonly Lock _lock = new();
    private readonly Queue<string> _chunks = new();
    private readonly StreamWriter _log = new(new FileStream(Path.Combine(directory, LogFile), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    private int _length;
    private long _seq;
    private bool _attached;
    private string _startup = "";
    private bool _trustPromptSeen;

    /// <summary>Texto ANSI (títulos e movimentos do cursor), que o terminal pode usar em vez de espaços.</summary>
    [GeneratedRegex(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-9;?]*[ -/]*[@-~]|\s+")]
    private static partial Regex NoiseRegex();

    public Task<int> Run() => terminal.Run(Append);

    private void Append(string data)
    {
        lock (_lock)
        {
            _chunks.Enqueue(data);
            _length += data.Length;
            while (_length > BufferLength && _chunks.Count > 1) _length -= _chunks.Dequeue().Length;
            _seq++;
            _log.Write(data);
            if (!_trustPromptSeen && _seq < 200)
            {
                _startup += data;
                if (_startup.Length > StartupTail) _startup = _startup[^StartupTail..];
                _trustPromptSeen = NoiseRegex().Replace(_startup, "").Contains(TrustPrompt);
                if (_trustPromptSeen) ActivityHook.Save(directory, new(AgentActivity.NeedsAttention, "Claude Code asks whether this folder is trusted."));
            }
            if (_attached) onOutput(_seq, data);
        }
    }

    public (string Text, long Seq) Attach()
    {
        lock (_lock)
        {
            _attached = true;
            var text = new StringBuilder(_length);
            foreach (var chunk in _chunks) text.Append(chunk);
            return (text.ToString(), _seq);
        }
    }

    public void Detach()
    {
        lock (_lock) _attached = false;
    }

    public void Write(string data) => terminal.Write(data);

    public void Resize(int columns, int rows) => terminal.Resize(columns, rows);

    public void Kill() => terminal.Kill();

    public void Dispose()
    {
        terminal.Dispose();
        lock (_lock) _log.Dispose();
    }
}
