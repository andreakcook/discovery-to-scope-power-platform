using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using DiscoveryToScope.Assist;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Tests;

public class ScopeProposalTests
{
    private static JsonObject Fixture() => JsonNode.Parse(FixtureAssistClient.ReadEmbeddedFixture())!.AsObject();

    private static JsonObject FirstRequirement(JsonObject fixture) => fixture["requirements"]![0]!.AsObject();

    [Fact]
    public void TheFixtureParsesToFifteenRequirementsAndTwentyOneLines()
    {
        var proposal = ScopeProposal.Parse(FixtureAssistClient.ReadEmbeddedFixture());
        Assert.Equal(15, proposal.Requirements.Count);
        Assert.Equal(21, proposal.EstimateCount);
        Assert.All(proposal.Requirements, requirement => Assert.True(requirement.Title.Length <= ScopeProposal.TitleLimit, requirement.Key));
    }

    [Theory]
    [InlineData("fit", "Maybe")]
    [InlineData("type", "Marketing")]
    [InlineData("priority", "Urgent")]
    public void AValueOutsideTheChoicesFailsTheWholeProposal(string field, string value)
    {
        var fixture = Fixture();
        FirstRequirement(fixture)[field] = value;
        var error = Assert.Throws<ProposalException>(() => ScopeProposal.Parse(fixture.ToJsonString()));
        Assert.Contains($"\"{value}\"", error.Message);
    }

    [Fact]
    public void AnEstimateRoleOutsideTheChoicesFails()
    {
        var fixture = Fixture();
        FirstRequirement(fixture)["estimates"]![0]!["role"] = "Salesforce Admin";
        Assert.Throws<ProposalException>(() => ScopeProposal.Parse(fixture.ToJsonString()));
    }

    [Fact]
    public void OutOfScopeItemsCarryNoHours()
    {
        var fixture = Fixture();
        FirstRequirement(fixture)["fit"] = Choices.OutOfScope;
        Assert.Contains("Out of Scope but carries estimate lines", Assert.Throws<ProposalException>(() => ScopeProposal.Parse(fixture.ToJsonString())).Message);
    }

    [Fact]
    public void KeysMustBeUnique()
    {
        var fixture = Fixture();
        fixture["requirements"]![1]!["key"] = "R1";
        Assert.Throws<ProposalException>(() => ScopeProposal.Parse(fixture.ToJsonString()));
    }

