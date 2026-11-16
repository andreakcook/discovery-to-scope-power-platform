using System;
using System.Collections.Generic;
using System.Linq;
using DiscoveryToScope.Core;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace DiscoveryToScope.Plugins
{
    /// <summary>
    /// Shared plug-in plumbing. Each guard plug-in is registered on Create and Update, PreOperation,
    /// synchronous, with a PreImage named "PreImage" on Update. PreOperation runs inside the save's
    /// transaction, after the caller's values arrive and before the row is written, so a refusal rolls
    /// the whole save back and a change to Target (a stamp, a return to Draft) is saved with it.
    /// </summary>
    public abstract class GuardPlugin : IPlugin
    {
        public const string PreImage = "PreImage";

        public void Execute(IServiceProvider serviceProvider)
        {
            var context = serviceProvider.GetService(typeof(IPluginExecutionContext)) as IPluginExecutionContext
                ?? throw new InvalidPluginExecutionException("No plug-in execution context was provided.");
            var factory = serviceProvider.GetService(typeof(IOrganizationServiceFactory)) as IOrganizationServiceFactory
                ?? throw new InvalidPluginExecutionException("No organization service factory was provided.");
            // Lookups run as the system, so the rules count every draft on a session, not only the rows this user can read.
            var lookups = new DataverseLookups(factory.CreateOrganizationService(null));
            try
            {
                Run(context, lookups);
            }
            catch (GuardRejection rejection)
            {
                throw new InvalidPluginExecutionException(rejection.Message);
            }
        }

        protected abstract void Run(IPluginExecutionContext context, DataverseLookups lookups);

        protected static void ApplyToSave(IPluginExecutionContext context, Action<RowChange, SaveContext> guard)
        {
            var target = (Entity)context.InputParameters["Target"];
            var kinds = Schema.Kinds[target.LogicalName];
            var before = context.MessageName == "Update" && context.PreEntityImages.TryGetValue(PreImage, out var image)
                ? EntityMapper.ToRow(image, kinds)
                : null;
            if (context.MessageName == "Update" && before == null)
            {
                throw new InvalidPluginExecutionException("The step is missing its PreImage. Register a PreImage named \"PreImage\" with all columns.");
            }
            var change = new RowChange(EntityMapper.ToRow(target, kinds), before);
            guard(change, new SaveContext(context.UserId, DateTime.UtcNow));
            EntityMapper.WriteBack(change.Target, target, kinds);
        }
    }

    /// <summary>rvb_requirement, Create and Update, PreOperation.</summary>
    public sealed class RequirementGuardPlugin : GuardPlugin
    {
        protected override void Run(IPluginExecutionContext context, DataverseLookups lookups) =>
            ApplyToSave(context, ReviewGuard.ForRequirement().Apply);
    }

    /// <summary>
    /// rvb_estimateline, Create and Update, PreOperation. The step's unsecure configuration holds the
    /// effort hours ("S=8;M=24;L=60"); leave it empty for the default.
    /// </summary>
    public sealed class EstimateLineGuardPlugin : GuardPlugin
    {
        private readonly EffortHours hours;

        public EstimateLineGuardPlugin(string unsecureConfiguration, string secureConfiguration)
        {
            hours = EffortHours.Parse(unsecureConfiguration);
        }

        protected override void Run(IPluginExecutionContext context, DataverseLookups lookups) =>
            ApplyToSave(context, new EstimateLineGuard(hours, lookups).Apply);
    }

    /// <summary>rvb_scopedocument, Create and Update, PreOperation.</summary>
    public sealed class ScopeDocumentGuardPlugin : GuardPlugin
    {
        protected override void Run(IPluginExecutionContext context, DataverseLookups lookups) =>
            ApplyToSave(context, new ScopeDocumentGuard(lookups).Apply);
    }

    /// <summary>All five tables, Delete, PreValidation: nothing reviewed is ever deleted.</summary>
    public sealed class KeepOnRecordPlugin : GuardPlugin
    {
        protected override void Run(IPluginExecutionContext context, DataverseLookups lookups) =>
            KeepOnRecordGuard.OnDelete(context.PrimaryEntityName);
    }

    /// <summary>Maps Dataverse attribute types to the plain values the guards use, and back.</summary>
    public static class EntityMapper
    {
        public static Row ToRow(Entity entity, IReadOnlyDictionary<string, ColumnKind> kinds)
        {
            var row = new Row(entity.LogicalName, entity.Id);
            foreach (var attribute in entity.Attributes)
            {
                if (kinds.ContainsKey(attribute.Key))
                {
                    row[attribute.Key] = Plain(attribute.Value);
                }
            }
            return row;
        }

        public static void WriteBack(Row row, Entity target, IReadOnlyDictionary<string, ColumnKind> kinds)
        {
            foreach (var pair in row.Values)
            {
                if (!kinds.TryGetValue(pair.Key, out var kind))
                {
                    continue;
                }
                target[pair.Key] = Dataverse(pair.Key, kind, pair.Value);
            }
        }

        public static object? Plain(object? value)
        {
            switch (value)
            {
                case OptionSetValue choice:
                    return choice.Value;
                case EntityReference reference:
                    return reference.Id;
                case Money money:
                    return money.Value;
                default:
                    return value;
            }
        }

        private static object? Dataverse(string column, ColumnKind kind, object? value)
        {
            if (value == null)
            {
                return null;
            }
            switch (kind)
            {
                case ColumnKind.Choice:
                    return new OptionSetValue((int)value);
                case ColumnKind.Lookup:
                    return new EntityReference(Schema.LookupTargets[column], (Guid)value);
                default:
                    return value;
            }
        }
    }

    /// <summary>The queries the guards need, answered from Dataverse.</summary>
    public sealed class DataverseLookups : IReviewLookups
    {
        private readonly IOrganizationService service;

        public DataverseLookups(IOrganizationService service)
        {
            this.service = service;
        }

        public int? RequirementReviewStatus(Guid requirementId)
        {
            var requirement = service.Retrieve(Schema.Requirement.Table, requirementId, new ColumnSet(Schema.Review.Status));
            return requirement.GetAttributeValue<OptionSetValue>(Schema.Review.Status)?.Value;
        }

        public SessionReview SummarizeSession(Guid sessionId)
        {
            var draft = Choices.ReviewStatus.Value(Choices.Draft);
            var approved = Choices.ReviewStatus.Value(Choices.Approved);

            var requirementQuery = new QueryExpression(Schema.Requirement.Table)
            {
                ColumnSet = new ColumnSet(Schema.Review.Status, Schema.Requirement.Fit, "modifiedon"),
            };
            requirementQuery.Criteria.AddCondition(Schema.Requirement.Session, ConditionOperator.Equal, sessionId);
            var requirements = service.RetrieveMultiple(requirementQuery).Entities;

            var lineQuery = new QueryExpression(Schema.EstimateLine.Table)
            {
                ColumnSet = new ColumnSet(Schema.Review.Status, Schema.EstimateLine.Requirement, Schema.EstimateLine.Hours, "modifiedon"),
            };
            var link = lineQuery.AddLink(Schema.Requirement.Table, Schema.EstimateLine.Requirement, Schema.Requirement.Table + "id");
            link.LinkCriteria.AddCondition(Schema.Requirement.Session, ConditionOperator.Equal, sessionId);
            var lines = service.RetrieveMultiple(lineQuery).Entities;

            var session = service.Retrieve(Schema.Session.Table, sessionId, new ColumnSet("modifiedon"));
            var changes = requirements.Concat(lines).Concat(new[] { session }).Select(row => row.GetAttributeValue<DateTime?>("modifiedon"));

            var outOfScope = Choices.Fit.Value(Choices.OutOfScope);
            var printed = new HashSet<Guid>(requirements
                .Where(row => row.GetAttributeValue<OptionSetValue>(Schema.Review.Status)?.Value == approved &&
                    row.GetAttributeValue<OptionSetValue>(Schema.Requirement.Fit)?.Value != outOfScope)
                .Select(row => row.Id));
            var approvedHours = lines
                .Where(row => row.GetAttributeValue<OptionSetValue>(Schema.Review.Status)?.Value == approved &&
                    row.GetAttributeValue<EntityReference>(Schema.EstimateLine.Requirement) is EntityReference parent && printed.Contains(parent.Id))
                .Sum(row => row.GetAttributeValue<decimal?>(Schema.EstimateLine.Hours) ?? 0m);

            return new SessionReview(
                requirements.Concat(lines).Count(row => row.GetAttributeValue<OptionSetValue>(Schema.Review.Status)?.Value == draft),
                requirements.Count(row => row.GetAttributeValue<OptionSetValue>(Schema.Review.Status)?.Value == approved),
                changes.Max(),
                approvedHours);
        }
    }
}
