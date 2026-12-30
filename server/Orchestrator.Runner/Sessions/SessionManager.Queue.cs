using System.Collections.Concurrent;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Runner.Sessions;

/// <summary>
/// Os limites e a fila. Só ocupa lugar quem está a trabalhar: um agente à espera do utilizador liberta o seu. Quando
/// ele responde, o agente continua sem passar pela fila, por isso pode haver por momentos mais do que o limite.
/// </summary>
public sealed partial class SessionManager
{
    /// <summary>Um agente acabado de lançar diz que está à espera antes de ler a primeira mensagem.</summary>
    private static readonly TimeSpan StartingTime = TimeSpan.FromMinutes(1);

    /// <summary>Decidir quem entra é um de cada vez: dois pedidos ao mesmo tempo não ficam com o mesmo lugar.</summary>
    private readonly SemaphoreSlim _admission = new(1, 1);
    /// <summary>Têm lugar, mas ainda não começaram a trabalhar.</summary>
    private readonly ConcurrentDictionary<string, (string ProjectId, DateTime At)> _admitted = new();

    /// <summary>Pede ao Hub um lugar na conta, para uma sessão. Null = o Hub não respondeu.</summary>
    public Func<string, string, Task<bool?>>? ReserveAccount { get; set; }

    private SessionInfo WithSlot(SessionInfo info)
    {
        var running = info.Status == SessionStatus.Running;
        if (!running && info.Status != SessionStatus.Queued || running && info.Activity is AgentActivity.Working or AgentActivity.NeedsAttention) _admitted.TryRemove(info.Id, out _);
        var starting = _admitted.TryGetValue(info.Id, out var slot) && DateTime.UtcNow - slot.At < StartingTime;
        // Trabalhou tão pouco que não se chegou a ver.
        if (running && !starting) _admitted.TryRemove(info.Id, out _);
        return info with
        {
            UsesSlot = running && WorksOnFiles(info.Kind)
                && (info.Activity is AgentActivity.Working or AgentActivity.Unknown || info.Activity == AgentActivity.Waiting && starting),
        };
    }

    /// <summary>Dá um lugar à sessão, ou diz que limite a impede.</summary>
    private async Task<WaitReason?> Admit(string id, StartSessionRequest request, string account)
    {
        var projectId = request.ProjectId;
        if (FolderIsBusy(request)) return WaitReason.Folder;
        var busy = _sessions.Values.Where(s => s.Info.UsesSlot).Select(s => (s.Info.Id, s.Info.ProjectId))
            .Concat(_admitted.Select(a => (Id: a.Key, a.Value.ProjectId)).Where(a => _sessions.GetValueOrDefault(a.Id)?.Info.Status is null or SessionStatus.Queued))
            .Distinct().ToList();
        if (busy.Count >= limits.Pc) return WaitReason.Pc;
        if (busy.Count(b => b.ProjectId == projectId) >= limits.Project(projectId)) return WaitReason.Project;
        // Sem o Hub não se sabe o que os outros PCs estão a fazer com a mesma conta: espera.
        var reserved = ReserveAccount is { } reserve ? await reserve(account, id) : null;
        if (reserved != true) return reserved is null ? WaitReason.Hub : WaitReason.Account;
        Claim(id, request);
        _admitted[id] = (projectId, DateTime.UtcNow);
        return null;
    }

