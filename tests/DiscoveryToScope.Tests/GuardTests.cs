using DiscoveryToScope.Core;

namespace DiscoveryToScope.Tests;

public class ReviewGuardTests
{
    private static readonly Guid Reviewer = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 12, 15, 0, 0, DateTimeKind.Utc);
    private static readonly SaveContext Context = new(Reviewer, Now);

    private static Row Approved(Guid? approvedBy = null) => new(Schema.Requirement.Table, Guid.NewGuid(), new Dictionary<string, object?>
    {
        [Schema.Requirement.Title] = "One household record across all eight branches",
        [Schema.Requirement.Fit] = Choices.Fit.Value("Configure"),
        [Schema.Review.Source] = Values.Claude,
        [Schema.Review.Status] = Values.Review(Choices.Approved),
        [Schema.Review.ApprovedBy] = approvedBy ?? Guid.NewGuid(),
        [Schema.Review.ApprovedOn] = Now.AddDays(-1),
    });

    private static RowChange Update(Row before, Dictionary<string, object?> values) => new(new Row(before.Table, before.Id, values), before);

    [Fact]
    public void ClaudeProposalsCannotArriveApproved()
    {
        var target = new Row(Schema.Requirement.Table, Guid.NewGuid(), new Dictionary<string, object?>
        {
            [Schema.Review.Source] = Values.Claude,
            [Schema.Review.Status] = Values.Review(Choices.Approved),
        });
        var rejection = Assert.Throws<GuardRejection>(() => ReviewGuard.ForRequirement().Apply(new RowChange(target, null), Context));
        Assert.Equal(ReviewGuard.ClaudeStartsDraft, rejection.Message);
    }

    [Fact]
    public void ClaudeProposalsCannotArriveRejected()
    {
        var target = new Row(Schema.Requirement.Table, Guid.NewGuid(), new Dictionary<string, object?>
        {
            [Schema.Review.Source] = Values.Claude,
            [Schema.Review.Status] = Values.Review(Choices.Rejected),
            [Schema.Review.Note] = "Arrives already decided.",
        });
        Assert.Throws<GuardRejection>(() => ReviewGuard.ForRequirement().Apply(new RowChange(target, null), Context));
    }

    [Fact]
    public void NewRowsDefaultToDraftAndPersonWithNoStamp()
    {
        var target = new Row(Schema.Requirement.Table, Guid.NewGuid(), new Dictionary<string, object?>
        {
            [Schema.Review.ApprovedBy] = Guid.NewGuid(),
            [Schema.Review.ApprovedOn] = Now,
        });
        ReviewGuard.ForRequirement().Apply(new RowChange(target, null), Context);
        Assert.Equal(Values.Review(Choices.Draft), target[Schema.Review.Status]);
        Assert.Equal(Values.Person, target[Schema.Review.Source]);
        Assert.Null(target[Schema.Review.ApprovedBy]);
        Assert.Null(target[Schema.Review.ApprovedOn]);
    }

    [Fact]
    public void ApprovingStampsTheSignedInUserAndTheTime()
    {
        var before = Approved();
        before[Schema.Review.Status] = Values.Review(Choices.Draft);
        before[Schema.Review.ApprovedBy] = null;
        before[Schema.Review.ApprovedOn] = null;
        var change = Update(before, new() { [Schema.Review.Status] = Values.Review(Choices.Approved) });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.Equal(Reviewer, change.Target[Schema.Review.ApprovedBy]);
        Assert.Equal(Now, change.Target[Schema.Review.ApprovedOn]);
    }

    [Fact]
    public void TypingAnApproverWhileApprovingIsRefused()
    {
        var before = Approved();
        before[Schema.Review.Status] = Values.Review(Choices.Draft);
        before[Schema.Review.ApprovedBy] = null;
        var typed = Guid.NewGuid();
        var change = Update(before, new() { [Schema.Review.Status] = Values.Review(Choices.Approved), [Schema.Review.ApprovedBy] = typed });
        Assert.Throws<GuardRejection>(() => ReviewGuard.ForRequirement().Apply(change, Context));
    }

    [Theory]
    [InlineData(Schema.Review.ApprovedBy)]
    [InlineData(Schema.Review.ApprovedOn)]
    public void TheStampCannotBeTyped(string column)
    {
        object value = column == Schema.Review.ApprovedBy ? Guid.NewGuid() : Now.AddHours(1);
        var rejection = Assert.Throws<GuardRejection>(() => ReviewGuard.ForRequirement().Apply(Update(Approved(), new() { [column] = value }), Context));
        Assert.Equal(ReviewGuard.StampLocked, rejection.Message);
    }

    [Fact]
    public void SourceNeverChanges()
    {
        var rejection = Assert.Throws<GuardRejection>(() =>
            ReviewGuard.ForRequirement().Apply(Update(Approved(), new() { [Schema.Review.Source] = Values.Person }), Context));
        Assert.Equal(ReviewGuard.SourceLocked, rejection.Message);
    }

    [Fact]
    public void ReviewStatusCannotBeCleared()
    {
        var rejection = Assert.Throws<GuardRejection>(() =>
            ReviewGuard.ForRequirement().Apply(Update(Approved(), new() { [Schema.Review.Status] = null }), Context));
        Assert.Equal(ReviewGuard.StatusRequired, rejection.Message);
    }

    [Fact]
    public void RejectingNeedsAReviewerNote()
    {
        var rejection = Assert.Throws<GuardRejection>(() =>
            ReviewGuard.ForRequirement().Apply(Update(Approved(), new() { [Schema.Review.Status] = Values.Review(Choices.Rejected), [Schema.Review.Note] = "  " }), Context));
        Assert.Equal(ReviewGuard.NoteToReject, rejection.Message);
    }

    [Fact]
    public void RejectingClearsTheStamp()
    {
        var change = Update(Approved(), new() { [Schema.Review.Status] = Values.Review(Choices.Rejected), [Schema.Review.Note] = "Next year." });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.Null(change.Target[Schema.Review.ApprovedBy]);
        Assert.Null(change.Target[Schema.Review.ApprovedOn]);
    }

    [Theory]
    [InlineData(Schema.Requirement.Title, "A different title")]
    [InlineData(Schema.Requirement.Title, "one household record across all eight branches")]
    [InlineData(Schema.Requirement.Description, "New description")]
    [InlineData(Schema.Requirement.Rationale, "New rationale")]
    [InlineData(Schema.Requirement.ProposalKey, "R99")]
    public void EditingApprovedTextSendsItBackToDraft(string column, string value)
    {
        var change = Update(Approved(), new() { [column] = value });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.Equal(Values.Review(Choices.Draft), change.Target[Schema.Review.Status]);
        Assert.Null(change.Target[Schema.Review.ApprovedBy]);
        Assert.Null(change.Target[Schema.Review.ApprovedOn]);
    }

    [Fact]
    public void EditingApprovedFitSendsItBackToDraft()
    {
        var change = Update(Approved(), new() { [Schema.Requirement.Fit] = Choices.Fit.Value("Build") });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.Equal(Values.Review(Choices.Draft), change.Target[Schema.Review.Status]);
    }

    [Fact]
    public void MovingAnApprovedRequirementToAnotherSessionSendsItBackToDraft()
    {
        var before = Approved();
        before[Schema.Requirement.Session] = Guid.NewGuid();
        var change = Update(before, new() { [Schema.Requirement.Session] = Guid.NewGuid() });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.Equal(Values.Review(Choices.Draft), change.Target[Schema.Review.Status]);
    }

    [Fact]
    public void WritingTheSameValueOrANoteKeepsTheApproval()
    {
        var before = Approved();
        var change = Update(before, new()
        {
            [Schema.Requirement.Title] = before[Schema.Requirement.Title],
            [Schema.Review.Note] = "Checked with the data coordinator.",
        });
        ReviewGuard.ForRequirement().Apply(change, Context);
        Assert.False(change.Target.Has(Schema.Review.Status));
        Assert.False(change.Target.Has(Schema.Review.ApprovedBy));
    }
}

