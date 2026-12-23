using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Azure.Core;
using DiscoveryToScope.Assist;
using DiscoveryToScope.Assist.Dataverse;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Tests;

/// <summary>The Web API requests DataverseScopeStore sends, checked against a recording handler. No environment is called.</summary>
public class DataverseScopeStoreTests
{
    private static readonly Uri Environment = new("https://sample-demo.crm.dynamics.com/");

    private sealed class Recorder(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("entra-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    private static (DataverseScopeStore Store, Recorder Recorder) Store(Func<HttpRequestMessage, HttpResponseMessage> respond, Guid caller)
    {
        var recorder = new Recorder(respond);
        return (new DataverseScopeStore(DataverseHttp.Create(Environment, caller, new FakeCredential(), recorder)), recorder);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task EveryRequestRunsAsTheCallerWithAnEntraToken()
    {
        var caller = Guid.NewGuid();
        var (store, recorder) = Store(_ => Json("{\"@odata.count\": 2, \"value\": []}"), caller);
        Assert.Equal(4, await store.CountPendingClaudeDraftsAsync(Guid.NewGuid()));
        Assert.All(recorder.Requests, sent =>
        {
            Assert.Equal(caller.ToString(), sent.Request.Headers.GetValues("CallerObjectId").Single());
            Assert.Equal("Bearer entra-token", sent.Request.Headers.Authorization!.ToString());
            Assert.False(sent.Request.Headers.Contains("x-api-key"));
            Assert.StartsWith("https://sample-demo.crm.dynamics.com/api/data/v9.2/", sent.Request.RequestUri!.ToString());
        });
        Assert.Contains("rvb_source eq 729100000 and rvb_reviewstatus eq 729100000", Uri.UnescapeDataString(recorder.Requests[0].Request.RequestUri!.ToString()));
    }

    [Fact]
    public async Task DraftsGoInOneChangesetWithEstimateLinesNested()
    {
        var proposal = ScopeProposal.Parse(FixtureAssistClient.ReadEmbeddedFixture());
        var batch = DataverseScopeStore.BuildDraftBatch(new Uri(Environment, DataverseScopeStore.ApiPath), Guid.NewGuid(), Guid.NewGuid(), proposal, Guid.NewGuid());
        var body = await batch.ReadAsStringAsync();

        Assert.Single(batch);
        Assert.Equal(15, System.Text.RegularExpressions.Regex.Matches(body, "POST https://sample-demo.crm.dynamics.com/api/data/v9.2/rvb_requirements HTTP/1.1").Count);
        var payloads = body.Split('\n').Where(line => line.StartsWith('{')).Select(line => JsonNode.Parse(line)!).ToList();
        Assert.Equal(15, payloads.Count);
        Assert.All(payloads, payload =>
        {
            Assert.Equal(Values.Review(Choices.Draft), payload["rvb_reviewstatus"]!.GetValue<int>());
            Assert.Equal(Values.Claude, payload["rvb_source"]!.GetValue<int>());
            Assert.Null(payload["rvb_approvedby"]);
            Assert.StartsWith("/rvb_discoverysessions(", payload["rvb_DiscoverySession@odata.bind"]!.GetValue<string>());
        });
        var lines = payloads.SelectMany(payload => payload[DataverseScopeStore.LinesOfRequirement]?.AsArray() ?? []).ToList();
        Assert.Equal(21, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.Equal(Values.Review(Choices.Draft), line!["rvb_reviewstatus"]!.GetValue<int>());
            Assert.Null(line["rvb_Requirement@odata.bind"]);
        });
    }

    [Fact]
    public async Task AFailedChangesetKeepsNothingAndSaysWhy()
    {
        const string failed = "--batchresponse_1\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 400 Bad Request\r\n\r\n" +
            "{\"error\":{\"code\":\"0x80040265\",\"message\":\"Claude proposals start as Draft. A person approves each one.\"}}\r\n--batchresponse_1--";
        var (store, _) = Store(_ => Json(failed), Guid.NewGuid());
        var proposal = ScopeProposal.Parse(FixtureAssistClient.ReadEmbeddedFixture());
        var error = await Assert.ThrowsAsync<DraftWriteException>(() => store.WriteDraftsAsync(Guid.NewGuid(), Guid.NewGuid(), proposal));
        Assert.Equal(ReviewGuard.ClaudeStartsDraft, error.Message);
    }

    [Fact]
    public void TheSowIsReadWithEveryStatusAndTheRendererFilters()
    {
        var doc = JsonNode.Parse("{\"rvb_status\": 729100002, \"rvb_version\": 1, \"rvb_clientquestion\": \"Can we open a ninth branch?\"," +
            "\"rvb_approvedon\": \"2026-11-12T15:00:00Z\", \"rvb_ApprovedBy\": {\"fullname\": \"Test Reviewer\"}}")!;
        var requirements = JsonNode.Parse("{\"value\": [" +
            "{\"rvb_name\": \"Kept\", \"rvb_proposalkey\": \"R1\", \"rvb_priority\": 729100000, \"rvb_fit\": 729100001, \"rvb_reviewstatus\": 729100001," +
            " \"rvb_requirement_estimateline\": [{\"rvb_phase\": 729100001, \"rvb_role\": 729100001, \"rvb_effortsize\": 729100001, \"rvb_hours\": 24, \"rvb_reviewstatus\": 729100001}]}," +
            "{\"rvb_name\": \"Declined\", \"rvb_proposalkey\": \"R2\", \"rvb_priority\": 729100002, \"rvb_fit\": 729100002, \"rvb_reviewstatus\": 729100002," +
            " \"rvb_requirement_estimateline\": [{\"rvb_phase\": 729100001, \"rvb_role\": 729100002, \"rvb_effortsize\": 729100002, \"rvb_hours\": 60, \"rvb_reviewstatus\": 729100002}]}]}")!;
        var sow = DataverseScopeStore.ToSowDocument(doc, new DiscoverySession { Organization = "Multi-branch community nonprofit" }, requirements);
        var renderer = new SowRenderer(sow);
        Assert.Equal(24m, renderer.TotalHours());
        var html = renderer.Render();
        Assert.Contains("Approved by Test Reviewer on November 12, 2026.", html);
        Assert.DoesNotContain("Declined", html);
    }
}

public class StatementOfWorkTests
{
    [Fact]
    public async Task OnlyApprovedItemsReachTheStatementOfWork()
    {
        var sampleSession = new SampleSession();
        await sampleSession.ProposeFromFixture();
        sampleSession.ReviewAll();
        var sow = await new ScopeDocumentService(sampleSession.Store, sampleSession.Clock.Now).GenerateAsync(sampleSession.SessionId);

        Assert.Equal(416m, sow.TotalHours);
        Assert.True(sow.Html.IndexOf("The question", StringComparison.Ordinal) < sow.Html.IndexOf("<h2>Scope</h2>", StringComparison.Ordinal));
        Assert.DoesNotContain("Member self-service mobile app", sow.Html);
        Assert.Contains("Draft for review. Not yet approved.", sow.Html);
        Assert.Single(sampleSession.Store.Notes);
    }

    [Fact]
    public async Task AnApprovedScopeIsNeverRewrittenAndRegeneratingStartsVersionTwo()
    {
        var sampleSession = new SampleSession();
        await sampleSession.ProposeFromFixture();
        sampleSession.ReviewAll();
        var service = new ScopeDocumentService(sampleSession.Store, sampleSession.Clock.Now);
        var first = await service.GenerateAsync(sampleSession.SessionId);
        sampleSession.Store.Update(Schema.ScopeDocument.Table, first.ScopeDocumentId, new() { [Schema.ScopeDocument.Status] = Values.Scope(Choices.InReview) }, sampleSession.Reviewer);
        sampleSession.Store.Update(Schema.ScopeDocument.Table, first.ScopeDocumentId, new() { [Schema.ScopeDocument.Status] = Values.Scope(Choices.Approved) }, sampleSession.Reviewer);

        var second = await service.GenerateAsync(sampleSession.SessionId);

        Assert.NotEqual(first.ScopeDocumentId, second.ScopeDocumentId);
        Assert.Equal(2, second.Version);
        var approved = sampleSession.Store.Get(Schema.ScopeDocument.Table, first.ScopeDocumentId);
        Assert.Equal(Values.Scope(Choices.Approved), approved[Schema.ScopeDocument.Status]);
        Assert.Equal(sampleSession.Reviewer, approved[Schema.ScopeDocument.ApprovedBy]);
    }

    [Fact]
    public async Task RegeneratingAScopeInReviewSendsItBackToDraft()
    {
        var sampleSession = new SampleSession();
        await sampleSession.ProposeFromFixture();
        sampleSession.ReviewAll();
        var service = new ScopeDocumentService(sampleSession.Store, sampleSession.Clock.Now);
        var first = await service.GenerateAsync(sampleSession.SessionId);
        sampleSession.Store.Update(Schema.ScopeDocument.Table, first.ScopeDocumentId, new() { [Schema.ScopeDocument.Status] = Values.Scope(Choices.InReview) }, sampleSession.Reviewer);
        var again = await service.GenerateAsync(sampleSession.SessionId);
        Assert.Equal(first.ScopeDocumentId, again.ScopeDocumentId);
        Assert.Equal(Values.Scope(Choices.Draft), sampleSession.Store.Get(Schema.ScopeDocument.Table, first.ScopeDocumentId)[Schema.ScopeDocument.Status]);
    }

    [Fact]
    public void TheSampleInDocsShowsTheApprovedScope()
    {
        var html = File.ReadAllText(Path.Combine(SampleSession.RepoRoot(), "docs", "sample-sow.html"));
        Assert.Contains("<td>Total estimate</td><td class=\"num\">416</td>", html);
        Assert.DoesNotContain("Approved by", html);
        Assert.DoesNotContain("Member self-service mobile app", html);
        Assert.Contains("R14", File.ReadAllText(Path.Combine(SampleSession.RepoRoot(), "seed", "sample-session.json")));
    }

    [Fact]
    public void KeysSortByNumber() => Assert.True(SowRenderer.KeyNumber("R10") > SowRenderer.KeyNumber("R9"));
}

/// <summary>The solution source and the code name the same choices, columns and relationships.</summary>
public class SolutionSourceTests
{
    private static readonly string Solution = Path.Combine(SampleSession.RepoRoot(), "solution", "DiscoveryToScope");

    private static XElement Entity(string schemaName) => XElement.Load(Path.Combine(Solution, "Entities", schemaName, "Entity.xml"));

    private static XElement? Attribute(XElement entity, string logicalName) =>
        entity.Descendants("attribute").SingleOrDefault(attribute => (string?)attribute.Element("LogicalName") == logicalName);

    public static TheoryData<string, string> ChoiceColumns() => new()
    {
        { "rvb_Requirement", "rvb_reviewstatus" }, { "rvb_Requirement", "rvb_source" }, { "rvb_Requirement", "rvb_type" },
        { "rvb_Requirement", "rvb_priority" }, { "rvb_Requirement", "rvb_fit" }, { "rvb_EstimateLine", "rvb_reviewstatus" },
        { "rvb_EstimateLine", "rvb_source" }, { "rvb_EstimateLine", "rvb_phase" }, { "rvb_EstimateLine", "rvb_role" },
        { "rvb_EstimateLine", "rvb_effortsize" }, { "rvb_ScopeDocument", "rvb_status" }, { "rvb_DiscoverySession", "rvb_sessionstatus" },
        { "rvb_AssistRun", "rvb_mode" }, { "rvb_AssistRun", "rvb_outcome" },
    };

    private static ChoiceSet Expected(string schemaName, string column) => (schemaName, column) switch
    {
        (_, "rvb_reviewstatus") => Choices.ReviewStatus,
        (_, "rvb_source") => Choices.Source,
        (_, "rvb_type") => Choices.RequirementType,
        (_, "rvb_priority") => Choices.Priority,
        (_, "rvb_fit") => Choices.Fit,
        (_, "rvb_phase") => Choices.Phase,
        (_, "rvb_role") => Choices.Role,
        (_, "rvb_effortsize") => Choices.EffortSize,
        ("rvb_ScopeDocument", "rvb_status") => Choices.ScopeStatus,
        (_, "rvb_sessionstatus") => Choices.SessionStatus,
        (_, "rvb_mode") => Choices.RunMode,
        (_, "rvb_outcome") => Choices.RunOutcome,
        _ => throw new ArgumentException(column),
    };

    [Theory]
    [MemberData(nameof(ChoiceColumns))]
    public void EveryChoiceMatchesTheCode(string schemaName, string column)
    {
        var options = Attribute(Entity(schemaName), column)!.Descendants("option")
            .Select(option => ((string)option.Descendants("label").First().Attribute("description")!, (int)option.Attribute("value")!));
        Assert.Equal(Expected(schemaName, column).Options.Select(pair => (pair.Key, pair.Value)), options);
    }

    [Fact]
    public void EveryColumnTheGuardsUseExistsWithTheRightType()
    {
        var types = new Dictionary<ColumnKind, string>
        {
            [ColumnKind.Text] = "nvarchar|ntext", [ColumnKind.Choice] = "picklist", [ColumnKind.Lookup] = "lookup",
            [ColumnKind.DateTime] = "datetime", [ColumnKind.Decimal] = "decimal", [ColumnKind.WholeNumber] = "int",
        };
        foreach (var (table, columns) in Schema.Kinds)
        {
            var entity = Entity(Directory.GetDirectories(Path.Combine(Solution, "Entities")).Select(Path.GetFileName).Single(name => name!.ToLowerInvariant() == table)!);
            foreach (var (column, kind) in columns)
            {
                var attribute = Attribute(entity, column);
                Assert.True(attribute != null, $"{table}.{column} is missing from the solution");
                Assert.Matches($"^({types[kind]})$", (string)attribute.Element("Type")!);
            }
        }
    }

    [Fact]
    public void TheNavigationNamesTheWebApiUsesExist()
    {
        var relationships = Directory.GetFiles(Path.Combine(Solution, "Other", "Relationships"))
            .SelectMany(file => XElement.Load(file).Elements("EntityRelationship")).ToList();
        var names = relationships.Select(relationship => (string)relationship.Attribute("Name")!).ToHashSet();
        Assert.Contains(DataverseScopeStore.LinesOfRequirement, names);
        Assert.Contains(DataverseScopeStore.RequirementsOfSession, names);
        var lookups = relationships.Select(relationship => (string)relationship.Element("ReferencingAttributeName")!).ToHashSet();
        foreach (var navigation in new[] { DataverseScopeStore.SessionNavigation, DataverseScopeStore.RequirementNavigation, DataverseScopeStore.AssistRunNavigation, DataverseScopeStore.AccountNavigation, "rvb_ApprovedBy" })
        {
            Assert.Contains(navigation, lookups);
        }
    }

    [Fact]
    public void BothFlowsCallTheFunctionRoutes()
    {
        var flows = Directory.GetFiles(Path.Combine(Solution, "Workflows"), "*.json").Select(File.ReadAllText).ToList();
        Assert.Contains(flows, flow => flow.Contains("/propose-scope"));
        Assert.Contains(flows, flow => flow.Contains("/generate-sow"));
        Assert.All(flows, flow => Assert.Contains("callerObjectId", flow));
        var functions = File.ReadAllText(Path.Combine(SampleSession.RepoRoot(), "src", "DiscoveryToScope.Functions", "ScopeFunctions.cs"));
        Assert.Contains("Route = \"propose-scope\"", functions);
        Assert.Contains("Route = \"generate-sow\"", functions);
    }
}
