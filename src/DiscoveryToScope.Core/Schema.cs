using System.Collections.Generic;

namespace DiscoveryToScope.Core
{
    /// <summary>How a column's value is held, so the plug-in can map Dataverse types to plain values and back.</summary>
    public enum ColumnKind
    {
        Text,
        Choice,
        Lookup,
        DateTime,
        Decimal,
        WholeNumber,
    }

    /// <summary>Logical names of the five tables and their columns (publisher prefix rvb).</summary>
    public static class Schema
    {
        public static class Session
        {
            public const string Table = "rvb_discoverysession";
            public const string Name = "rvb_name";
            public const string Account = "rvb_account";
            public const string Engagement = "rvb_engagement";
            public const string LeaderQuestion = "rvb_leaderquestion";
            public const string Goals = "rvb_goals";
            public const string CurrentState = "rvb_currentstate";
            public const string Pains = "rvb_pains";
            public const string SystemsInUse = "rvb_systemsinuse";
            public const string SuccessMeasures = "rvb_successmeasures";
            public const string Notes = "rvb_notes";
        }

        public static class Requirement
        {
            public const string Table = "rvb_requirement";
            public const string Title = "rvb_name";
            public const string Session = "rvb_discoverysession";
            public const string Description = "rvb_description";
            public const string Type = "rvb_type";
            public const string Priority = "rvb_priority";
            public const string Fit = "rvb_fit";
            public const string Rationale = "rvb_rationale";
            public const string ProposalKey = "rvb_proposalkey";
        }

        public static class EstimateLine
        {
            public const string Table = "rvb_estimateline";
            public const string Requirement = "rvb_requirement";
            public const string Phase = "rvb_phase";
            public const string Role = "rvb_role";
            public const string EffortSize = "rvb_effortsize";
            public const string Hours = "rvb_hours";
            public const string Assumptions = "rvb_assumptions";
        }

        /// <summary>Columns Requirement and Estimate Line share: who proposed it, and its review.</summary>
        public static class Review
        {
            public const string Source = "rvb_source";
            public const string Status = "rvb_reviewstatus";
            public const string Note = "rvb_reviewernote";
            public const string ApprovedBy = "rvb_approvedby";
            public const string ApprovedOn = "rvb_approvedon";
            public const string AssistRun = "rvb_assistrun";
        }

        public static class ScopeDocument
        {
            public const string Table = "rvb_scopedocument";
            public const string Name = "rvb_name";
            public const string Session = "rvb_discoverysession";
            public const string Status = "rvb_status";
            public const string Version = "rvb_version";
            public const string ClientQuestion = "rvb_clientquestion";
            public const string GeneratedOn = "rvb_generatedon";
            public const string TotalHours = "rvb_totalhours";
            public const string ApprovedBy = "rvb_approvedby";
            public const string ApprovedOn = "rvb_approvedon";
        }

        public static class AssistRun
        {
            public const string Table = "rvb_assistrun";
            public const string Session = "rvb_discoverysession";
            public const string Mode = "rvb_mode";
            public const string Model = "rvb_model";
            public const string Outcome = "rvb_outcome";
            public const string Message = "rvb_message";
            public const string RequirementsProposed = "rvb_requirementsproposed";
            public const string EstimateLinesProposed = "rvb_estimatelinesproposed";

            /// <summary>Who ran it is the row's Created By: the Function writes as the signed-in user (CallerObjectId).</summary>
            public const string RunBy = "createdby";
        }

        /// <summary>Column kinds for every column the guards read or write, by table.</summary>
        public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, ColumnKind>> Kinds =
            new Dictionary<string, IReadOnlyDictionary<string, ColumnKind>>
            {
                [Requirement.Table] = new Dictionary<string, ColumnKind>
                {
                    [Requirement.Title] = ColumnKind.Text,
                    [Requirement.Session] = ColumnKind.Lookup,
                    [Requirement.Description] = ColumnKind.Text,
                    [Requirement.Type] = ColumnKind.Choice,
                    [Requirement.Priority] = ColumnKind.Choice,
                    [Requirement.Fit] = ColumnKind.Choice,
                    [Requirement.Rationale] = ColumnKind.Text,
                    [Requirement.ProposalKey] = ColumnKind.Text,
                    [Review.Source] = ColumnKind.Choice,
                    [Review.Status] = ColumnKind.Choice,
                    [Review.Note] = ColumnKind.Text,
                    [Review.ApprovedBy] = ColumnKind.Lookup,
                    [Review.ApprovedOn] = ColumnKind.DateTime,
                    [Review.AssistRun] = ColumnKind.Lookup,
                },
                [EstimateLine.Table] = new Dictionary<string, ColumnKind>
                {
                    [EstimateLine.Requirement] = ColumnKind.Lookup,
                    [EstimateLine.Phase] = ColumnKind.Choice,
                    [EstimateLine.Role] = ColumnKind.Choice,
                    [EstimateLine.EffortSize] = ColumnKind.Choice,
                    [EstimateLine.Hours] = ColumnKind.Decimal,
                    [EstimateLine.Assumptions] = ColumnKind.Text,
                    [Review.Source] = ColumnKind.Choice,
                    [Review.Status] = ColumnKind.Choice,
                    [Review.Note] = ColumnKind.Text,
                    [Review.ApprovedBy] = ColumnKind.Lookup,
                    [Review.ApprovedOn] = ColumnKind.DateTime,
                    [Review.AssistRun] = ColumnKind.Lookup,
                },
                [ScopeDocument.Table] = new Dictionary<string, ColumnKind>
                {
                    [ScopeDocument.Name] = ColumnKind.Text,
                    [ScopeDocument.Session] = ColumnKind.Lookup,
                    [ScopeDocument.Status] = ColumnKind.Choice,
                    [ScopeDocument.Version] = ColumnKind.WholeNumber,
                    [ScopeDocument.ClientQuestion] = ColumnKind.Text,
                    [ScopeDocument.GeneratedOn] = ColumnKind.DateTime,
                    [ScopeDocument.TotalHours] = ColumnKind.Decimal,
                    [ScopeDocument.ApprovedBy] = ColumnKind.Lookup,
                    [ScopeDocument.ApprovedOn] = ColumnKind.DateTime,
                },
            };

        /// <summary>The table a lookup column points at, so the plug-in can write an EntityReference back.</summary>
        public static readonly IReadOnlyDictionary<string, string> LookupTargets = new Dictionary<string, string>
        {
            [Requirement.Session] = Session.Table,
            [EstimateLine.Requirement] = Requirement.Table,
            [Review.ApprovedBy] = "systemuser",
            [Review.AssistRun] = AssistRun.Table,
        };
    }
}
