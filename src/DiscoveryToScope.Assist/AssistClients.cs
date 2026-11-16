using Anthropic;
using Anthropic.Foundry;
using Anthropic.Models.Messages;
using Azure.Core;
using Azure.Identity;

namespace DiscoveryToScope.Assist;

/// <summary>Where proposals come from: the stored fixture (default) or Claude on Microsoft Foundry.</summary>
public interface IAssistClient
{
    string Mode { get; }

    string Model { get; }

    /// <summary>Returns the reply text, which must be proposal JSON. Throws ProposalException on a refusal or a cut-off reply.</summary>
    Task<string> ProposeAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fixture mode: returns a stored response written for this demo in the exact shape the live call
/// returns. It was not captured from a live API call. It goes through the same validation and the
/// same Draft-only write path as a live reply. No key, no network.
/// </summary>
public sealed class FixtureAssistClient : IAssistClient
{
    public const string ResourceName = "scope-assist-fixture.json";

    private readonly string reply;

    public FixtureAssistClient(string? reply = null)
    {
        this.reply = reply ?? ReadEmbeddedFixture();
    }

    public string Mode => "Fixture";

    public string Model => "fixture";

    public Task<string> ProposeAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) =>
        Task.FromResult(reply);

    public static string ReadEmbeddedFixture()
    {
        using var stream = typeof(FixtureAssistClient).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new ProposalException($"The fixture {ResourceName} is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// Live mode: one Messages API call to Claude deployed in Microsoft Foundry, through the official
/// Anthropic.Foundry client. It signs in with a Microsoft Entra token (managed identity in Azure,
/// your az login locally), so no API key sits in code, configuration or a Dataverse row.
///
/// Structured outputs (output_config.format) constrain the reply to the proposal schema. A refusal
/// or a cut-off reply fails the run, and nothing is written.
/// </summary>
public sealed class FoundryClaudeClient(IAnthropicClient client, string model) : IAssistClient
{
    public const string DefaultModel = "claude-opus-5-5";
    public const int MaxTokens = 16000;

    public string Mode => "Live";

    public string Model => model;

    /// <summary>Builds the client for a Foundry resource, signed in with Entra ID.</summary>
    public static FoundryClaudeClient ForResource(string resourceName, string? model = null, TokenCredential? credential = null) =>
        new(new AnthropicFoundryClient(new AnthropicFoundryIdentityTokenCredentials(credential ?? new DefaultAzureCredential(), resourceName)),
            string.IsNullOrWhiteSpace(model) ? DefaultModel : model);

    public static MessageCreateParams BuildRequest(string model, string systemPrompt, string userPrompt) => new()
    {
        Model = model,
        MaxTokens = MaxTokens,
        System = systemPrompt,
        OutputConfig = new OutputConfig
        {
            Effort = Effort.Medium,
            Format = new JsonOutputFormat { Schema = AssistPrompt.ResponseSchema() },
        },
        Messages = [new UserMessageParam { Content = userPrompt }],
    };

    public async Task<string> ProposeAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
    {
        var message = await client.Messages.Create(BuildRequest(model, systemPrompt, userPrompt), cancellationToken);
        if (message.StopReason == StopReason.Refusal)
        {
            throw new ProposalException("Claude declined this request. No proposals were created.");
        }
        if (message.StopReason == StopReason.MaxTokens)
        {
            throw new ProposalException("The reply was cut off before it finished. No proposals were created.");
        }
        foreach (var block in message.Content)
        {
            if (block.TryPickText(out var text))
            {
                return text.Text;
            }
        }
        throw new ProposalException("The reply had no text block. No proposals were created.");
    }
}
