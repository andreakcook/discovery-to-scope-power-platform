using System;

namespace DiscoveryToScope.Core
{
    /// <summary>
    /// Status rules for Scope Document (Draft, In Review, Approved):
    ///  - A new scope document starts as Draft.
    ///  - It moves to In Review or Approved only when no requirement or estimate line on its discovery
    ///    session is still in Draft, at least one requirement is approved, and nothing has changed
    ///    since the draft was last generated, and its Total Hours equals the approved estimate lines.
    ///  - Approved comes only from In Review, and stamps who approved and when.
    ///  - Approved By and Approved On are set by the system, never typed.
    ///  - An approved scope is locked: its question, hours, version, generated date and session do not
    ///    change. A person can reopen it (back to Draft or In Review); the stamp clears and auditing keeps the trail.
    /// </summary>
    public sealed class ScopeDocumentGuard
    {
        public const string StartsDraft = "A scope document starts as Draft.";
        public const string ApproveFromInReview = "Move the scope to In Review before approving it.";
        public const string StampLocked = "Approved By and Approved On are set by the system when a person approves.";
        public const string ApprovedLocked = "An approved scope is locked. Generate the draft SOW again to start a new version.";
        public const string Stale = "Requirements or estimates changed after this draft was generated. Generate the draft SOW again first.";
        public const string NothingApproved = "Approve at least one requirement before this scope moves forward.";
        public const string FutureDate = "Generated On cannot be in the future.";
        public const string NoSession = "Link the scope document to its discovery session before review.";
        public const string HoursMismatch = "Total Hours does not match the approved estimate lines. Generate the draft SOW again first.";

        private static readonly int DraftValue = Choices.ScopeStatus.Value(Choices.Draft);
        private static readonly int InReviewValue = Choices.ScopeStatus.Value(Choices.InReview);
        private static readonly int ApprovedValue = Choices.ScopeStatus.Value(Choices.Approved);

        private static readonly string[] LockedWhenApproved =
        {
            Schema.ScopeDocument.ClientQuestion,
            Schema.ScopeDocument.TotalHours,
            Schema.ScopeDocument.Version,
            Schema.ScopeDocument.GeneratedOn,
            Schema.ScopeDocument.Session,
        };

        private readonly IReviewLookups lookups;

        public ScopeDocumentGuard(IReviewLookups lookups)
        {
            this.lookups = lookups;
        }

        public static string DraftsRemain(int drafts) =>
            drafts + Plural.Of(drafts, " proposal is", " proposals are") +
            " still in Draft on this discovery session. Approve or reject each one first.";

        public void Apply(RowChange change, SaveContext context)
        {
            var target = change.Target;
            if (change.IsCreate)
            {
                if (target[Schema.ScopeDocument.Status] == null)
                {
                    target[Schema.ScopeDocument.Status] = DraftValue;
                }
                if ((int)target[Schema.ScopeDocument.Status]! != DraftValue)
                {
                    throw new GuardRejection(StartsDraft);
                }
                target[Schema.ScopeDocument.ApprovedBy] = null;
                target[Schema.ScopeDocument.ApprovedOn] = null;
                return;
            }

            if (change.Changes(Schema.ScopeDocument.ApprovedBy) || change.Changes(Schema.ScopeDocument.ApprovedOn))
            {
                throw new GuardRejection(StampLocked);
            }
            var oldStatus = (int?)change.Before![Schema.ScopeDocument.Status];
            if (oldStatus == ApprovedValue && Array.Exists(LockedWhenApproved, change.Changes))
            {
                throw new GuardRejection(ApprovedLocked);
            }
            if (change.After(Schema.ScopeDocument.GeneratedOn) is DateTime generated && generated > context.UtcNow)
            {
                throw new GuardRejection(FutureDate);
            }

            var newStatus = (int?)change.After(Schema.ScopeDocument.Status);
            if (newStatus == oldStatus)
            {
                return;
            }
            if (newStatus == ApprovedValue && oldStatus != InReviewValue)
            {
                throw new GuardRejection(ApproveFromInReview);
            }
            if (newStatus == ApprovedValue)
            {
                target[Schema.ScopeDocument.ApprovedBy] = context.UserId;
                target[Schema.ScopeDocument.ApprovedOn] = context.UtcNow;
            }
            else
            {
                target[Schema.ScopeDocument.ApprovedBy] = null;
                target[Schema.ScopeDocument.ApprovedOn] = null;
            }
            if (newStatus == InReviewValue || newStatus == ApprovedValue)
            {
                CheckReadyToAdvance(change);
            }
        }

        private void CheckReadyToAdvance(RowChange change)
        {
            if (!(change.After(Schema.ScopeDocument.Session) is Guid sessionId))
            {
                throw new GuardRejection(NoSession);
            }
            var review = lookups.SummarizeSession(sessionId);
            if (review.Drafts > 0)
            {
                throw new GuardRejection(DraftsRemain(review.Drafts));
            }
            if (review.ApprovedRequirements == 0)
            {
                throw new GuardRejection(NothingApproved);
            }
            var generatedOn = change.After(Schema.ScopeDocument.GeneratedOn) as DateTime?;
            if (generatedOn == null || (review.LastChange != null && review.LastChange > generatedOn))
            {
                throw new GuardRejection(Stale);
            }
            if ((change.After(Schema.ScopeDocument.TotalHours) as decimal? ?? 0m) != review.ApprovedHours)
            {
                throw new GuardRejection(HoursMismatch);
            }
        }
    }

    /// <summary>
    /// Nothing reviewed is ever deleted. Sessions, requirements, estimate lines, scope documents and
    /// assist runs stay on record; a declined proposal is Rejected with the reviewer's note, not removed.
    /// Runs on Delete for all five tables.
    /// </summary>
    public static class KeepOnRecordGuard
    {
        public const string KeptOnRecord =
            "Discovery to Scope keeps every session, proposal, scope and assist run on record. Reject a proposal instead of deleting it.";

        public static readonly string[] Tables =
        {
            Schema.Session.Table,
            Schema.Requirement.Table,
            Schema.EstimateLine.Table,
            Schema.ScopeDocument.Table,
            Schema.AssistRun.Table,
        };

        public static void OnDelete(string table)
        {
            if (Array.IndexOf(Tables, table) >= 0)
            {
                throw new GuardRejection(KeptOnRecord);
            }
        }
    }
}
