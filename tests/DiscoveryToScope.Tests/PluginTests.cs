using DiscoveryToScope.Core;
using DiscoveryToScope.Plugins;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace DiscoveryToScope.Tests;

/// <summary>
/// Runs the real plug-in classes (src/DiscoveryToScope.Plugins/GuardPlugins.cs, compiled into this test
/// project) against a fake Dataverse pipeline: Target, PreImage, UserId and a fake organization service.
/// This checks the adapter: Dataverse types in, the guard, Dataverse types back on Target, and a refusal
/// surfacing as InvalidPluginExecutionException. It is not a run inside Dataverse.
/// </summary>
public class PluginTests
{
    private static readonly Guid Approver = Guid.NewGuid();

    private sealed class FakeContext : IPluginExecutionContext
    {
        public int Stage { get; set; } = 20;
        public IPluginExecutionContext? ParentContext => null;
        public int Mode => 0;
        public int IsolationMode => 2;
        public int Depth => 1;
        public string MessageName { get; set; } = "Update";
        public string PrimaryEntityName { get; set; } = "";
        public Guid? RequestId => Guid.NewGuid();
        public string SecondaryEntityName => "none";
        public ParameterCollection InputParameters { get; } = [];
        public ParameterCollection OutputParameters { get; } = [];
        public ParameterCollection SharedVariables { get; } = [];
        public Guid UserId { get; set; } = Approver;
        public Guid InitiatingUserId => UserId;
        public Guid BusinessUnitId => Guid.Empty;
        public Guid OrganizationId => Guid.Empty;
        public string OrganizationName => "test";
        public Guid PrimaryEntityId => Guid.Empty;
        public EntityImageCollection PreEntityImages { get; } = [];
        public EntityImageCollection PostEntityImages { get; } = [];
        public EntityReference? OwningExtension => null;
        public Guid CorrelationId => Guid.NewGuid();
        public bool IsExecutingOffline => false;
        public bool IsOfflinePlayback => false;
        public bool IsInTransaction => true;
        public Guid OperationId => Guid.NewGuid();
        public DateTime OperationCreatedOn => DateTime.UtcNow;
    }

    /// <summary>Answers the two queries the guards make: a requirement's status, and a session summary.</summary>
    private sealed class FakeService(int requirementStatus, List<Entity> requirements, List<Entity> lines) : IOrganizationService
    {
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => entityName == Schema.Requirement.Table
            ? new Entity(entityName, id) { [Schema.Review.Status] = new OptionSetValue(requirementStatus) }
            : new Entity(entityName, id) { ["modifiedon"] = new DateTime(2026, 11, 12, 14, 0, 0, DateTimeKind.Utc) };

        public EntityCollection RetrieveMultiple(QueryBase query) =>
            new(((QueryExpression)query).EntityName == Schema.Requirement.Table ? requirements : lines);

        public Guid Create(Entity entity) => throw new NotSupportedException();
        public void Update(Entity entity) => throw new NotSupportedException();
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public OrganizationResponse Execute(OrganizationRequest request) => throw new NotSupportedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }

    private sealed class FakeFactory(IOrganizationService service) : IOrganizationServiceFactory
    {
        public IOrganizationService CreateOrganizationService(Guid? userId) => service;
    }

