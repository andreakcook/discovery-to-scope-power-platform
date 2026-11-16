using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscoveryToScope.Core
{
    /// <summary>
    /// Approval and audit rules shared by Requirement and Estimate Line. Runs before every create
    /// and update, from the form, the Web API, an import or a flow.
    ///
    /// The rules, in the order they run:
    ///  1. Claude proposals start as Draft. Nothing from Claude assist is accepted on create.
    ///  2. Source records who first proposed an item and never changes; Review Status is never blank.
    ///  3. Approved By and Approved On are set by the system, never typed.
    ///  4. Marking a row Approved stamps the signed-in user and the time.
    ///  5. Rejecting needs a reviewer note.
    ///  6. Changing the substance of an Approved row sends it back to Draft and clears the stamp,
    ///     so an approval always covers exactly what was approved.
    /// </summary>
    public sealed class ReviewGuard
    {
        public const string ClaudeStartsDraft = "Claude proposals start as Draft. A person approves each one.";
        public const string SourceLocked = "Source shows who first proposed this item. It does not change, even after a person edits it.";
        public const string StatusRequired = "Review Status cannot be blank. Use Draft, Approved or Rejected.";
        public const string StampLocked = "Approved By and Approved On are set by the system when a person approves.";
        public const string NoteToReject = "Add a reviewer note before rejecting.";

        private static readonly int DraftValue = Choices.ReviewStatus.Value(Choices.Draft);
        private static readonly int ApprovedValue = Choices.ReviewStatus.Value(Choices.Approved);
        private static readonly int RejectedValue = Choices.ReviewStatus.Value(Choices.Rejected);
        private static readonly int ClaudeValue = Choices.Source.Value(Choices.ClaudeAssist);
        private static readonly int PersonValue = Choices.Source.Value(Choices.Person);

        private readonly IReadOnlyList<string> contentColumns;

        public ReviewGuard(IEnumerable<string> contentColumns)
        {
            this.contentColumns = contentColumns.ToList();
        }

        /// <summary>
        /// Requirement columns the statement of work prints, plus the session it belongs to: changing any of
        /// them on an approved requirement returns it to Draft. Moving a row is an edit too.
        /// </summary>
        public static ReviewGuard ForRequirement() => new ReviewGuard(new[]
        {
            Schema.Requirement.Title,
            Schema.Requirement.Description,
            Schema.Requirement.Type,
            Schema.Requirement.Priority,
            Schema.Requirement.Fit,
            Schema.Requirement.Rationale,
            Schema.Requirement.ProposalKey,
            Schema.Requirement.Session,
        });

        /// <summary>Estimate line columns that change what was estimated, plus the requirement it belongs to.</summary>
        public static ReviewGuard ForEstimateLine() => new ReviewGuard(new[]
        {
            Schema.EstimateLine.Phase,
            Schema.EstimateLine.Role,
            Schema.EstimateLine.EffortSize,
            Schema.EstimateLine.Hours,
            Schema.EstimateLine.Assumptions,
            Schema.EstimateLine.Requirement,
        });

        public void Apply(RowChange change, SaveContext context)
        {
            if (change.IsCreate)
            {
                OnCreate(change, context);
            }
            else
            {
                OnUpdate(change, context);
            }
        }

        private static void OnCreate(RowChange change, SaveContext context)
        {
            var target = change.Target;
            if (target[Schema.Review.Status] == null)
            {
                target[Schema.Review.Status] = DraftValue;
            }
            if (target[Schema.Review.Source] == null)
            {
                target[Schema.Review.Source] = PersonValue;
            }
            var status = (int)target[Schema.Review.Status]!;
            if ((int)target[Schema.Review.Source]! == ClaudeValue && status != DraftValue)
            {
                throw new GuardRejection(ClaudeStartsDraft);
            }
            if (status == RejectedValue && IsBlank(target[Schema.Review.Note]))
            {
                throw new GuardRejection(NoteToReject);
            }
            if (status == ApprovedValue)
            {
                Stamp(target, context);
            }
            else
            {
                ClearStamp(target);
            }
        }

        private void OnUpdate(RowChange change, SaveContext context)
        {
            var target = change.Target;
            if (change.Changes(Schema.Review.Source))
            {
                throw new GuardRejection(SourceLocked);
            }
            if (target.Has(Schema.Review.Status) && target[Schema.Review.Status] == null)
            {
                throw new GuardRejection(StatusRequired);
            }
            if (change.Changes(Schema.Review.ApprovedBy) || change.Changes(Schema.Review.ApprovedOn))
            {
                throw new GuardRejection(StampLocked);
            }

            var oldStatus = (int?)change.Before![Schema.Review.Status];
            var newStatus = (int?)change.After(Schema.Review.Status);
            if (newStatus == RejectedValue && IsBlank(change.After(Schema.Review.Note)))
            {
                throw new GuardRejection(NoteToReject);
            }

            if (oldStatus != newStatus && newStatus == ApprovedValue)
            {
                Stamp(target, context);
            }
            else if (oldStatus != newStatus)
            {
                ClearStamp(target);
            }
            else if (newStatus == ApprovedValue && contentColumns.Any(change.Changes))
            {
                target[Schema.Review.Status] = DraftValue;
                ClearStamp(target);
            }
        }

        private static void Stamp(Row target, SaveContext context)
        {
            target[Schema.Review.ApprovedBy] = context.UserId;
            target[Schema.Review.ApprovedOn] = context.UtcNow;
        }

        private static void ClearStamp(Row target)
        {
            target[Schema.Review.ApprovedBy] = null;
            target[Schema.Review.ApprovedOn] = null;
        }

        internal static bool IsBlank(object? value) => value is not string text || string.IsNullOrWhiteSpace(text);
    }
}