public class EstimateLineGuardTests
{
    private static readonly SaveContext Context = new(Guid.NewGuid(), new DateTime(2026, 11, 12, 15, 0, 0, DateTimeKind.Utc));

    private static Row NewLine(string size, Dictionary<string, object?>? extra = null)
    {
        var values = new Dictionary<string, object?>
        {
            [Schema.EstimateLine.Requirement] = Guid.NewGuid(),
            [Schema.EstimateLine.EffortSize] = Choices.EffortSize.Value(size),
            [Schema.EstimateLine.Hours] = 999m,
        };
        foreach (var (key, value) in extra ?? [])
        {
            values[key] = value;
        }
        return new Row(Schema.EstimateLine.Table, Guid.NewGuid(), values);
    }

    [Theory]
    [InlineData("S", 8)]
    [InlineData("M", 24)]
    [InlineData("L", 60)]
    public void HoursFollowTheSizeNotWhatIsTyped(string size, int hours)
    {
        var target = NewLine(size);
        new EstimateLineGuard(EffortHours.Default, new FixedLookups()).Apply(new RowChange(target, null), Context);
        Assert.Equal((decimal)hours, target[Schema.EstimateLine.Hours]);
    }

    [Fact]
    public void ASizeWithNoHoursIsRefused()
    {
        var guard = new EstimateLineGuard(EffortHours.Parse("S=8;M=24"), new FixedLookups());
        var rejection = Assert.Throws<GuardRejection>(() => guard.Apply(new RowChange(NewLine("L"), null), Context));
        Assert.Equal(EstimateLineGuard.UnknownSize, rejection.Message);
    }

