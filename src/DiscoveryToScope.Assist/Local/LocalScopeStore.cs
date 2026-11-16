using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist.Local;

/// <summary>
/// An in-memory stand-in for the Dataverse environment, for the fixture demo and the tests.
///
/// Every create, update and delete goes through the same guards the Dataverse plug-ins run
/// (ReviewGuard, EstimateLineGuard, ScopeDocumentGuard, KeepOnRecordGuard), in the same place in the
/// save: after the caller's values arrive and before the row is stored. A rejected save stores nothing.
/// It is not Dataverse: no security roles, no auditing, no column limits. It exists so the guarded loop
/// can be run and tested without an environment.
/// </summary>
public sealed class LocalScopeStore : IScopeStore, IReviewLookups
{
    private const string ModifiedOn = "modifiedon";
    private const string Sequence = "sequence";

    private readonly Dictionary<string, Dictionary<Guid, Row>> tables = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> accounts = [];
    private readonly Dictionary<Guid, string> users = [];
    private readonly List<(Guid ScopeDocumentId, string FileName, string Html)> notes = [];
    private readonly Func<DateTime> utcNow;
    private readonly EffortHours effortHours;
    private int runNumber;
    private int sequence;

    public LocalScopeStore(Func<DateTime> utcNow, EffortHours? effortHours = null)
    {
        this.utcNow = utcNow;
        this.effortHours = effortHours ?? EffortHours.Default;
    }

    /// <summary>The user the IScopeStore operations run as, like the CallerObjectId header on the Web API.</summary>
    public Guid CallerId { get; set; }

    public IReadOnlyList<(Guid ScopeDocumentId, string FileName, string Html)> Notes => notes;

    public Guid AddUser(string fullName)
    {
        var id = Guid.NewGuid();
        users[id] = fullName;
        return id;
    }

    public Guid AddAccount(string name)
    {
        var id = Guid.NewGuid();
        accounts[id] = name;
        return id;
    }

    public string UserName(Guid id) => users.TryGetValue(id, out var name) ? name : "(unknown user)";

    public IEnumerable<Row> Rows(string table) => Table(table).Values.Select(row => row.Copy());

    public Row Get(string table, Guid id) =>
        Table(table).TryGetValue(id, out var row) ? row.Copy() : throw new KeyNotFoundException($"No {table} row {id}.");

    // ---------- the save pipeline ----------

    public Guid Create(string table, Dictionary<string, object?> values, Guid userId)
    {
        var target = new Row(table, Guid.NewGuid(), values);
        RunGuards(new RowChange(target, null), userId);
        target[ModifiedOn] = utcNow();
        target[Sequence] = ++sequence;
        Table(table)[target.Id] = target;
        return target.Id;
    }

    public void Update(string table, Guid id, Dictionary<string, object?> values, Guid userId)
    {
        var stored = Get(table, id);
        var target = new Row(table, id, values);
        RunGuards(new RowChange(target, stored), userId);
        var updated = Table(table)[id];
        foreach (var (column, value) in target.Values)
        {
            updated[column] = value;
        }
        updated[ModifiedOn] = utcNow();
    }

    public void Delete(string table, Guid id, Guid userId)
    {
        Get(table, id);
        KeepOnRecordGuard.OnDelete(table);
        Table(table).Remove(id);
    }

    private void RunGuards(RowChange change, Guid userId)
    {
        var context = new SaveContext(userId, utcNow());
        switch (change.Target.Table)
        {
            case Schema.Requirement.Table:
                ReviewGuard.ForRequirement().Apply(change, context);
                break;
            case Schema.EstimateLine.Table:
                new EstimateLineGuard(effortHours, this).Apply(change, context);
                break;
            case Schema.ScopeDocument.Table:
                new ScopeDocumentGuard(this).Apply(change, context);
                break;
        }
    }