    private async Task<T> Admission<T>(Func<Task<T>> action)
    {
        await _admission.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            _admission.Release();
        }
    }

    public Task<SessionInfo> Start(StartSessionRequest request) =>
        request.Kind == SessionKind.Manager ? throw new CommandException(ErrorCodes.InvalidRequest) : Start(request, true);

    /// <param name="remember">Guardar a escolha, para a propor da próxima vez que o utilizador lançar a mesma task.</param>
    private async Task<SessionInfo> Start(StartSessionRequest request, bool remember)
    {
        var id = NewId();
        var plan = await WithRole(Check(request, id));
        var account = await accounts.Key(request.Agent, request.Profile);
        var wait = await Admission(() => Admit(id, plan.Request, account));
        var session = wait is { } reason ? Enqueue(id, plan, account, reason) : await StartAdmitted(id, plan, account);
        if (remember && plan.Task is not null) RememberChoice(plan, request);
        return session;
    }

    private SessionInfo Enqueue(string id, LaunchPlan plan, string account, WaitReason reason)
    {
        var info = NewInfo(id, plan, account) with { Status = SessionStatus.Queued, Wait = reason, QueueOrder = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        Directory.CreateDirectory(DirectoryOf(id));
        lock (_lock) Save(new StoredSession(info, plan.Project.RepoPath, null, Request: plan.Request));
        ShowInQueue(plan);
        Changed?.Invoke(info);
        return info;
    }

    private async Task<SessionInfo> StartAdmitted(string id, LaunchPlan plan, string account)
    {
        try
        {
            var session = await StartNow(id, plan, account);
            _claims.TryRemove(id, out _);
            return session;
        }
        catch
        {
            Unclaim(id, plan.Request);
            _admitted.TryRemove(id, out _);
            throw;
        }
    }

    private List<StoredSession> Queue() =>
        _sessions.Values.Where(s => s.Info.Status == SessionStatus.Queued && !_admitted.ContainsKey(s.Info.Id)).OrderBy(s => s.Info.QueueOrder).ThenBy(s => s.Info.Id).ToList();

    /// <summary>Lança os que já têm lugar. Quem está preso por um limite não atrasa os que esperam por outro.</summary>
    public async Task AdvanceQueue()
    {
        foreach (var queued in Queue())
        {
            var id = queued.Info.Id;
            var admitted = await Admission(async () =>
            {
                // Pode ter sido cancelada entretanto.
                if (!_sessions.TryGetValue(id, out var current) || current.Info is not { Status: SessionStatus.Queued, Account: { } account }) return false;
                try
                {
                    if (await Admit(id, current.Request!, account) is not { } reason) return true;
                    Update(id, s => s with { Wait = reason });
                    return false;
                }
                catch (CommandException)
                {
                    // O projecto ou a task já não existem: o lançamento falha logo a seguir, e fica registado porquê.
                    _admitted[id] = (current.Info.ProjectId, DateTime.UtcNow);
                    return true;
                }
            });
            // Criar uma cópia pode demorar: não atrasa os seguintes.
            if (admitted) _ = StartQueued(queued);
        }
    }

    private async Task StartQueued(StoredSession queued)
    {
        var id = queued.Info.Id;
        try
        {
            // O projecto pode ter mudado enquanto esperava.
            await StartNow(id, await WithRole(Check(queued.Request!, id)), queued.Info.Account!);
            _claims.TryRemove(id, out _);
        }
        catch (Exception e)
        {
            Unclaim(id, queued.Request!);
            LeaveQueue(queued.Info);
            // Ninguém está à espera desta resposta: fica registado na sessão.
            if (e is not CommandException) log.LogError(e, "Queued session {Id} did not start", id);
            Directory.CreateDirectory(DirectoryOf(id));
            var info = queued.Info with
            {
                Status = SessionStatus.Failed, Wait = null, QueueOrder = null, EndedAt = DateTimeOffset.UtcNow,
                Error = (e as CommandException)?.Code ?? ErrorCodes.RunnerError,
            };
            lock (_lock) Save(queued with { Info = info, Request = null });
            // Só agora: com o lugar livre e ainda na fila, era lançada outra vez.
            _admitted.TryRemove(id, out _);
            Changed?.Invoke(info);
        }
    }

    /// <summary>Passa à frente de todas as que esperam neste PC.</summary>
    public SessionInfo MoveToFront(string id)
    {
        if (Get(id).Info.Status != SessionStatus.Queued) throw new CommandException(ErrorCodes.NotQueued);
        var first = Queue().Select(s => s.Info).FirstOrDefault();
        return first is null || first.Id == id ? Get(id).Info : Update(id, s => s with { QueueOrder = first.QueueOrder - 1 });
    }

    /// <summary>Tira da fila. Não fica registo: nada chegou a correr.</summary>
    private Task<SessionInfo> Cancel(string id) => Admission(() =>
    {
        var info = Get(id).Info;
        if (info.Status != SessionStatus.Queued || _admitted.ContainsKey(id)) throw new CommandException(ErrorCodes.NotQueued);
        lock (_lock) _sessions.TryRemove(id, out _);
        DeleteDirectory(DirectoryOf(id));
        LeaveQueue(info);
        return Task.FromResult(info);
    });
}