    [Fact]
    public void EffortHoursComeFromTheStepConfiguration()
    {
        var hours = EffortHours.Parse("S=6; M=20; L=50");
        Assert.Equal(50m, hours["L"]);
        Assert.Throws<FormatException>(() => EffortHours.Parse("S=eight"));
        Assert.Equal(24m, EffortHours.Parse("")["M"]);
    }

    [Fact]
    public void AnEstimateWaitsForItsRequirement()
    {
        var guard = new EstimateLineGuard(EffortHours.Default, new FixedLookups(requirementStatus: Values.Review(Choices.Draft)));
        var target = NewLine("M", new() { [Schema.Review.Status] = Values.Review(Choices.Approved) });
        var rejection = Assert.Throws<GuardRejection>(() => guard.Apply(new RowChange(target, null), Context));
        Assert.Equal(EstimateLineGuard.ApproveRequirementFirst, rejection.Message);
    }

    [Fact]
    public void AnEstimateOnAnApprovedRequirementCanBeApproved()
    {
        var guard = new EstimateLineGuard(EffortHours.Default, new FixedLookups(requirementStatus: Values.Review(Choices.Approved)));
        var target = NewLine("M", new() { [Schema.Review.Status] = Values.Review(Choices.Approved) });
        guard.Apply(new RowChange(target, null), Context);
        Assert.Equal(Context.UserId, target[Schema.Review.ApprovedBy]);
    }

