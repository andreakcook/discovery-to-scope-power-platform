using System.Text.Json;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist;

/// <summary>What Claude assist reads from a discovery session.</summary>
public sealed class DiscoverySession
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Organization { get; init; } = "";
    public string Engagement { get; init; } = "";
    public string? LeaderQuestion { get; init; }
    public string? Goals { get; init; }
    public string? CurrentState { get; init; }
    public string? Pains { get; init; }
    public string? SystemsInUse { get; init; }
    public string? SuccessMeasures { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// Builds the prompt Claude assist sends, and the JSON schema the reply must match. The allowed
/// values come from the same choice sets the tables use, so a proposal that reaches Dataverse
/// always fits the data model.
/// </summary>
public static class AssistPrompt
{
    public const string OpeningQuestion = "What's the decision standing between you and your next stage of growth?";

    public static string SystemPrompt() => string.Join('\n',
        "You help a Power Platform solution engineer turn one discovery conversation into a first draft of requirements, fit and effort.",
        "A person reviews every line you propose. Nothing you write is accepted until that person approves it, so be specific and say what you assumed.",
        "The platform is Microsoft Power Platform: Dataverse tables, model-driven apps, Power Automate cloud flows, Power BI, and Azure where custom code or an integration is needed. Do not assume any third-party add-on is installed.",
        "Fit: Standard means it works as shipped. Configure means setup with no code (tables, columns, forms, views, flows, reports). Build means custom code or an integration. Out of Scope means the conversation raised it but it belongs elsewhere; say where in the rationale.",
        "Effort sizes: S is about a day, M about three days, L about a week and a half, per role. Give each in-scope requirement one to three estimate lines; Out of Scope requirements get none.",
        "Use the organization's own words. Write in plain language a nonprofit leader would use. Be respectful of every organization and system named.",
        "Give each requirement a short key: R1, R2, and so on. Keep titles under 80 characters.");

    public static string UserPrompt(DiscoverySession session) => string.Join('\n',
        "Discovery session: " + session.Name,
        "Organization: " + session.Organization,
        "",
        "Opening question: " + OpeningQuestion,
        "Answer: " + ValueOrDash(session.LeaderQuestion),
        "",
        "Goals: " + ValueOrDash(session.Goals),
        "Current state: " + ValueOrDash(session.CurrentState),
        "Pains: " + ValueOrDash(session.Pains),
        "Systems in use: " + ValueOrDash(session.SystemsInUse),
        "Success measures: " + ValueOrDash(session.SuccessMeasures),
        "",
        "Session notes:",
        ValueOrDash(session.Notes),
        "",
        "Propose the requirements, their fit, and estimate lines for this session.");

    /// <summary>The structured-output schema: every field required, no extra fields, choices as enums.</summary>
    public static Dictionary<string, JsonElement> ResponseSchema()
    {
        var estimate = ObjectSchema(new Dictionary<string, object>
        {
            ["phase"] = EnumSchema(Choices.Phase),
            ["role"] = EnumSchema(Choices.Role),
            ["size"] = EnumSchema(Choices.EffortSize),
            ["assumptions"] = new Dictionary<string, object> { ["type"] = "string" },
        });
        var requirement = ObjectSchema(new Dictionary<string, object>
        {
            ["key"] = new Dictionary<string, object> { ["type"] = "string" },
            ["title"] = new Dictionary<string, object> { ["type"] = "string" },
            ["description"] = new Dictionary<string, object> { ["type"] = "string" },
            ["type"] = EnumSchema(Choices.RequirementType),
            ["priority"] = EnumSchema(Choices.Priority),
            ["fit"] = EnumSchema(Choices.Fit),
            ["rationale"] = new Dictionary<string, object> { ["type"] = "string" },
            ["estimates"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = estimate },
        });
        var root = ObjectSchema(new Dictionary<string, object>
        {
            ["requirements"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = requirement },
        });
        return root.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value));
    }

    private static Dictionary<string, object> ObjectSchema(Dictionary<string, object> properties) => new()
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = properties.Keys.ToArray(),
        ["additionalProperties"] = false,
    };

    private static Dictionary<string, object> EnumSchema(ChoiceSet choices) => new()
    {
        ["type"] = "string",
        ["enum"] = choices.Labels.ToArray(),
    };

    private static string ValueOrDash(string? value) => string.IsNullOrWhiteSpace(value) ? "(not captured)" : value;
}
