using Orchestrator.Contracts;
using Orchestrator.Hub.Data;

namespace Orchestrator.Hub.Push;

public enum NotificationKind { NeedsAttention, Finished, Failed }

public sealed record Notification(NotificationKind Kind, Guid TeamId, string TeamName, SessionInfo Session);

public static class Notifications
{
    /// <summary>Só avisa quando algo muda e precisa do utilizador; null = não há nada a avisar.</summary>
    public static Notification? For(Team team, SessionInfo? previous, SessionInfo current)
    {
        NotificationKind? kind = current switch
        {
            { Status: SessionStatus.Failed } when previous?.Status != SessionStatus.Failed => NotificationKind.Failed,
            { Status: SessionStatus.Running, Activity: AgentActivity.NeedsAttention } when previous?.Activity != AgentActivity.NeedsAttention => NotificationKind.NeedsAttention,
            // Só de "a trabalhar" para "à espera": no arranque o agente também fica à espera, sem ter feito nada.
            { Status: SessionStatus.Running, Activity: AgentActivity.Waiting } when previous?.Activity == AgentActivity.Working => NotificationKind.Finished,
            _ => null,
        };
        return kind is { } k ? new Notification(k, team.Id, team.Name, current) : null;
    }

    public static string Text(Notification n, string language)
    {
        var pt = language == "pt";
        return n.Kind switch
        {
            NotificationKind.NeedsAttention => n.Session.ActivityMessage is { Length: > 0 } message ? message
                : pt ? "O agente precisa de si." : "The agent needs you.",
            NotificationKind.Finished => pt ? "O agente terminou e espera instruções." : "The agent has finished and is waiting for instructions.",
            _ => pt ? "A sessão falhou." : "The session failed.",
        };
    }
}