    private sealed class Services(IPluginExecutionContext context, IOrganizationService service) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IPluginExecutionContext) ? context :
            serviceType == typeof(IOrganizationServiceFactory) ? new FakeFactory(service) : null;
    }

    private static void Run(IPlugin plugin, FakeContext context, FakeService? service = null) =>
        plugin.Execute(new Services(context, service ?? new FakeService(Values.Review(Choices.Approved), [], [])));

    private static Entity Requirement(int status, Guid? id = null) => new(Schema.Requirement.Table, id ?? Guid.NewGuid())
    {
        [Schema.Requirement.Title] = "Visit drift alert for branch directors",
        [Schema.Requirement.Fit] = new OptionSetValue(Choices.Fit.Value("Configure")),
        [Schema.Review.Source] = new OptionSetValue(Values.Claude),
        [Schema.Review.Status] = new OptionSetValue(status),
        ["modifiedon"] = new DateTime(2026, 11, 12, 13, 0, 0, DateTimeKind.Utc),
    };

    [Fact]
    public void ApprovingWritesTheStampOntoTargetAsDataverseTypes()
    {
        var before = Requirement(Values.Review(Choices.Draft));
        var context = new FakeContext { PrimaryEntityName = Schema.Requirement.Table };
        var target = new Entity(Schema.Requirement.Table, before.Id) { [Schema.Review.Status] = new OptionSetValue(Values.Review(Choices.Approved)) };
        context.InputParameters["Target"] = target;
        context.PreEntityImages[GuardPlugin.PreImage] = before;

        Run(new RequirementGuardPlugin(), context);

        var approvedBy = Assert.IsType<EntityReference>(target[Schema.Review.ApprovedBy]);
        Assert.Equal(("systemuser", Approver), (approvedBy.LogicalName, approvedBy.Id));
        Assert.IsType<DateTime>(target[Schema.Review.ApprovedOn]);
    }

    [Fact]
    public void EditingAnApprovedRequirementReturnsTargetToDraft()
    {
        var before = Requirement(Values.Review(Choices.Approved));
        before[Schema.Review.ApprovedBy] = new EntityReference("systemuser", Guid.NewGuid());
        var context = new FakeContext { PrimaryEntityName = Schema.Requirement.Table };
        var target = new Entity(Schema.Requirement.Table, before.Id) { [Schema.Requirement.Fit] = new OptionSetValue(Choices.Fit.Value("Build")) };
        context.InputParameters["Target"] = target;
        context.PreEntityImages[GuardPlugin.PreImage] = before;

        Run(new RequirementGuardPlugin(), context);

        Assert.Equal(Values.Review(Choices.Draft), target.GetAttributeValue<OptionSetValue>(Schema.Review.Status).Value);
        Assert.Null(target[Schema.Review.ApprovedBy]);
    }

    [Fact]
    public void ARefusalBecomesAnInvalidPluginExecutionException()
    {
        var context = new FakeContext { PrimaryEntityName = Schema.Requirement.Table, MessageName = "Create" };
        context.InputParameters["Target"] = new Entity(Schema.Requirement.Table, Guid.NewGuid())
        {
            [Schema.Review.Source] = new OptionSetValue(Values.Claude),
            [Schema.Review.Status] = new OptionSetValue(Values.Review(Choices.Approved)),
        };
        var error = Assert.Throws<InvalidPluginExecutionException>(() => Run(new RequirementGuardPlugin(), context));
        Assert.Equal(ReviewGuard.ClaudeStartsDraft, error.Message);
    }

    [Fact]
    public void AnUpdateStepWithoutAPreImageFailsLoudly()
    {
        var context = new FakeContext { PrimaryEntityName = Schema.Requirement.Table };
        context.InputParameters["Target"] = new Entity(Schema.Requirement.Table, Guid.NewGuid());
        Assert.Contains("PreImage", Assert.Throws<InvalidPluginExecutionException>(() => Run(new RequirementGuardPlugin(), context)).Message);
    }

    [Fact]
    public void TheEstimateStepReadsEffortHoursFromItsConfiguration()
    {
        var context = new FakeContext { PrimaryEntityName = Schema.EstimateLine.Table, MessageName = "Create" };
        var target = new Entity(Schema.EstimateLine.Table, Guid.NewGuid())
        {
            [Schema.EstimateLine.Requirement] = new EntityReference(Schema.Requirement.Table, Guid.NewGuid()),
            [Schema.EstimateLine.EffortSize] = new OptionSetValue(Choices.EffortSize.Value("L")),
        };
        context.InputParameters["Target"] = target;
        Run(new EstimateLineGuardPlugin("S=6;M=20;L=50", ""), context);
        Assert.Equal(50m, target[Schema.EstimateLine.Hours]);
    }

    [Fact]
    public void TheScopeStepCountsDraftsWithTheOrganizationService()
    {
        var session = Guid.NewGuid();
        var requirements = new List<Entity> { Requirement(Values.Review(Choices.Approved)), Requirement(Values.Review(Choices.Draft)) };
        var service = new FakeService(Values.Review(Choices.Approved), requirements, []);
        var before = new Entity(Schema.ScopeDocument.Table, Guid.NewGuid())
        {
            [Schema.ScopeDocument.Session] = new EntityReference(Schema.Session.Table, session),
            [Schema.ScopeDocument.Status] = new OptionSetValue(Values.Scope(Choices.Draft)),
            [Schema.ScopeDocument.GeneratedOn] = new DateTime(2026, 11, 12, 16, 0, 0, DateTimeKind.Utc),
        };
        var context = new FakeContext { PrimaryEntityName = Schema.ScopeDocument.Table };
        context.InputParameters["Target"] = new Entity(Schema.ScopeDocument.Table, before.Id) { [Schema.ScopeDocument.Status] = new OptionSetValue(Values.Scope(Choices.InReview)) };
        context.PreEntityImages[GuardPlugin.PreImage] = before;

        var error = Assert.Throws<InvalidPluginExecutionException>(() => Run(new ScopeDocumentGuardPlugin(), context, service));
        Assert.Equal(ScopeDocumentGuard.DraftsRemain(1), error.Message);
    }

    [Fact]
    public void TheScopeStepSumsOnlyApprovedInScopeHours()
    {
        var inScope = Requirement(Values.Review(Choices.Approved));
        var outOfScope = Requirement(Values.Review(Choices.Approved));
        outOfScope[Schema.Requirement.Fit] = new OptionSetValue(Choices.Fit.Value(Choices.OutOfScope));
        var rejected = Requirement(Values.Review(Choices.Rejected));
        Entity Line(Entity parent, int status, decimal hours) => new(Schema.EstimateLine.Table, Guid.NewGuid())
        {
            [Schema.EstimateLine.Requirement] = new EntityReference(Schema.Requirement.Table, parent.Id),
            [Schema.EstimateLine.Hours] = hours,
            [Schema.Review.Status] = new OptionSetValue(status),
            ["modifiedon"] = new DateTime(2026, 11, 12, 13, 0, 0, DateTimeKind.Utc),
        };
        var approved = Values.Review(Choices.Approved);
        var service = new FakeService(approved, [inScope, outOfScope, rejected],
            [Line(inScope, approved, 24m), Line(inScope, approved, 8m), Line(outOfScope, approved, 60m), Line(rejected, approved, 60m)]);

        Assert.Equal(32m, new DataverseLookups(service).SummarizeSession(Guid.NewGuid()).ApprovedHours);
    }

    [Fact]
    public void DeletesAreRefused()
    {
        var context = new FakeContext { PrimaryEntityName = Schema.EstimateLine.Table, MessageName = "Delete", Stage = 10 };
        context.InputParameters["Target"] = new EntityReference(Schema.EstimateLine.Table, Guid.NewGuid());
        Assert.Equal(KeepOnRecordGuard.KeptOnRecord, Assert.Throws<InvalidPluginExecutionException>(() => Run(new KeepOnRecordPlugin(), context)).Message);
    }
}
