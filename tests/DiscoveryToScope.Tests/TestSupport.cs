using DiscoveryToScope.Assist;
using DiscoveryToScope.Assist.Local;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Tests;

/// <summary>A clock that moves one second per read, so change order is always clear.</summary>
public sealed class TickingClock(DateTime start)
{
    private DateTime now = start;

    public DateTime Now() => now = now.AddSeconds(1);

    public DateTime Peek => now;
}

/// <summary>Lookups with fixed answers, for guard tests that need no store.</summary>
public sealed class FixedLookups(int? requirementStatus = null, SessionReview? review = null) : IReviewLookups
{
    public int? RequirementReviewStatus(Guid requirementId) => requirementStatus;

    public SessionReview SummarizeSession(Guid sessionId) => review ?? new SessionReview(0, 1, null);
}

public static class Values
{
    public static int Review(string label) => Choices.ReviewStatus.Value(label);

    public static int Scope(string label) => Choices.ScopeStatus.Value(label);

    public static readonly int Claude = Choices.Source.Value(Choices.ClaudeAssist);
    public static readonly int Person = Choices.Source.Value(Choices.Person);
}

/// <summary>The Riverbend session in a local store, ready for Claude assist.</summary>
public sealed class Riverbend
{
    public Riverbend(EffortHours? hours = null)
    {
        Clock = new TickingClock(new DateTime(2026, 11, 12, 15, 0, 0, DateTimeKind.Utc));
        Store = new LocalScopeStore(Clock.Now, hours);
        Reviewer = Store.AddUser("Test Reviewer");
        Store.CallerId = Reviewer;
        var account = Store.AddAccount("Riverbend Community Association");
        SessionId = Store.CreateSession(account, new Dictionary<string, object?>
        {
            [Schema.Session.Name] = "Discovery with the Riverbend leadership team",
            [Schema.Session.Engagement] = "Riverbend: Member and Program Operations on Power Platform",
            [Schema.Session.LeaderQuestion] = "Whether we can open a ninth branch in 2028 without adding another layer of manual reporting.",
            [Schema.Session.CurrentState] = "Membership and check-ins run in the membership system at the front desk.",
            [Schema.Session.SuccessMeasures] = "Board packet in two days, not two weeks.",
        });
    }

    public TickingClock Clock { get; }

    public LocalScopeStore Store { get; }

    public Guid Reviewer { get; }

    public Guid SessionId { get; }

    public Task<AssistResult> ProposeFromFixture() => new ScopeAssistService(Store, new FixtureAssistClient()).ProposeAsync(SessionId, Reviewer);

    public List<Row> Requirements() => Store.Rows(Schema.Requirement.Table).OrderBy(row => (int?)row["sequence"]).ToList();

    public List<Row> Lines() => Store.Rows(Schema.EstimateLine.Table).OrderBy(row => (int?)row["sequence"]).ToList();

    /// <summary>Approves everything except the requirement with the given key, which is rejected with a note.</summary>
    public void ReviewAll(string declinedKey = "R14")
    {
        var declined = Requirements().Single(row => (string?)row[Schema.Requirement.ProposalKey] == declinedKey).Id;
        foreach (var requirement in Requirements())
        {
            Store.Update(Schema.Requirement.Table, requirement.Id, requirement.Id == declined
                ? new() { [Schema.Review.Status] = Values.Review(Choices.Rejected), [Schema.Review.Note] = "Next year." }
                : new() { [Schema.Review.Status] = Values.Review(Choices.Approved) }, Reviewer);
        }
        foreach (var line in Lines())
        {
            Store.Update(Schema.EstimateLine.Table, line.Id, (Guid?)line[Schema.EstimateLine.Requirement] == declined
                ? new() { [Schema.Review.Status] = Values.Review(Choices.Rejected), [Schema.Review.Note] = "Requirement declined." }
                : new() { [Schema.Review.Status] = Values.Review(Choices.Approved) }, Reviewer);
        }
    }

    public static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DiscoveryToScope.sln")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException("Tests must run inside the repository.");
    }
}