    [Fact]
    public void ResizingAnApprovedLineSendsItBackToDraftWithNewHours()
    {
        var before = NewLine("M", new()
        {
            [Schema.EstimateLine.Hours] = 24m,
            [Schema.Review.Status] = Values.Review(Choices.Approved),
            [Schema.Review.ApprovedBy] = Guid.NewGuid(),
            [Schema.Review.ApprovedOn] = Context.UtcNow,
        });
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.EstimateLine.EffortSize] = Choices.EffortSize.Value("L") }), before);
        new EstimateLineGuard(EffortHours.Default, new FixedLookups(Values.Review(Choices.Approved))).Apply(change, Context);
        Assert.Equal(60m, change.Target[Schema.EstimateLine.Hours]);
        Assert.Equal(Values.Review(Choices.Draft), change.Target[Schema.Review.Status]);
    }

    [Fact]
    public void MovingAnApprovedLineUnderAnotherRequirementSendsItBackToDraft()
    {
        var before = NewLine("M", new()
        {
            [Schema.EstimateLine.Hours] = 24m,
            [Schema.Review.Status] = Values.Review(Choices.Approved),
            [Schema.Review.ApprovedBy] = Guid.NewGuid(),
            [Schema.Review.ApprovedOn] = Context.UtcNow,
        });
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.EstimateLine.Requirement] = Guid.NewGuid() }), before);
        new EstimateLineGuard(EffortHours.Default, new FixedLookups(Values.Review(Choices.Draft))).Apply(change, Context);
        Assert.Equal(Values.Review(Choices.Draft), change.Target[Schema.Review.Status]);
        Assert.Null(change.Target[Schema.Review.ApprovedBy]);
    }

    [Fact]
    public void TypingHoursOnAnApprovedLineIsUndoneAndKeepsTheApproval()
    {
        var before = NewLine("M", new()
        {
            [Schema.EstimateLine.Hours] = 24m,
            [Schema.Review.Status] = Values.Review(Choices.Approved),
            [Schema.Review.ApprovedBy] = Guid.NewGuid(),
            [Schema.Review.ApprovedOn] = Context.UtcNow,
        });
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.EstimateLine.Hours] = 5m }), before);
        new EstimateLineGuard(EffortHours.Default, new FixedLookups(Values.Review(Choices.Approved))).Apply(change, Context);
        Assert.Equal(24m, change.Target[Schema.EstimateLine.Hours]);
        Assert.False(change.Target.Has(Schema.Review.Status));
    }
}