    /// <summary>All or nothing, like a Web API changeset: if the action throws, every table returns to how it was.</summary>
    private void InTransaction(Action action)
    {
        var snapshot = tables.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToDictionary(row => row.Key, row => row.Value.Copy()),
            StringComparer.Ordinal);
        try
        {
            action();
        }
        catch
        {
            tables.Clear();
            foreach (var (name, rows) in snapshot)
            {
                tables[name] = rows;
            }
            throw;
        }
    }

    private Dictionary<Guid, Row> Table(string table)
    {
        if (!tables.TryGetValue(table, out var rows))
        {
            rows = [];
            tables[table] = rows;
        }
        return rows;
    }

    // ---------- IReviewLookups (what the plug-ins query) ----------

    public int? RequirementReviewStatus(Guid requirementId) =>
        Table(Schema.Requirement.Table).TryGetValue(requirementId, out var row) ? (int?)row[Schema.Review.Status] : null;

    public SessionReview SummarizeSession(Guid sessionId)
    {
        var draft = Choices.ReviewStatus.Value(Choices.Draft);
        var approved = Choices.ReviewStatus.Value(Choices.Approved);
        var requirements = RequirementsOf(sessionId).ToList();
        var lines = LinesOf(requirements.Select(row => row.Id)).ToList();
        var changes = requirements.Concat(lines)
            .Append(Table(Schema.Session.Table)[sessionId])
            .Select(row => (DateTime?)row[ModifiedOn]);
        var outOfScope = Choices.Fit.Value(Choices.OutOfScope);
        var printed = requirements
            .Where(row => (int?)row[Schema.Review.Status] == approved && (int?)row[Schema.Requirement.Fit] != outOfScope)
            .Select(row => row.Id)
            .ToHashSet();
        var approvedHours = lines
            .Where(row => (int?)row[Schema.Review.Status] == approved && row[Schema.EstimateLine.Requirement] is Guid id && printed.Contains(id))
            .Sum(row => (decimal?)row[Schema.EstimateLine.Hours] ?? 0m);
        return new SessionReview(
            requirements.Concat(lines).Count(row => (int?)row[Schema.Review.Status] == draft),
            requirements.Count(row => (int?)row[Schema.Review.Status] == approved),
            changes.Max(),
            approvedHours);
    }

    private IEnumerable<Row> RequirementsOf(Guid sessionId) =>
        Table(Schema.Requirement.Table).Values
            .Where(row => row[Schema.Requirement.Session] as Guid? == sessionId)
            .OrderBy(row => (int?)row[Sequence]);

    private IEnumerable<Row> LinesOf(IEnumerable<Guid> requirementIds)
    {
        var ids = requirementIds.ToHashSet();
        return Table(Schema.EstimateLine.Table).Values.Where(row => row[Schema.EstimateLine.Requirement] is Guid id && ids.Contains(id));
    }

    // ---------- IScopeStore ----------

    public Guid CreateSession(Guid accountId, IDictionary<string, object?> values)
    {
        var row = new Dictionary<string, object?>(values) { [Schema.Session.Account] = accountId };
        return Create(Schema.Session.Table, row, CallerId);
    }

    public Task<DiscoverySession> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var row = Get(Schema.Session.Table, sessionId);
        return Task.FromResult(new DiscoverySession
        {
            Id = sessionId,
            Name = (string?)row[Schema.Session.Name] ?? "",
            Organization = row[Schema.Session.Account] is Guid account && accounts.TryGetValue(account, out var name) ? name : "",
            Engagement = (string?)row[Schema.Session.Engagement] ?? "",
            LeaderQuestion = (string?)row[Schema.Session.LeaderQuestion],
            Goals = (string?)row[Schema.Session.Goals],
            CurrentState = (string?)row[Schema.Session.CurrentState],
            Pains = (string?)row[Schema.Session.Pains],
            SystemsInUse = (string?)row[Schema.Session.SystemsInUse],
            SuccessMeasures = (string?)row[Schema.Session.SuccessMeasures],
            Notes = (string?)row[Schema.Session.Notes],
        });
    }

    public Task<int> CountPendingClaudeDraftsAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var requirements = RequirementsOf(sessionId).ToList();
        var count = requirements.Concat(LinesOf(requirements.Select(row => row.Id))).Count(IsPendingClaudeDraft);
        return Task.FromResult(count);
    }

    private static bool IsPendingClaudeDraft(Row row) =>
        (int?)row[Schema.Review.Source] == Choices.Source.Value(Choices.ClaudeAssist) &&
        (int?)row[Schema.Review.Status] == Choices.ReviewStatus.Value(Choices.Draft);

    public Task<Guid> CreateRunAsync(AssistRunEntry run, CancellationToken cancellationToken = default)
    {
        runNumber++;
        var id = Create(Schema.AssistRun.Table, new Dictionary<string, object?>
        {
            ["rvb_name"] = $"RUN-{runNumber:0000}",
            [Schema.AssistRun.Session] = run.SessionId,
            [Schema.AssistRun.Mode] = Choices.RunMode.Value(run.Mode),
            [Schema.AssistRun.Model] = run.Model,
            [Schema.AssistRun.Outcome] = Choices.RunOutcome.Value(run.Outcome),
            [Schema.AssistRun.Message] = run.Message,
            [Schema.AssistRun.RequirementsProposed] = run.RequirementsProposed,
            [Schema.AssistRun.EstimateLinesProposed] = run.EstimateLinesProposed,
            [Schema.AssistRun.RunBy] = run.RunBy,
        }, CallerId);
        return Task.FromResult(id);
    }

    public Task MarkRunFailedAsync(Guid runId, string message, CancellationToken cancellationToken = default)
    {
        Update(Schema.AssistRun.Table, runId, new Dictionary<string, object?>
        {
            [Schema.AssistRun.Outcome] = Choices.RunOutcome.Value(ScopeAssistService.Failed),
            [Schema.AssistRun.Message] = message,
            [Schema.AssistRun.RequirementsProposed] = 0,
            [Schema.AssistRun.EstimateLinesProposed] = 0,
        }, CallerId);
        return Task.CompletedTask;
    }

    public Task WriteDraftsAsync(Guid sessionId, Guid runId, ScopeProposal proposal, CancellationToken cancellationToken = default)
    {
        try
        {
            InTransaction(() =>
            {
                foreach (var item in proposal.Requirements)
                {
                    var requirementId = Create(Schema.Requirement.Table, DraftWriter.Requirement(sessionId, runId, item), CallerId);
                    foreach (var estimate in item.Estimates)
                    {
                        Create(Schema.EstimateLine.Table, DraftWriter.EstimateLine(requirementId, runId, estimate), CallerId);
                    }
                }
            });
        }
        catch (GuardRejection rejection)
        {
            throw new DraftWriteException(rejection.Message, rejection);
        }
        return Task.CompletedTask;
    }

    public Task<ScopeDocumentEntry?> GetLatestScopeDocumentAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var latest = Table(Schema.ScopeDocument.Table).Values
            .Where(row => row[Schema.ScopeDocument.Session] as Guid? == sessionId)
            .OrderByDescending(row => (int?)row[Schema.ScopeDocument.Version] ?? 0)
            .FirstOrDefault();
        return Task.FromResult(latest == null ? null : new ScopeDocumentEntry
        {
            Id = latest.Id,
            SessionId = sessionId,
            Name = (string?)latest[Schema.ScopeDocument.Name] ?? "",
            Status = Choices.ScopeStatus.Label((int?)latest[Schema.ScopeDocument.Status]) ?? Choices.Draft,
            Version = (int?)latest[Schema.ScopeDocument.Version] ?? 1,
            ClientQuestion = (string?)latest[Schema.ScopeDocument.ClientQuestion],
            GeneratedOn = (DateTime?)latest[Schema.ScopeDocument.GeneratedOn],
            TotalHours = (decimal?)latest[Schema.ScopeDocument.TotalHours],
        });
    }

    public Task<Guid> SaveScopeDocumentAsync(ScopeDocumentEntry document, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, object?>
        {
            [Schema.ScopeDocument.Name] = document.Name,
            [Schema.ScopeDocument.Session] = document.SessionId,
            [Schema.ScopeDocument.Status] = Choices.ScopeStatus.Value(document.Status),
            [Schema.ScopeDocument.Version] = document.Version,
            [Schema.ScopeDocument.ClientQuestion] = document.ClientQuestion,
            [Schema.ScopeDocument.GeneratedOn] = document.GeneratedOn,
            [Schema.ScopeDocument.TotalHours] = document.TotalHours,
        };
        if (document.Id is Guid id)
        {
            Update(Schema.ScopeDocument.Table, id, values, CallerId);
            return Task.FromResult(id);
        }
        return Task.FromResult(Create(Schema.ScopeDocument.Table, values, CallerId));
    }

    public async Task<SowDocument> LoadSowAsync(Guid scopeDocumentId, CancellationToken cancellationToken = default)
    {
        var row = Get(Schema.ScopeDocument.Table, scopeDocumentId);
        var sessionId = (Guid)row[Schema.ScopeDocument.Session]!;
        var session = await GetSessionAsync(sessionId, cancellationToken);
        var document = new SowDocument
        {
            Organization = session.Organization,
            Engagement = session.Engagement,
            Status = Choices.ScopeStatus.Label((int?)row[Schema.ScopeDocument.Status]) ?? Choices.Draft,
            Version = (int?)row[Schema.ScopeDocument.Version] ?? 1,
            ClientQuestion = (string?)row[Schema.ScopeDocument.ClientQuestion],
            GeneratedOn = (DateTime?)row[Schema.ScopeDocument.GeneratedOn],
            ApprovedByName = row[Schema.ScopeDocument.ApprovedBy] is Guid approver ? UserName(approver) : null,
            ApprovedOn = (DateTime?)row[Schema.ScopeDocument.ApprovedOn],
            CurrentState = session.CurrentState,
            SuccessMeasures = session.SuccessMeasures,
        };
        foreach (var requirement in RequirementsOf(sessionId))
        {
            var sow = new SowRequirement
            {
                Key = (string?)requirement[Schema.Requirement.ProposalKey],
                Title = (string?)requirement[Schema.Requirement.Title] ?? "",
                Description = (string?)requirement[Schema.Requirement.Description],
                Priority = Choices.Priority.Label((int?)requirement[Schema.Requirement.Priority]),
                Fit = Choices.Fit.Label((int?)requirement[Schema.Requirement.Fit]),
                Rationale = (string?)requirement[Schema.Requirement.Rationale],
                ReviewStatus = Choices.ReviewStatus.Label((int?)requirement[Schema.Review.Status]) ?? Choices.Draft,
            };
            foreach (var line in LinesOf([requirement.Id]).OrderBy(line => (int?)line[Sequence]))
            {
                sow.Lines.Add(new SowLine
                {
                    Phase = Choices.Phase.Label((int?)line[Schema.EstimateLine.Phase]) ?? "",
                    Role = Choices.Role.Label((int?)line[Schema.EstimateLine.Role]) ?? "",
                    Size = Choices.EffortSize.Label((int?)line[Schema.EstimateLine.EffortSize]) ?? "",
                    Hours = (decimal?)line[Schema.EstimateLine.Hours],
                    Assumptions = (string?)line[Schema.EstimateLine.Assumptions],
                    ReviewStatus = Choices.ReviewStatus.Label((int?)line[Schema.Review.Status]) ?? Choices.Draft,
                });
            }
            document.Requirements.Add(sow);
        }
        return document;
    }

    public Task AttachSowAsync(Guid scopeDocumentId, string fileName, string html, CancellationToken cancellationToken = default)
    {
        notes.Add((scopeDocumentId, fileName, html));
        return Task.CompletedTask;
    }
}
