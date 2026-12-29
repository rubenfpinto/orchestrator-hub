using Orchestrator.Hub.Data;

namespace Orchestrator.Hub;

/// <summary>Registo das acções sensíveis: quem entra e o que se manda fazer em cada PC.</summary>
public sealed class Audit(HubDb db, IHttpContextAccessor http)
{
    public async Task Write(string action, Guid? teamId = null, string? detail = null)
    {
        db.AuditEntries.Add(new AuditEntry
        {
            Action = action,
            TeamId = teamId,
            Detail = detail,
            Address = http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
        });
        await db.SaveChangesAsync();
    }
}
