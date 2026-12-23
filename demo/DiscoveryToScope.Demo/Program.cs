using System.Text.Json;
using DiscoveryToScope.Assist;
using DiscoveryToScope.Assist.Local;
using DiscoveryToScope.Core;

// The discovery-to-scope loop on the sample session, end to end, in fixture mode: no Dataverse environment,
// no Azure, no key. Every save goes through the same guards the Dataverse plug-ins run.
// Writes the statement of work to docs/sample-sow.html, with the approval stamp left off the published sample.
//
//   dotnet run --project demo/DiscoveryToScope.Demo

var repoRoot = FindRepoRoot();
var seed = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "seed", "sample-session.json"))).RootElement;
string Text(string name) => seed.GetProperty(name).GetString()!;

// A clock that starts at the same moment and ticks one second per read, so every run prints the same dates.
var clock = new DateTime(2026, 11, 12, 15, 0, 0, DateTimeKind.Utc);
DateTime Now() => clock = clock.AddSeconds(1);

var store = new LocalScopeStore(Now);
var reviewer = store.AddUser(seed.GetProperty("review").GetProperty("reviewer").GetString()!);
store.CallerId = reviewer;
var account = store.AddAccount(Text("organization"));
var sessionId = store.CreateSession(account, new Dictionary<string, object?>
{
    [Schema.Session.Name] = Text("name"),
    [Schema.Session.Engagement] = Text("engagement"),
    [Schema.Session.LeaderQuestion] = Text("leaderQuestion"),
    [Schema.Session.Goals] = Text("goals"),
    [Schema.Session.CurrentState] = Text("currentState"),
    [Schema.Session.Pains] = Text("pains"),
    [Schema.Session.SystemsInUse] = Text("systemsInUse"),
    [Schema.Session.SuccessMeasures] = Text("successMeasures"),
    [Schema.Session.Notes] = Text("notes"),
});
Say($"1. Discovery session saved: {Text("name")}");
Say($"   The question: {Text("leaderQuestion")}");

var assist = new ScopeAssistService(store, new FixtureAssistClient());
var run = await assist.ProposeAsync(sessionId, reviewer);
Say($"2. Claude assist ({run.Outcome}, fixture mode): {run.Message}");

var second = await assist.ProposeAsync(sessionId, reviewer);
Say($"   A second run is refused while drafts wait: {second.Message}");

var requirements = store.Rows(Schema.Requirement.Table).OrderBy(row => (int?)row["sequence"]).ToList();
var lines = store.Rows(Schema.EstimateLine.Table).OrderBy(row => (int?)row["sequence"]).ToList();
var declinedKey = seed.GetProperty("review").GetProperty("declinedKey").GetString()!;
var declined = requirements.Single(row => (string?)row[Schema.Requirement.ProposalKey] == declinedKey);
var approved = Choices.ReviewStatus.Value(Choices.Approved);
var rejected = Choices.ReviewStatus.Value(Choices.Rejected);

Say("3. A person reviews every proposal. The guards, shown by trying what they refuse:");
var sow = new ScopeDocumentService(store, Now);
var draftScope = await sow.GenerateAsync(sessionId);
Expect("Move the scope to In Review with drafts waiting",
    () => store.Update(Schema.ScopeDocument.Table, draftScope.ScopeDocumentId, Status(Choices.ScopeStatus, Choices.InReview), reviewer));
Expect("Approve an estimate line before its requirement",
    () => store.Update(Schema.EstimateLine.Table, lines[0].Id, new() { [Schema.Review.Status] = approved }, reviewer));
Expect($"Reject {declinedKey} with no reviewer note",
    () => store.Update(Schema.Requirement.Table, declined.Id, new() { [Schema.Review.Status] = rejected }, reviewer));
Expect("Type a name into Approved By",
    () => store.Update(Schema.Requirement.Table, requirements[0].Id, new() { [Schema.Review.ApprovedBy] = Guid.NewGuid() }, reviewer));
Expect("Create a Claude proposal that is already Approved",
    () => store.Create(Schema.Requirement.Table, new()
    {
        [Schema.Requirement.Session] = sessionId,
        [Schema.Requirement.Title] = "Arrives approved",
        [Schema.Review.Source] = Choices.Source.Value(Choices.ClaudeAssist),
        [Schema.Review.Status] = approved,
    }, reviewer));

