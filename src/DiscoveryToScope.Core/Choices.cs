using System;
using System.Collections.Generic;
using System.Linq;

namespace DiscoveryToScope.Core
{
    /// <summary>
    /// One Dataverse choice column: its labels in display order and their option values.
    /// Option values start at 729100000 (publisher prefix rvb, option value prefix 72910).
    /// The solution source under solution/ must carry exactly these labels and values;
    /// SolutionSourceTests checks that they never drift apart.
    /// </summary>
    public sealed class ChoiceSet
    {
        public const int FirstValue = 729100000;

        private readonly Dictionary<string, int> valueByLabel;
        private readonly Dictionary<int, string> labelByValue;

        public ChoiceSet(string column, params string[] labels)
        {
            Column = column;
            Labels = labels;
            valueByLabel = new Dictionary<string, int>(StringComparer.Ordinal);
            labelByValue = new Dictionary<int, string>();
            for (var index = 0; index < labels.Length; index++)
            {
                valueByLabel.Add(labels[index], FirstValue + index);
                labelByValue.Add(FirstValue + index, labels[index]);
            }
        }

        public string Column { get; }

        public IReadOnlyList<string> Labels { get; }

        public int Value(string label)
        {
            if (!valueByLabel.TryGetValue(label, out var value))
            {
                throw new ArgumentException($"\"{label}\" is not one of: {string.Join(", ", Labels)}.", nameof(label));
            }
            return value;
        }

        public bool Contains(string? label) => label != null && valueByLabel.ContainsKey(label);

        public string? Label(int? value) => value.HasValue && labelByValue.TryGetValue(value.Value, out var label) ? label : null;

        public IEnumerable<KeyValuePair<string, int>> Options => Labels.Select(label => new KeyValuePair<string, int>(label, valueByLabel[label]));
    }

    /// <summary>The choice columns, with the same values the Salesforce version uses as picklists.</summary>
    public static class Choices
    {
        public const string Draft = "Draft";
        public const string Approved = "Approved";
        public const string Rejected = "Rejected";
        public const string InReview = "In Review";
        public const string ClaudeAssist = "Claude assist";
        public const string Person = "Person";
        public const string OutOfScope = "Out of Scope";

        public static readonly ChoiceSet ReviewStatus = new ChoiceSet("rvb_reviewstatus", Draft, Approved, Rejected);
        public static readonly ChoiceSet Source = new ChoiceSet("rvb_source", ClaudeAssist, Person);

        public static readonly ChoiceSet RequirementType = new ChoiceSet(
            "rvb_type", "Membership", "Programs", "Data", "Integration", "Reporting", "Security", "Training");
        public static readonly ChoiceSet Priority = new ChoiceSet("rvb_priority", "Must have", "Should have", "Could have");
        public static readonly ChoiceSet Fit = new ChoiceSet("rvb_fit", "Standard", "Configure", "Build", OutOfScope);

        public static readonly ChoiceSet Phase = new ChoiceSet(
            "rvb_phase", "Discover and Design", "Configure and Build", "Data and Integration", "Train and Launch");
        public static readonly ChoiceSet Role = new ChoiceSet(
            "rvb_role", "Solution Architect", "Power Platform Maker", "Developer", "Data Specialist", "Trainer");
        public static readonly ChoiceSet EffortSize = new ChoiceSet("rvb_effortsize", "S", "M", "L");

        public static readonly ChoiceSet ScopeStatus = new ChoiceSet("rvb_status", Draft, InReview, Approved);
        public static readonly ChoiceSet SessionStatus = new ChoiceSet("rvb_sessionstatus", "Planned", "Complete");

        public static readonly ChoiceSet RunMode = new ChoiceSet("rvb_mode", "Fixture", "Live");
        public static readonly ChoiceSet RunOutcome = new ChoiceSet("rvb_outcome", "Success", "Refused", "Failed");
    }
}
