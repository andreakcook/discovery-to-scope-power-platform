using System;
using System.Collections.Generic;
using System.Globalization;

namespace DiscoveryToScope.Core
{
    /// <summary>What the guards need to read beyond the row being saved. The plug-in answers with queries; the local store answers from memory.</summary>
    public interface IReviewLookups
    {
        /// <summary>The requirement's Review Status option value, or null if it cannot be found.</summary>
        int? RequirementReviewStatus(Guid requirementId);

        /// <summary>Counts for a discovery session's requirements and estimate lines.</summary>
        SessionReview SummarizeSession(Guid sessionId);
    }

    public sealed class SessionReview
    {
        public SessionReview(int drafts, int approvedRequirements, DateTime? lastChange, decimal approvedHours = 0m)
        {
            Drafts = drafts;
            ApprovedRequirements = approvedRequirements;
            LastChange = lastChange;
            ApprovedHours = approvedHours;
        }

        /// <summary>Requirements and estimate lines still in Draft.</summary>
        public int Drafts { get; }

        public int ApprovedRequirements { get; }

        /// <summary>The latest Modified On across the session, its requirements and its estimate lines.</summary>
        public DateTime? LastChange { get; }

        /// <summary>Hours on approved estimate lines under approved, in-scope requirements: what the statement of work totals.</summary>
        public decimal ApprovedHours { get; }
    }

    /// <summary>Hours per effort size. S, M and L are sizes a reviewer agrees to; hours are never typed.</summary>
    public sealed class EffortHours
    {
        public static readonly EffortHours Default = Parse("S=8;M=24;L=60");

        private readonly IReadOnlyDictionary<string, decimal> hoursBySize;

        private EffortHours(IReadOnlyDictionary<string, decimal> hoursBySize)
        {
            this.hoursBySize = hoursBySize;
        }

        /// <summary>
        /// Reads "S=8;M=24;L=60", the format of the plug-in step's configuration string, so a team can
        /// change the mapping in the step registration without a code change.
        /// </summary>
        public static EffortHours Parse(string? configuration)
        {
            if (string.IsNullOrWhiteSpace(configuration))
            {
                return Default;
            }
            var hours = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var pair in configuration!.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=');
                if (parts.Length != 2 || !decimal.TryParse(parts[1].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                {
                    throw new FormatException($"Effort hours must look like S=8;M=24;L=60. Could not read \"{pair}\".");
                }
                hours[parts[0].Trim()] = value;
            }
            return new EffortHours(hours);
        }

        public bool TryGet(string size, out decimal hours) => hoursBySize.TryGetValue(size, out hours);

        public decimal this[string size] => hoursBySize[size];
    }

    /// <summary>
    /// Before-save rules for Estimate Line:
    ///  - Hours come from the effort size (S, M, L), never typed.
    ///  - The shared approval and audit rules in ReviewGuard.
    ///  - A line can be approved only once its requirement is approved, so no hours reach a
    ///    statement of work for work nobody agreed to.
    /// </summary>
    public sealed class EstimateLineGuard
    {
        public const string ApproveRequirementFirst = "Approve the requirement before approving its estimate.";
        public const string UnknownSize = "No hours are mapped for this effort size. Add it to the effort hours on the plug-in step.";

        private static readonly int ApprovedValue = Choices.ReviewStatus.Value(Choices.Approved);

        private readonly EffortHours hours;
        private readonly IReviewLookups lookups;
        private readonly ReviewGuard review = ReviewGuard.ForEstimateLine();

        public EstimateLineGuard(EffortHours hours, IReviewLookups lookups)
        {
            this.hours = hours;
            this.lookups = lookups;
        }

        public void Apply(RowChange change, SaveContext context)
        {
            SetHours(change);
            review.Apply(change, context);
            RequireApprovedRequirement(change);
        }

        // Hours follow the mapping when a line is created or resized. An approved line keeps the hours
        // it was approved with if the mapping later changes.
        private void SetHours(RowChange change)
        {
            var target = change.Target;
            if (!change.IsCreate && !change.Changes(Schema.EstimateLine.EffortSize) && !change.Changes(Schema.EstimateLine.Hours))
            {
                return;
            }
            var size = Choices.EffortSize.Label((int?)change.After(Schema.EstimateLine.EffortSize));
            if (size == null)
            {
                target[Schema.EstimateLine.Hours] = null;
            }
            else if (hours.TryGet(size, out var mapped))
            {
                target[Schema.EstimateLine.Hours] = mapped;
            }
            else
            {
                throw new GuardRejection(UnknownSize);
            }
        }

        private void RequireApprovedRequirement(RowChange change)
        {
            var wasApproved = (int?)change.Before?[Schema.Review.Status] == ApprovedValue;
            var isApproved = (int?)change.After(Schema.Review.Status) == ApprovedValue;
            if (!isApproved || wasApproved)
            {
                return;
            }
            var requirementId = change.After(Schema.EstimateLine.Requirement) as Guid?;
            if (requirementId == null || lookups.RequirementReviewStatus(requirementId.Value) != ApprovedValue)
            {
                throw new GuardRejection(ApproveRequirementFirst);
            }
        }
    }

    internal static class Plural
    {
        public static string Of(int count, string one, string many) => count == 1 ? one : many;
    }
}