foreach (var requirement in requirements)
{
    store.Update(Schema.Requirement.Table, requirement.Id, requirement.Id == declined.Id
        ? new() { [Schema.Review.Status] = rejected, [Schema.Review.Note] = seed.GetProperty("review").GetProperty("declinedNote").GetString() }
        : new() { [Schema.Review.Status] = approved }, reviewer);
}
foreach (var line in lines)
{
    store.Update(Schema.EstimateLine.Table, line.Id, (Guid?)line[Schema.EstimateLine.Requirement] == declined.Id
        ? new() { [Schema.Review.Status] = rejected, [Schema.Review.Note] = seed.GetProperty("review").GetProperty("declinedLineNote").GetString() }
        : new() { [Schema.Review.Status] = approved }, reviewer);
}
var sample = store.Get(Schema.Requirement.Table, requirements[0].Id);
Say($"   Approved {requirements.Count - 1} requirements and declined {declinedKey}. Each approval is stamped: " +
    $"{store.UserName((Guid)sample[Schema.Review.ApprovedBy]!)}, {(DateTime)sample[Schema.Review.ApprovedOn]!:yyyy-MM-dd HH:mm:ss} UTC.");

var drift = requirements.Single(row => (string?)row[Schema.Requirement.ProposalKey] == "R6");
store.Update(Schema.Requirement.Table, drift.Id, new() { [Schema.Requirement.Fit] = Choices.Fit.Value("Build") }, reviewer);
var afterEdit = store.Get(Schema.Requirement.Table, drift.Id);
Say($"   Editing approved R6 (Fit to Build) sent it back to {Choices.ReviewStatus.Label((int?)afterEdit[Schema.Review.Status])}, " +
    $"Approved By {(afterEdit[Schema.Review.ApprovedBy] == null ? "cleared" : "kept")}.");
store.Update(Schema.Requirement.Table, drift.Id, new() { [Schema.Requirement.Fit] = Choices.Fit.Value("Configure") }, reviewer);
store.Update(Schema.Requirement.Table, drift.Id, new() { [Schema.Review.Status] = approved }, reviewer);
Say("   Put back to Configure and approved again.");
Expect($"Delete the declined {declinedKey}", () => store.Delete(Schema.Requirement.Table, declined.Id, reviewer));

Expect("Move the stale scope to In Review", () => store.Update(Schema.ScopeDocument.Table, draftScope.ScopeDocumentId, Status(Choices.ScopeStatus, Choices.InReview), reviewer));
var final = await sow.GenerateAsync(sessionId);
store.Update(Schema.ScopeDocument.Table, final.ScopeDocumentId, Status(Choices.ScopeStatus, Choices.InReview), reviewer);
store.Update(Schema.ScopeDocument.Table, final.ScopeDocumentId, Status(Choices.ScopeStatus, Choices.Approved), reviewer);
Say($"4. {final.Message} Moved to In Review, then Approved.");

var html = new SowRenderer(await store.LoadSowAsync(final.ScopeDocumentId)).Render(includeApproval: false);
var output = Path.Combine(repoRoot, "docs", "sample-sow.html");
File.WriteAllText(output, html + "\n");
Say($"   Statement of work written to {Path.GetRelativePath(repoRoot, output)} ({final.TotalHours:0} hours).");
return 0;

static Dictionary<string, object?> Status(ChoiceSet choices, string label) => new() { [Schema.ScopeDocument.Status] = choices.Value(label) };

static void Say(string line) => Console.WriteLine(line);

static void Expect(string attempt, Action save)
{
    try
    {
        save();
    }
    catch (GuardRejection rejection)
    {
        Console.WriteLine($"   - {attempt}: refused. \"{rejection.Message}\"");
        return;
    }
    throw new InvalidOperationException($"Expected the guards to refuse: {attempt}");
}

static string FindRepoRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DiscoveryToScope.sln")))
    {
        directory = directory.Parent;
    }
    return directory?.FullName ?? throw new DirectoryNotFoundException("Run the demo from inside the repository.");
}