public class ScopeDocumentGuardTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 12, 15, 0, 0, DateTimeKind.Utc);
    private static readonly SaveContext Context = new(Guid.NewGuid(), Now);

    private static Row Document(string status, DateTime? generatedOn = null) => new(Schema.ScopeDocument.Table, Guid.NewGuid(), new Dictionary<string, object?>
    {
        [Schema.ScopeDocument.Session] = Session,
        [Schema.ScopeDocument.Status] = Values.Scope(status),
        [Schema.ScopeDocument.Version] = 1,
        [Schema.ScopeDocument.TotalHours] = 416m,
        [Schema.ScopeDocument.GeneratedOn] = generatedOn ?? Now.AddMinutes(-5),
    });

    private static void Move(Row before, string status, SessionReview review) =>
        new ScopeDocumentGuard(new FixedLookups(review: review))
            .Apply(new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.ScopeDocument.Status] = Values.Scope(status) }), before), Context);

    private static readonly SessionReview Ready = new(0, 14, Now.AddMinutes(-10), 416m);

    [Fact]
    public void ScopeCannotAdvanceWhileAnyDraftRemains()
    {
        var rejection = Assert.Throws<GuardRejection>(() => Move(Document(Choices.Draft), Choices.InReview, new SessionReview(1, 14, null)));
        Assert.Equal("1 proposal is still in Draft on this discovery session. Approve or reject each one first.", rejection.Message);
        Assert.Equal(ScopeDocumentGuard.DraftsRemain(36), Assert.Throws<GuardRejection>(() =>
            Move(Document(Choices.Draft), Choices.InReview, new SessionReview(36, 0, null))).Message);
    }

    [Fact]
    public void ScopeNeedsAtLeastOneApprovedRequirement()
    {
        var rejection = Assert.Throws<GuardRejection>(() => Move(Document(Choices.Draft), Choices.InReview, new SessionReview(0, 0, null)));
        Assert.Equal(ScopeDocumentGuard.NothingApproved, rejection.Message);
    }

    [Fact]
    public void ScopeCannotAdvanceIfItemsChangedAfterItWasGenerated()
    {
        var rejection = Assert.Throws<GuardRejection>(() => Move(Document(Choices.Draft), Choices.InReview, new SessionReview(0, 14, Now)));
        Assert.Equal(ScopeDocumentGuard.Stale, rejection.Message);
    }

    [Fact]
    public void ScopeCannotAdvanceWithTypedTotalHours()
    {
        var typed = Document(Choices.Draft);
        typed[Schema.ScopeDocument.TotalHours] = 1m;
        Assert.Equal(ScopeDocumentGuard.HoursMismatch, Assert.Throws<GuardRejection>(() => Move(typed, Choices.InReview, Ready)).Message);
        Move(Document(Choices.Draft), Choices.InReview, Ready);
    }

    [Fact]
    public void ApprovedComesOnlyFromInReview()
    {
        var rejection = Assert.Throws<GuardRejection>(() => Move(Document(Choices.Draft), Choices.Approved, Ready));
        Assert.Equal(ScopeDocumentGuard.ApproveFromInReview, rejection.Message);
    }

    [Fact]
    public void ApprovingStampsTheApprover()
    {
        var before = Document(Choices.InReview);
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.ScopeDocument.Status] = Values.Scope(Choices.Approved) }), before);
        new ScopeDocumentGuard(new FixedLookups(review: Ready)).Apply(change, Context);
        Assert.Equal(Context.UserId, change.Target[Schema.ScopeDocument.ApprovedBy]);
        Assert.Equal(Now, change.Target[Schema.ScopeDocument.ApprovedOn]);
    }

    [Fact]
    public void ANewScopeStartsAsDraft()
    {
        var target = Document(Choices.Approved);
        Assert.Throws<GuardRejection>(() => new ScopeDocumentGuard(new FixedLookups()).Apply(new RowChange(target, null), Context));
    }

    [Fact]
    public void AnApprovedScopeIsLocked()
    {
        var before = Document(Choices.Approved);
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.ScopeDocument.TotalHours] = 300m }), before);
        var rejection = Assert.Throws<GuardRejection>(() => new ScopeDocumentGuard(new FixedLookups()).Apply(change, Context));
        Assert.Equal(ScopeDocumentGuard.ApprovedLocked, rejection.Message);
    }

    [Fact]
    public void ReopeningAnApprovedScopeClearsTheStamp()
    {
        var before = Document(Choices.Approved);
        before[Schema.ScopeDocument.ApprovedBy] = Guid.NewGuid();
        before[Schema.ScopeDocument.ApprovedOn] = Now.AddDays(-1);
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.ScopeDocument.Status] = Values.Scope(Choices.Draft) }), before);
        new ScopeDocumentGuard(new FixedLookups()).Apply(change, Context);
        Assert.Null(change.Target[Schema.ScopeDocument.ApprovedBy]);
    }

    [Fact]
    public void GeneratedOnCannotBeInTheFuture()
    {
        var before = Document(Choices.Draft);
        var change = new RowChange(new Row(before.Table, before.Id, new Dictionary<string, object?> { [Schema.ScopeDocument.GeneratedOn] = Now.AddDays(1) }), before);
        Assert.Equal(ScopeDocumentGuard.FutureDate, Assert.Throws<GuardRejection>(() => new ScopeDocumentGuard(new FixedLookups()).Apply(change, Context)).Message);
    }
}

public class KeepOnRecordGuardTests
{
    [Theory]
    [InlineData(Schema.Session.Table)]
    [InlineData(Schema.Requirement.Table)]
    [InlineData(Schema.EstimateLine.Table)]
    [InlineData(Schema.ScopeDocument.Table)]
    [InlineData(Schema.AssistRun.Table)]
    public void NothingIsEverDeleted(string table)
    {
        Assert.Equal(KeepOnRecordGuard.KeptOnRecord, Assert.Throws<GuardRejection>(() => KeepOnRecordGuard.OnDelete(table)).Message);
    }

    [Fact]
    public void OtherTablesAreNotTouched() => KeepOnRecordGuard.OnDelete("account");
}
