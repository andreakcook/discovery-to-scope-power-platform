using System.Text.Json;
using System.Text.Json.Serialization;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist;

/// <summary>A reply that cannot become Drafts. The run is logged as Failed and nothing is written.</summary>
public sealed class ProposalException(string message) : Exception(message);

public sealed class EstimateProposal
{
    [JsonPropertyName("phase"), JsonRequired] public string Phase { get; init; } = "";
    [JsonPropertyName("role"), JsonRequired] public string Role { get; init; } = "";
    [JsonPropertyName("size"), JsonRequired] public string Size { get; init; } = "";
    [JsonPropertyName("assumptions"), JsonRequired] public string Assumptions { get; init; } = "";
}

public sealed class RequirementProposal
{
    [JsonPropertyName("key"), JsonRequired] public string Key { get; init; } = "";
    [JsonPropertyName("title"), JsonRequired] public string Title { get; init; } = "";
    [JsonPropertyName("description"), JsonRequired] public string Description { get; init; } = "";
    [JsonPropertyName("type"), JsonRequired] public string Type { get; init; } = "";
    [JsonPropertyName("priority"), JsonRequired] public string Priority { get; init; } = "";
    [JsonPropertyName("fit"), JsonRequired] public string Fit { get; init; } = "";
    [JsonPropertyName("rationale"), JsonRequired] public string Rationale { get; init; } = "";
    [JsonPropertyName("estimates"), JsonRequired] public List<EstimateProposal> Estimates { get; init; } = [];
}

/// <summary>
/// The proposal JSON Claude assist returns, parsed and checked before anything is written.
/// Any value outside the allowed choices, a missing or extra field, or a duplicate key fails the
/// whole proposal: either every line lands as Draft, or none does.
/// </summary>
public sealed class ScopeProposal
{
    public const int TitleLimit = 80;

    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    [JsonPropertyName("requirements"), JsonRequired] public List<RequirementProposal> Requirements { get; init; } = [];

    public int EstimateCount => Requirements.Sum(requirement => requirement.Estimates.Count);

    public static ScopeProposal Parse(string rawJson)
    {
        ScopeProposal? proposal;
        try
        {
            proposal = JsonSerializer.Deserialize<ScopeProposal>(rawJson, Options);
        }
        catch (JsonException parseError)
        {
            throw new ProposalException("The reply was not valid proposal JSON: " + parseError.Message);
        }
        if (proposal == null)
        {
            throw new ProposalException("The reply was empty.");
        }
        proposal.Validate();
        return proposal;
    }

    private void Validate()
    {
        if (Requirements.Count == 0)
        {
            throw new ProposalException("The reply proposed no requirements.");
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in Requirements)
        {
            var label = string.IsNullOrWhiteSpace(requirement.Key) ? "(no key)" : requirement.Key;
            if (string.IsNullOrWhiteSpace(requirement.Key) || !keys.Add(requirement.Key))
            {
                throw new ProposalException($"Every requirement needs its own key; {label} is missing or repeated.");
            }
            if (string.IsNullOrWhiteSpace(requirement.Title))
            {
                throw new ProposalException($"{label} has no title.");
            }
            Check(label, "type", requirement.Type, Choices.RequirementType);
            Check(label, "priority", requirement.Priority, Choices.Priority);
            Check(label, "fit", requirement.Fit, Choices.Fit);
            if (requirement.Fit == Choices.OutOfScope && requirement.Estimates.Count > 0)
            {
                throw new ProposalException($"{label} is Out of Scope but carries estimate lines.");
            }
            foreach (var estimate in requirement.Estimates)
            {
                Check(label, "phase", estimate.Phase, Choices.Phase);
                Check(label, "role", estimate.Role, Choices.Role);
                Check(label, "size", estimate.Size, Choices.EffortSize);
            }
        }
    }

    private static void Check(string label, string field, string value, ChoiceSet allowed)
    {
        if (!allowed.Contains(value))
        {
            throw new ProposalException($"{label} has {field} \"{value}\", which is not one of: {string.Join(", ", allowed.Labels)}.");
        }
    }
}
