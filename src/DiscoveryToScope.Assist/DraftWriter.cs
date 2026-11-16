using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist;

/// <summary>
/// Turns one validated proposal into the column values of a Draft row. Both stores use it, so the
/// local demo and the Dataverse write path set exactly the same columns: Source is always Claude
/// assist and Review Status is always Draft. Hours are not set here; the estimate line guard maps
/// them from the effort size.
/// </summary>
public static class DraftWriter
{
    public static Dictionary<string, object?> Requirement(Guid sessionId, Guid runId, RequirementProposal item) => new()
    {
        [Schema.Requirement.Session] = sessionId,
        [Schema.Requirement.Title] = item.Title.Length > ScopeProposal.TitleLimit ? item.Title[..ScopeProposal.TitleLimit] : item.Title,
        [Schema.Requirement.Description] = item.Description,
        [Schema.Requirement.Type] = Choices.RequirementType.Value(item.Type),
        [Schema.Requirement.Priority] = Choices.Priority.Value(item.Priority),
        [Schema.Requirement.Fit] = Choices.Fit.Value(item.Fit),
        [Schema.Requirement.Rationale] = item.Rationale,
        [Schema.Requirement.ProposalKey] = item.Key,
        [Schema.Review.Source] = Choices.Source.Value(Choices.ClaudeAssist),
        [Schema.Review.Status] = Choices.ReviewStatus.Value(Choices.Draft),
        [Schema.Review.AssistRun] = runId,
    };

    public static Dictionary<string, object?> EstimateLine(Guid requirementId, Guid runId, EstimateProposal estimate) => new()
    {
        [Schema.EstimateLine.Requirement] = requirementId,
        [Schema.EstimateLine.Phase] = Choices.Phase.Value(estimate.Phase),
        [Schema.EstimateLine.Role] = Choices.Role.Value(estimate.Role),
        [Schema.EstimateLine.EffortSize] = Choices.EffortSize.Value(estimate.Size),
        [Schema.EstimateLine.Assumptions] = estimate.Assumptions,
        [Schema.Review.Source] = Choices.Source.Value(Choices.ClaudeAssist),
        [Schema.Review.Status] = Choices.ReviewStatus.Value(Choices.Draft),
        [Schema.Review.AssistRun] = runId,
    };
}
