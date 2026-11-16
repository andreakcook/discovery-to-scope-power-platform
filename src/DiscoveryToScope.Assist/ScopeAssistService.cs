using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist;

public sealed record AssistResult(bool Success, string Outcome, string Message, Guid RunId, int RequirementsProposed, int EstimateLinesProposed);

/// <summary>
/// Claude assist for one discovery session: reads the session, asks for proposals, checks them, and
/// writes them as Draft requirements and estimate lines. A person approves each one.
///
///  - Propose, never accept. Every proposal is written as Draft with Source "Claude assist", and the
///    Dataverse plug-in refuses any Claude proposal that tries to arrive Approved.
///  - One batch at a time. If drafts from an earlier run still wait for review, the run is refused,
///    so reviewers never face duplicate proposals.
///  - All or nothing. The reply is validated before any write, and the drafts are written in one
///    transaction; a bad reply or a failed write keeps nothing.
///  - Audit log. Every run that reaches the assist client (Success, Refused, Failed) is an Assist Run
///    row with who ran it, the mode, the model and what happened. Each proposal links to its run.
/// </summary>
public sealed class ScopeAssistService(IScopeStore store, IAssistClient client)
{
    public const string Success = "Success";
    public const string Refused = "Refused";
    public const string Failed = "Failed";

    public async Task<AssistResult> ProposeAsync(Guid sessionId, Guid? userId, CancellationToken cancellationToken = default)
    {
        var session = await store.GetSessionAsync(sessionId, cancellationToken);

        var pending = await store.CountPendingClaudeDraftsAsync(sessionId, cancellationToken);
        if (pending > 0)
        {
            var message = $"{pending} Claude {(pending == 1 ? "proposal" : "proposals")} from an earlier run " +
                $"{(pending == 1 ? "is" : "are")} still waiting for review. Approve or reject {(pending == 1 ? "it" : "them")} first.";
            return await LogAsync(sessionId, userId, Refused, message, 0, 0, cancellationToken);
        }

        ScopeProposal proposal;
        try
        {
            var reply = await client.ProposeAsync(AssistPrompt.SystemPrompt(), AssistPrompt.UserPrompt(session), cancellationToken);
            proposal = ScopeProposal.Parse(reply);
        }
        catch (ProposalException proposalError)
        {
            return await LogAsync(sessionId, userId, Failed, proposalError.Message, 0, 0, cancellationToken);
        }
        catch (HttpRequestException transportError)
        {
            return await LogAsync(sessionId, userId, Failed, "Could not reach Claude on Microsoft Foundry: " + transportError.Message, 0, 0, cancellationToken);
        }

        var result = await LogAsync(
            sessionId,
            userId,
            Success,
            $"{proposal.Requirements.Count} requirements and {proposal.EstimateCount} estimate lines proposed as Draft. " +
            "Nothing is accepted until a person approves each one.",
            proposal.Requirements.Count,
            proposal.EstimateCount,
            cancellationToken);
        try
        {
            await store.WriteDraftsAsync(sessionId, result.RunId, proposal, cancellationToken);
            return result;
        }
        catch (DraftWriteException writeError)
        {
            var message = "Saving the drafts failed, so none were kept: " + writeError.Message;
            await store.MarkRunFailedAsync(result.RunId, message, cancellationToken);
            return result with { Success = false, Outcome = Failed, Message = message, RequirementsProposed = 0, EstimateLinesProposed = 0 };
        }
    }

    private async Task<AssistResult> LogAsync(Guid sessionId, Guid? userId, string outcome, string message, int requirements, int lines, CancellationToken cancellationToken)
    {
        var trimmed = message.Length > 2000 ? message[..2000] : message;
        var runId = await store.CreateRunAsync(new AssistRunEntry
        {
            SessionId = sessionId,
            Mode = client.Mode,
            Model = client.Model,
            Outcome = outcome,
            Message = trimmed,
            RequirementsProposed = requirements,
            EstimateLinesProposed = lines,
            RunBy = userId,
        }, cancellationToken);
        return new AssistResult(outcome == Success, outcome, trimmed, runId, requirements, lines);
    }
}

/// <summary>A draft write the store could not complete. Nothing from that write was kept.</summary>
public sealed class DraftWriteException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record SowResult(Guid ScopeDocumentId, int Version, decimal TotalHours, string Html, string Message);

/// <summary>
/// Generates the draft statement of work for a discovery session.
///  - Reuses the session's latest scope document while it is Draft or In Review. Regenerating a
///    document that is In Review sends it back to Draft, because its content just changed.
///  - An Approved document is never rewritten. Regenerating starts a new version as Draft.
///  - Keeps the rendered HTML on the scope document, so every version stays on record.
/// </summary>
public sealed class ScopeDocumentService(IScopeStore store, Func<DateTime> utcNow)
{
    public async Task<SowResult> GenerateAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var session = await store.GetSessionAsync(sessionId, cancellationToken);
        var latest = await store.GetLatestScopeDocumentAsync(sessionId, cancellationToken);
        var document = latest is { Status: not Choices.Approved }
            ? latest
            : new ScopeDocumentEntry
            {
                SessionId = sessionId,
                Version = latest == null ? 1 : latest.Version + 1,
                Status = Choices.Draft,
            };
        document.Name = Truncate("Scope: " + session.Organization, 70) + " v" + document.Version;
        document.ClientQuestion = session.LeaderQuestion;
        document.GeneratedOn = utcNow();
        if (document.Status == Choices.InReview)
        {
            document.Status = Choices.Draft;
        }
        document.Id = await store.SaveScopeDocumentAsync(document, cancellationToken);

        var renderer = new SowRenderer(await store.LoadSowAsync(document.Id.Value, cancellationToken));
        document.TotalHours = renderer.TotalHours();
        await store.SaveScopeDocumentAsync(document, cancellationToken);

        var html = new SowRenderer(await store.LoadSowAsync(document.Id.Value, cancellationToken)).Render();
        await store.AttachSowAsync(document.Id.Value, $"draft-sow-v{document.Version}.html", html, cancellationToken);
        return new SowResult(document.Id.Value, document.Version, document.TotalHours.Value, html,
            $"Draft statement of work, version {document.Version}, saved with {document.TotalHours.Value:0} approved hours.");
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