    [Fact]
    public void ExtraOrMissingFieldsFail()
    {
        var extra = Fixture();
        FirstRequirement(extra)["approved"] = true;
        Assert.Throws<ProposalException>(() => ScopeProposal.Parse(extra.ToJsonString()));

        var missing = Fixture();
        FirstRequirement(missing).Remove("rationale");
        Assert.Throws<ProposalException>(() => ScopeProposal.Parse(missing.ToJsonString()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"requirements\": []}")]
    public void UnusableRepliesFail(string reply) => Assert.Throws<ProposalException>(() => ScopeProposal.Parse(reply));
}

public class AssistPromptTests
{
    [Fact]
    public void TheSchemaUsesTheChoicesAsEnumsAndAllowsNothingExtra()
    {
        var schema = JsonNode.Parse(JsonSerializer.Serialize(AssistPrompt.ResponseSchema()))!;
        var requirement = schema["properties"]!["requirements"]!["items"]!;
        var estimate = requirement["properties"]!["estimates"]!["items"]!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.False(requirement["additionalProperties"]!.GetValue<bool>());
        Assert.False(estimate["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(8, requirement["required"]!.AsArray().Count);
        Assert.Equal(4, estimate["required"]!.AsArray().Count);
        Assert.Equal(Choices.Fit.Labels, requirement["properties"]!["fit"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal(Choices.Role.Labels, estimate["properties"]!["role"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
    }

    [Fact]
    public void ThePromptOpensWithTheClientsQuestionAndMarksGaps()
    {
        var prompt = AssistPrompt.UserPrompt(new DiscoverySession { Name = "Session", Organization = "Community nonprofit", LeaderQuestion = "Can we open a ninth branch?" });
        Assert.Contains("Opening question: " + AssistPrompt.OpeningQuestion, prompt);
        Assert.Contains("Answer: Can we open a ninth branch?", prompt);
        Assert.Contains("Pains: (not captured)", prompt);
    }
}

/// <summary>Live mode against a recorded HTTP exchange: what is sent, and how a refusal or a cut-off reply is handled.</summary>
public class FoundryClaudeClientTests
{
    private sealed class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        public HttpRequestMessage? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string Reply(string stopReason, string text) => new JsonObject
    {
        ["id"] = "msg_test",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = FoundryClaudeClient.DefaultModel,
        ["stop_reason"] = stopReason,
        ["stop_sequence"] = null,
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 10 },
    }.ToJsonString();

    private static (FoundryClaudeClient Client, RecordingHandler Handler) Client(HttpStatusCode status, string body)
    {
        var handler = new RecordingHandler(status, body);
        var anthropic = new AnthropicClient { ApiKey = "test-only", BaseUrl = "https://example.test", HttpClient = new HttpClient(handler), MaxRetries = 0 };
        return (new FoundryClaudeClient(anthropic, FoundryClaudeClient.DefaultModel), handler);
    }

    [Fact]
    public async Task SendsTheModelTheSchemaAndMediumEffort()
    {
        var (client, handler) = Client(HttpStatusCode.OK, Reply("end_turn", FixtureAssistClient.ReadEmbeddedFixture()));
        var text = await client.ProposeAsync("system", "user");
        Assert.Equal(15, ScopeProposal.Parse(text).Requirements.Count);
        var sent = JsonNode.Parse(handler.RequestBody!)!;
        Assert.Equal("claude-opus-5-5", sent["model"]!.GetValue<string>());
        Assert.Equal("json_schema", sent["output_config"]!["format"]!["type"]!.GetValue<string>());
        Assert.Equal("medium", sent["output_config"]!["effort"]!.GetValue<string>());
        Assert.NotNull(sent["output_config"]!["format"]!["schema"]!["properties"]!["requirements"]);
    }

    [Theory]
    [InlineData("refusal", "declined")]
    [InlineData("max_tokens", "cut off")]
    public async Task ARefusalOrACutOffReplyFailsTheRun(string stopReason, string expected)
    {
        var (client, _) = Client(HttpStatusCode.OK, Reply(stopReason, "{"));
        var error = await Assert.ThrowsAsync<ProposalException>(() => client.ProposeAsync("system", "user"));
        Assert.Contains(expected, error.Message);
    }
}

public class ScopeAssistServiceTests
{
    private sealed class ThrowingClient(Exception error) : IAssistClient
    {
        public string Mode => "Live";

        public string Model => FoundryClaudeClient.DefaultModel;

        public Task<string> ProposeAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken = default) => throw error;
    }

    [Fact]
    public async Task ClaudeProposalsLandAsDraftsWithNoApprover()
    {
        var sampleSession = new SampleSession();
        var result = await sampleSession.ProposeFromFixture();

        Assert.True(result.Success);
        Assert.Equal((15, 21), (result.RequirementsProposed, result.EstimateLinesProposed));
        var drafts = sampleSession.Requirements().Concat(sampleSession.Lines()).ToList();
        Assert.Equal(36, drafts.Count);
        Assert.All(drafts, row =>
        {
            Assert.Equal(Values.Review(Choices.Draft), row[Schema.Review.Status]);
            Assert.Equal(Values.Claude, row[Schema.Review.Source]);
            Assert.Null(row[Schema.Review.ApprovedBy]);
            Assert.Equal(result.RunId, row[Schema.Review.AssistRun]);
        });
        // 416 approved hours in the seeded review, plus 68 for R14 (L and S), which the reviewer declines.
        Assert.Equal(416m + 68m, sampleSession.Lines().Sum(row => (decimal)row[Schema.EstimateLine.Hours]!));
    }

    [Fact]
    public async Task EveryRunIsLoggedWithWhoRanItAndTheOutcome()
    {
        var sampleSession = new SampleSession();
        await sampleSession.ProposeFromFixture();
        var second = await sampleSession.ProposeFromFixture();

        Assert.Equal(ScopeAssistService.Refused, second.Outcome);
        Assert.Contains("36 Claude proposals from an earlier run are still waiting for review", second.Message);
        var runs = sampleSession.Store.Rows(Schema.AssistRun.Table).OrderBy(row => (int?)row["sequence"]).ToList();
        Assert.Equal(2, runs.Count);
        Assert.Equal(Choices.RunOutcome.Value("Success"), runs[0][Schema.AssistRun.Outcome]);
        Assert.Equal(Choices.RunOutcome.Value("Refused"), runs[1][Schema.AssistRun.Outcome]);
        Assert.All(runs, run => Assert.Equal(sampleSession.Reviewer, run[Schema.AssistRun.RunBy]));
        Assert.Equal(36, sampleSession.Requirements().Count + sampleSession.Lines().Count);
    }

    [Fact]
    public async Task ABadReplyWritesNothing()
    {
        var sampleSession = new SampleSession();
        var reply = FixtureAssistClient.ReadEmbeddedFixture().Replace("\"fit\": \"Configure\"", "\"fit\": \"Somewhat\"");
        var result = await new ScopeAssistService(sampleSession.Store, new FixtureAssistClient(reply)).ProposeAsync(sampleSession.SessionId, sampleSession.Reviewer);
        Assert.Equal(ScopeAssistService.Failed, result.Outcome);
        Assert.Empty(sampleSession.Requirements());
        Assert.Single(sampleSession.Store.Rows(Schema.AssistRun.Table));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusalOrANetworkErrorIsLoggedAsFailed(bool refusal)
    {
        var sampleSession = new SampleSession();
        Exception error = refusal ? new ProposalException("Claude declined this request. No proposals were created.") : new HttpRequestException("timeout");
        var result = await new ScopeAssistService(sampleSession.Store, new ThrowingClient(error)).ProposeAsync(sampleSession.SessionId, sampleSession.Reviewer);
        Assert.Equal(ScopeAssistService.Failed, result.Outcome);
        Assert.Empty(sampleSession.Requirements());
        var run = Assert.Single(sampleSession.Store.Rows(Schema.AssistRun.Table));
        Assert.Equal(Choices.RunMode.Value("Live"), run[Schema.AssistRun.Mode]);
    }

    [Fact]
    public async Task IfOneDraftIsRefusedNoneAreKept()
    {
        // No hours mapped for L, so the first L-sized estimate line is refused by the guard mid-write.
        var sampleSession = new SampleSession(EffortHours.Parse("S=8;M=24"));
        var result = await sampleSession.ProposeFromFixture();
        Assert.False(result.Success);
        Assert.StartsWith("Saving the drafts failed, so none were kept", result.Message);
        Assert.Empty(sampleSession.Requirements());
        Assert.Empty(sampleSession.Lines());
        var run = Assert.Single(sampleSession.Store.Rows(Schema.AssistRun.Table));
        Assert.Equal(Choices.RunOutcome.Value("Failed"), run[Schema.AssistRun.Outcome]);
        Assert.Equal(0, run[Schema.AssistRun.RequirementsProposed]);
    }
}
