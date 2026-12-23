# Architecture

How a discovery conversation becomes a draft statement of work on Microsoft Power Platform. Every name below is a real table, flow, class or project in this repo.

```mermaid
flowchart TB
    subgraph Capture["Step 1: Capture"]
        APP["Discovery to Scope app<br/>forms, views, site map"]
        DS[("rvb_discoverysession<br/>The Question first")]
    end

    subgraph Propose["Step 2: Claude proposes"]
        F1["Cloud flow: Propose Requirements (Claude assist)<br/>run on a selected session"]
        FN["Azure Function ProposeScope<br/>ScopeAssistService"]
        MODE{"SCOPE_ASSIST_MODE"}
        FIXTURE["FixtureAssistClient<br/>stored reply, no network"]
        FDY["FoundryClaudeClient<br/>Anthropic.Foundry, Entra token"]
        API(["Claude on Microsoft Foundry<br/>structured outputs"])
        SP["ScopeProposal<br/>parse and validate, all or nothing"]
        RUN[("rvb_assistrun<br/>audit log")]
        BATCH["DataverseScopeStore<br/>one $batch changeset, deep insert<br/>CallerObjectId = person who clicked"]
    end

    subgraph Guard["Guards on every save"]
        PLG["Dataverse plug-ins (PreOperation, synchronous)<br/>RequirementGuardPlugin, EstimateLineGuardPlugin,<br/>ScopeDocumentGuardPlugin, KeepOnRecordPlugin"]
        CORE["DiscoveryToScope.Core<br/>ReviewGuard, EstimateLineGuard,<br/>ScopeDocumentGuard, KeepOnRecordGuard"]
    end

    subgraph Review["Step 3: A person approves"]
        DRAFT[("rvb_requirement and rvb_estimateline<br/>Review Status Draft, Source Claude assist")]
        STAMP["Reviewer approves or rejects in the app<br/>Approved By and Approved On stamped"]
    end

    subgraph Scope["Step 4: Draft SOW"]
        F2["Cloud flow: Generate Draft SOW"]
        FN2["Azure Function GenerateSow<br/>ScopeDocumentService + SowRenderer"]
        DOC[("rvb_scopedocument<br/>Draft, In Review, Approved")]
        NOTE["Note with the SOW HTML<br/>on the scope document"]
    end

    APP --> DS
    DS -->|Flow menu| F1
    F1 -->|function key from a Key Vault secret| FN
    FN --> MODE
    MODE -->|Fixture, default| FIXTURE
    MODE -->|Live| FDY --> API
    FIXTURE --> SP
    API --> SP
    FN -->|logs Success, Refused, Failed| RUN
    SP -->|valid| BATCH --> DRAFT
    DRAFT --> STAMP
    STAMP -->|edit approved content: back to Draft| DRAFT
    DS -->|Flow menu| F2 --> FN2 --> DOC --> NOTE
    DRAFT -. create, update .-> PLG
    DOC -. create, update .-> PLG
    RUN -. delete .-> PLG
    PLG --> CORE
```

The plug-ins sit under every write: the drafts the Function writes, a reviewer's edits in a form, an import, a flow or a direct Web API call. That is why the guard rules live there and not in the flows.

## Components

