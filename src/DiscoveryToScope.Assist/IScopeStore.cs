using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist;

/// <summary>One row of the assist audit log (rvb_assistrun).</summary>
public sealed class AssistRunEntry
{
    public Guid SessionId { get; init; }
    public string Mode { get; init; } = "";
    public string Model { get; init; } = "";
    public string Outcome { get; init; } = "";
    public string Message { get; init; } = "";
    public int RequirementsProposed { get; init; }
    public int EstimateLinesProposed { get; init; }

    /// <summary>The person, when the caller knows their Dataverse user id. In Dataverse the row's Created By records it either way.</summary>
    public Guid? RunBy { get; init; }
}

/// <summary>The columns of a scope document that the generate step reads and writes.</summary>
public sealed class ScopeDocumentEntry
{
    public Guid? Id { get; set; }
    public Guid SessionId { get; init; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = Choices.Draft;
    public int Version { get; set; } = 1;
    public string? ClientQuestion { get; set; }
    public DateTime? GeneratedOn { get; set; }
    public decimal? TotalHours { get; set; }
}

/// <summary>
/// The Dataverse operations Claude assist and the SOW step need. DataverseScopeStore runs them
/// through the Dataverse Web API as the signed-in user; LocalScopeStore runs them in memory through
/// the same guards the plug-ins run, for the demo and the tests.
/// </summary>
public interface IScopeStore
{
    Task<DiscoverySession> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Claude-sourced requirements and estimate lines on the session that are still Draft.</summary>
    Task<int> CountPendingClaudeDraftsAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<Guid> CreateRunAsync(AssistRunEntry run, CancellationToken cancellationToken = default);

    /// <summary>Records that a run's drafts could not be saved, so none were kept.</summary>
    Task MarkRunFailedAsync(Guid runId, string message, CancellationToken cancellationToken = default);

    /// <summary>Writes every requirement and estimate line as Draft, all or nothing.</summary>
    Task WriteDraftsAsync(Guid sessionId, Guid runId, ScopeProposal proposal, CancellationToken cancellationToken = default);

    Task<ScopeDocumentEntry?> GetLatestScopeDocumentAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<Guid> SaveScopeDocumentAsync(ScopeDocumentEntry document, CancellationToken cancellationToken = default);

    /// <summary>The scope document with its session and every requirement and estimate line, whatever their status. The renderer filters.</summary>
    Task<SowDocument> LoadSowAsync(Guid scopeDocumentId, CancellationToken cancellationToken = default);

    /// <summary>Keeps the rendered HTML on the scope document (a note with an attachment in Dataverse).</summary>
    Task AttachSowAsync(Guid scopeDocumentId, string fileName, string html, CancellationToken cancellationToken = default);
}
