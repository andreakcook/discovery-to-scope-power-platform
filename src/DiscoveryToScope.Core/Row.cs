using System;
using System.Collections.Generic;

namespace DiscoveryToScope.Core
{
    /// <summary>
    /// A row as the guards see it: column logical names to plain values. Choices are option
    /// values (int), lookups are row ids (Guid), dates are UTC DateTime, hours are decimal.
    /// The plug-in maps Dataverse Entity objects to and from this shape; the local store uses it directly.
    /// </summary>
    public sealed class Row
    {
        public Row(string table, Guid id, IDictionary<string, object?>? values = null)
        {
            Table = table;
            Id = id;
            Values = values == null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(values, StringComparer.Ordinal);
        }

        public string Table { get; }

        public Guid Id { get; }

        public Dictionary<string, object?> Values { get; }

        public bool Has(string column) => Values.ContainsKey(column);

        public object? this[string column]
        {
            get => Values.TryGetValue(column, out var value) ? value : null;
            set => Values[column] = value;
        }

        public Row Copy() => new Row(Table, Id, Values);
    }

    /// <summary>
    /// One save, as a Dataverse plug-in sees it in the PreOperation stage: the columns being written
    /// (Target) and the row as it stood before (PreImage, null on create). Guards may add columns
    /// to Target, which is how a stamp or a return to Draft is written in the same save.
    /// </summary>
    public sealed class RowChange
    {
        public RowChange(Row target, Row? before)
        {
            Target = target;
            Before = before;
        }

        public Row Target { get; }

        public Row? Before { get; }

        public bool IsCreate => Before == null;

        /// <summary>The value after this save: the written value if the column is in Target, else the old one.</summary>
        public object? After(string column) => Target.Has(column) ? Target[column] : Before?[column];

        /// <summary>True when Target writes a value that differs from the old one. Text compares case-sensitively.</summary>
        public bool Changes(string column) => Target.Has(column) && !SameValue(Target[column], Before?[column]);

        public static bool SameValue(object? current, object? previous)
        {
            if (current is string currentText && previous is string previousText)
            {
                return string.Equals(currentText, previousText, StringComparison.Ordinal);
            }
            if (current is string emptyText && emptyText.Length == 0 && previous == null)
            {
                return true;
            }
            return Equals(current, previous);
        }
    }

    /// <summary>Who is saving, and when. In a plug-in: context.UserId and the server clock.</summary>
    public sealed class SaveContext
    {
        public SaveContext(Guid userId, DateTime utcNow)
        {
            UserId = userId;
            UtcNow = utcNow;
        }

        public Guid UserId { get; }

        public DateTime UtcNow { get; }
    }

    /// <summary>A save the rules refuse. In a plug-in this becomes InvalidPluginExecutionException, so the whole save rolls back.</summary>
    public sealed class GuardRejection : Exception
    {
        public GuardRejection(string message)
            : base(message)
        {
        }
    }
}