| Component | Where | What it does |
| --- | --- | --- |
| Tables | `solution/DiscoveryToScope/Entities` | Discovery Session, Requirement, Estimate Line, Scope Document, Assist Run. Choice values start at 729100000 (publisher Discovery to Scope Demo, prefix `rvb`). Auditing is on for every table. |
| Model-driven app | `solution/DiscoveryToScope/AppModules`, `AppModuleSiteMaps`, each table's `FormXml` and `SavedQueries` | **Discovery to Scope** app. Site map in review order: 1. Discover, 2. Review, 3. Scope, Audit. Views **Requirements Waiting for Review** and **Estimate Lines Waiting for Review** list every Draft. The session form shows its requirements, scope documents and assist runs. |
| Cloud flows | `solution/DiscoveryToScope/Workflows` | **Propose Requirements (Claude assist)** and **Generate Draft SOW**. Both run from the Flow menu on a selected session, read the person's Microsoft Entra object id, and call the Function. |
| Environment variables | `solution/DiscoveryToScope/environmentvariabledefinitions` | The Function URL, and the function key as a Secret backed by Azure Key Vault. |
| Solution spec | `tools/generate_solution.py` | Writes all of the solution source above from one spec, so the tables, choices, forms, views and flows cannot drift apart. |
| Guard rules | `src/DiscoveryToScope.Core` | `ReviewGuard`, `EstimateLineGuard`, `ScopeDocumentGuard`, `KeepOnRecordGuard`, `EffortHours`, `SowRenderer`. No runtime dependencies; built for .NET Framework 4.6.2 (the plug-in) and .NET Standard 2.0 (the Function). |
| Plug-ins | `src/DiscoveryToScope.Plugins` | Four plug-in classes that map Dataverse types to the guard rules and back. Built as a plug-in package (`.nupkg`). Step registrations are in `deploy/plugin-steps.json`. |
| Claude assist | `src/DiscoveryToScope.Assist` | `ScopeAssistService` (refuse while drafts wait, call the client, validate, write, log), `AssistPrompt` (prompt and schema), `ScopeProposal` (validation), `FixtureAssistClient`, `FoundryClaudeClient`, `ScopeDocumentService`. |
| Dataverse access | `src/DiscoveryToScope.Assist/Dataverse` | `DataverseScopeStore` over the Web API v9.2: reads, the drafts `$batch`, the run log, the scope document and its note. `DataverseHttp` adds the Entra token and the `CallerObjectId` header. |
| Local store | `src/DiscoveryToScope.Assist/Local/LocalScopeStore.cs` | In-memory stand-in for Dataverse that runs the same guards at the same point in a save. Used by the demo and the tests. |
| Azure Function | `src/DiscoveryToScope.Functions` | Isolated worker, two HTTP endpoints: `propose-scope` and `generate-sow`. Function-key authorization. |
| Demo | `demo/DiscoveryToScope.Demo` | The sample loop end to end in fixture mode; writes `docs/sample-sow.html`. |

## Where each guardrail is enforced

| Guardrail | Code | Runs on | Tests |
| --- | --- | --- | --- |
| Claude can only create Drafts | `ReviewGuard` (create), `DraftWriter` | Requirement and Estimate Line, Create | `ClaudeProposalsCannotArriveApproved`, `ClaudeProposalsCannotArriveRejected`, `ClaudeProposalsLandAsDraftsWithNoApprover`, `DraftsGoInOneChangesetWithEstimateLinesNested`, `ARefusalBecomesAnInvalidPluginExecutionException` |
| Approval stamps the signed-in approver and the time | `ReviewGuard`, `ScopeDocumentGuard`; the plug-in passes `context.UserId` | Requirement, Estimate Line, Scope Document, Update | `ApprovingStampsTheSignedInUserAndTheTime`, `TheStampCannotBeTyped`, `TypingAnApproverWhileApprovingIsRefused`, `ApprovingWritesTheStampOntoTargetAsDataverseTypes`, `ApprovingStampsTheApprover` |
| Editing an approved line sends it back to Draft | `ReviewGuard` content columns, including the parent lookup; `EstimateLineGuard` hours | Requirement and Estimate Line, Update | `EditingApprovedTextSendsItBackToDraft`, `EditingApprovedFitSendsItBackToDraft`, `MovingAnApprovedRequirementToAnotherSessionSendsItBackToDraft`, `MovingAnApprovedLineUnderAnotherRequirementSendsItBackToDraft`, `ResizingAnApprovedLineSendsItBackToDraftWithNewHours`, `EditingAnApprovedRequirementReturnsTargetToDraft` |
| Scope cannot advance while any Draft remains | `ScopeDocumentGuard` with `IReviewLookups` (drafts, approvals, last change, approved hours) | Scope Document, Update | `ScopeCannotAdvanceWhileAnyDraftRemains`, `ScopeCannotAdvanceWithTypedTotalHours`, `TheScopeStepCountsDraftsWithTheOrganizationService`, `TheScopeStepSumsOnlyApprovedInScopeHours` |
| Nothing reviewed is ever deleted | `KeepOnRecordGuard`; parent relationships set to Restrict | All five tables, Delete | `NothingIsEverDeleted`, `DeletesAreRefused` |
