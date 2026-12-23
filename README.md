![License: All rights reserved](https://img.shields.io/badge/license-all%20rights%20reserved-lightgrey.svg)

**How do we get from a good discovery conversation to a scope and estimate both sides trust? The same question, answered on Microsoft Power Platform.**

<!-- portfolio:glance -->
**At a glance**

**Try it live:** [Sample statement of work](https://andreakcook.github.io/discovery-to-scope-power-platform/docs/sample-sow.html)  
**Stack:** Power Platform · Dataverse · Power Automate · Azure · Entra ID · C# · Claude  
**Tests:** 113 passing  
**More solutions:** [andreakcook.github.io](https://andreakcook.github.io)
<!-- /portfolio:glance -->

## The problem

**What happens today.** A good discovery conversation often becomes a scope late at night in a document, and the client cannot see how each line traces back to what they said.

**The question to ask.** "Right now, when a discovery call ends, how does what the client said become the estimate they sign?"

**What this does about it.** A Dataverse app where Claude, reached through Microsoft Foundry, drafts requirements and estimate lines, and only what a person approves reaches the statement of work.

[Discovery to Scope](https://github.com/andreakcook/discovery-to-scope) answers this question on Salesforce. This repo is the same design rebuilt on Microsoft: Dataverse tables, a model-driven app, Power Automate cloud flows, Dataverse plug-ins and an Azure Function that calls Claude on Microsoft Foundry. It uses the same sample conversation with a multi-branch community nonprofit and the same stored Claude reply, so both versions arrive at the same 416 approved hours. Modeled on real finance and operations work. Sample data throughout, so client information stays private.

Building it twice shows how the platforms compare. The same five guardrails are enforced in code on both, and the notes say where each platform needed something different.

## How it works

1. **Capture, question first.** A discovery session opens with The Question: the leader's answer to "What's the decision standing between you and your next stage of growth?", then goals, how the work runs today, pains, systems in use, success measures and notes.
2. **Claude proposes.** From the session, the cloud flow **Propose Requirements (Claude assist)** calls an Azure Function. The Function reads the session as the person who clicked, asks Claude (or the stored fixture) for requirements with a fit call (Standard, Configure, Build or Out of Scope) and estimate lines (phase, role, size S, M or L), checks every value, and writes them all as **Draft** in one transaction. The run is logged in Assist Runs.
3. **A person approves.** In the model-driven app, a reviewer approves or rejects each line, by setting Review Status on the form (this step is a guarded form edit, not a flow), from **Requirements Waiting for Review** and **Estimate Lines Waiting for Review**. Approving stamps **Approved By** and **Approved On** with the signed-in user. Editing anything an approval covers sends the line back to Draft.
4. **Draft SOW.** The flow **Generate Draft SOW** builds the statement of work from approved items only: the client's question first, then scope, what is not in this scope, phases and hours, assumptions, and how the two teams work together. It is kept as a note on the scope document. The scope moves Draft, In Review, Approved, and cannot move forward while any proposal is still Draft.

Every save to these tables, from the app, the Function, an import or the Web API, goes through Dataverse plug-ins that run the guard rules inside the save. Details: [docs/architecture.md](docs/architecture.md). Trade-offs: [docs/decisions.md](docs/decisions.md).

## What you'll see

The fixture demo runs the whole loop with no Azure subscription, no Dataverse environment and no key. Claude assist proposes 15 requirements and 21 estimate lines; the reviewer approves 14 requirements, declines one (a member mobile app the leader named as next year), and approves a scope of 416 hours across four phases. Along the way the demo tries each thing the guards refuse and prints the refusal.

![The statement of work the demo renders: the client's question first, then scope](docs/images/01-sample-sow.png)

- [docs/sample-sow.html](docs/sample-sow.html): the statement of work the demo renders, with the approval stamp left off this sample

```bash
dotnet run --project demo/DiscoveryToScope.Demo
```

```text
2. Claude assist (Success, fixture mode): 15 requirements and 21 estimate lines proposed as Draft. Nothing is accepted until a person approves each one.
   A second run is refused while drafts wait: 36 Claude proposals from an earlier run are still waiting for review. Approve or reject them first.
3. A person reviews every proposal. The guards, shown by trying what they refuse:
   - Move the scope to In Review with drafts waiting: refused. "36 proposals are still in Draft on this discovery session. Approve or reject each one first."
   - Approve an estimate line before its requirement: refused. "Approve the requirement before approving its estimate."
   - Reject R14 with no reviewer note: refused. "Add a reviewer note before rejecting."
   - Type a name into Approved By: refused. "Approved By and Approved On are set by the system when a person approves."
   - Create a Claude proposal that is already Approved: refused. "Claude proposals start as Draft. A person approves each one."
   Editing approved R6 (Fit to Build) sent it back to Draft, Approved By cleared.
   - Delete the declined R14: refused. "Discovery to Scope keeps every session, proposal, scope and assist run on record. Reject a proposal instead of deleting it."
   - Move the stale scope to In Review: refused. "Requirements or estimates changed after this draft was generated. Generate the draft SOW again first."
4. Draft statement of work, version 1, saved with 416 approved hours. Moved to In Review, then Approved.
```

The demo runs on a local stand-in for Dataverse (`LocalScopeStore`) that calls the same guard code the plug-ins call, at the same point in a save. It is not Dataverse: no security roles, no auditing and no column limits.

## Guardrails, enforced in code

All five come from the Salesforce version, and each one runs in a Dataverse plug-in on every save.

| Guardrail | How | Where |
| --- | --- | --- |
| Claude can only create Drafts | Every Claude proposal is written with Source Claude assist and Review Status Draft. A Claude-sourced row that arrives Approved or Rejected is refused, and Source can never be changed afterward. | `ReviewGuard`, `DraftWriter` |
| Approval stamps the signed-in approver and the time | Moving to Approved sets Approved By to the plug-in context's user and Approved On to the server time. Typing either column is refused. Scope documents follow the same rule. | `ReviewGuard`, `ScopeDocumentGuard` |
| Editing an approved line sends it back to Draft | Changing any column the statement of work prints (title, description, type, priority, fit, rationale, key; phase, role, size, assumptions), or moving the row to another session or requirement, returns it to Draft and clears the stamp. Case-only edits count. | `ReviewGuard` |
| Scope cannot advance while any Draft remains | Moving a scope to In Review or Approved is refused while any requirement or estimate line on the session is Draft, when nothing is approved, when anything changed after the draft was generated, or when its Total Hours differ from the approved estimate lines. Approved comes only from In Review. | `ScopeDocumentGuard` |
| Nothing reviewed is ever deleted | Delete is refused on all five tables. A declined proposal stays Rejected with the reviewer's note. | `KeepOnRecordGuard` |

Two more rules carried over: an estimate line cannot be approved before its requirement, and hours always come from the effort size (8, 24 or 60 by default, set in the plug-in step's configuration), never typed. A second assist run is refused while the first run's drafts wait, and a reply that fails validation writes nothing.

## Evaluation and guardrails

- **Orchestration:** One call per run, no agent loop. A cloud flow calls the Azure Function `ProposeScope`, which runs `ScopeAssistService.ProposeAsync`: read the session, refuse if drafts wait, call one client, validate, write Drafts, log the run (`src/DiscoveryToScope.Assist/ScopeAssistService.cs`, `src/DiscoveryToScope.Functions/ScopeFunctions.cs`).
- **Tool integration:** Claude is not given tools. The only model call is one Messages API request to Claude on Microsoft Foundry through the official `Anthropic.Foundry` client, with a JSON schema output format and medium effort (`FoundryClaudeClient`, `AssistPrompt.ResponseSchema`).
- **State management:** State lives in Dataverse rows, not in a conversation. The session holds what was heard; each proposal is a Requirement or Estimate Line with Review Status and a link to its Assist Run; the scope document carries Draft, In Review and Approved.
- **Evaluation:** 100 C# tests. Guard tests cover every rule above; `PluginTests` compiles the real plug-in source and runs it against a fake Dataverse pipeline (Target, PreImage, user, organization service); `ScopeAssistServiceTests` assert that fixture mode writes 15 requirements and 21 estimate lines, all Draft with no approver, that a bad reply, a refusal or a network error writes nothing and logs Failed, and that one refused row mid-write keeps none; `FoundryClaudeClientTests` check the live request (model, schema, effort) and refusal and cut-off handling against a recorded HTTP exchange; `DataverseScopeStoreTests` check the Web API requests, including the changeset; `SolutionSourceTests` check the solution's choices, columns and relationship names against the code. 13 offline Python checks cover the solution spec, the fixture, the sample SOW and copy rules. No live call to Claude has been made and no quality scoring of Claude's proposals has been done yet.
- **Guardrails:** The reply is validated against the choices before any write, with all or nothing on failure, including unknown or missing fields (`ScopeProposal`); a refusal or cut-off reply fails the run (`FoundryClaudeClient`); Claude proposals cannot arrive Approved or be relabeled (`ReviewGuard`); every Dataverse call runs as the person who clicked (`DataverseHttp`, `CallerObjectId`).
- **Human-in-the-loop:** A person approves or rejects every line in the model-driven app, the approver stamp is set by the plug-in, editing approved content returns it to Draft, and the scope cannot move forward while any proposal is still Draft.

**What gets logged:** Each assist run that reaches the client writes an Assist Run row with mode, model, outcome (Success, Refused or Failed), a message and counts; Created By is the person who ran it, and each Draft links to its run. Auditing is turned on for all five tables in the solution. The prompt and Claude's raw reply are not stored.

## Fixture mode and live mode

Set by the Function app setting `SCOPE_ASSIST_MODE` (see `.env.example`):

- **Fixture (default).** Returns the stored reply embedded in the assist library, so the demo and the tests run with no Azure subscription and no key. It is the Salesforce fixture with Power Platform wording, written for the demo in the exact shape the live call returns; it was not captured from Claude. It goes through the same validation and the same Draft-only write path as a live reply, so every session gets the same 15 proposals in this mode.
- **Live.** One call to Claude (`claude-opus-5-5`) deployed in Microsoft Foundry, with structured outputs. Set `FOUNDRY_RESOURCE` to the Foundry resource name. The Function signs in with its managed identity, so no API key is configured anywhere. Live mode is tested against a recorded HTTP exchange only; it has not been run against Foundry.

## Salesforce vs Power Platform, for this solution

| Concept | Salesforce ([discovery-to-scope](https://github.com/andreakcook/discovery-to-scope)) | Power Platform (this repo) |
| --- | --- | --- |
| Data model | Custom objects beside Opportunity | Dataverse tables `rvb_discoverysession`, `rvb_requirement`, `rvb_estimateline`, `rvb_scopedocument`, `rvb_assistrun`; the session links to Account |
| Guard rules | Apex before-save triggers and `ReviewGuard` | Synchronous PreOperation plug-ins over a shared rules library (`DiscoveryToScope.Core`) |
| Old values on update | `Trigger.oldMap`, always there | A PreImage registered on each Update step |
| Claude call | Apex callout from the flow's transaction | Azure Function called by a cloud flow |
| Model endpoint | Claude Messages API | Claude on Microsoft Foundry, official `Anthropic.Foundry` client |
| Key handling | Named Credential with an External Credential header | Managed identity (Microsoft Entra ID); no key exists |
| Reading as the user | `WITH USER_MODE`, `insert as user` | `CallerObjectId` header, so Dataverse applies the person's security roles |
| All or nothing | Savepoint and rollback | One Web API changeset; the plug-ins run inside it |
| Effort sizes | Custom metadata `Effort_Size__mdt` | Plug-in step configuration string `S=8;M=24;L=60` |
| No deletes | Permission set grants no delete | Delete step on all five tables |
| History | Field history tracking | Dataverse auditing on every table |
| Guided discovery | Screen flow on the Opportunity | Session main form, The Question first. A guided screen is not built yet |
| The SOW | Visualforce PDF and an approved snapshot file | HTML kept as a note on the scope document. PDF and approved snapshot are not built yet |
| Source control | SFDX source, `sf project deploy` | Unpacked solution generated from one spec, `pac solution pack`, plus .NET projects |

### Where the platforms differed

- **Where the rules can live.** On Salesforce the guard rules sit in before-save triggers with the old and new values handed to them. Dataverse business rules cannot compare old and new values or stamp the current user, and cloud flows run after the save. So every guardrail here lives in a C# plug-in, and the Update steps need a PreImage registered by hand.
- **Where Claude is called.** Apex can call the API inside the flow's transaction. A Dataverse plug-in has a two-minute limit and a .NET Framework sandbox, so the call moved to an Azure Function, with a cloud flow between the click and the drafts. The drafts still land in one transaction, through a Web API changeset.
- **Credentials.** Salesforce holds the key in a Named Credential. On Microsoft, the Function's managed identity signs in to both Foundry and Dataverse, so there is no key to hold.
- **Running as the user.** Salesforce has user mode on queries and DML. Here the Function sends the person's Microsoft Entra object id on every request, so the plug-ins and the security roles see that person, and Created By on each assist run names them.
- **What is not on plain Dataverse.** Salesforce hangs the session on an Opportunity. Plain Dataverse has no Opportunity table without Dynamics 365 Sales, so the session links to the Account and carries an Engagement name.

## Try it in an environment (not yet run)

Nothing here has been imported into a Power Platform environment or deployed to Azure yet. The steps a first deployment would follow, in order:

```bash
dotnet build DiscoveryToScope.sln
```

```bash
pac solution pack --zipfile DiscoveryToScope.zip --folder solution/DiscoveryToScope --packagetype Unmanaged
```

```bash
pac solution import --path DiscoveryToScope.zip --publish-changes
```

Then: upload `src/DiscoveryToScope.Plugins/bin/Debug/DiscoveryToScope.Plugins.1.0.0.nupkg` as a plug-in package and register the steps in `deploy/plugin-steps.json` with the Plug-in Registration Tool; deploy `src/DiscoveryToScope.Functions` to an Azure Function app with a managed identity, add that identity as an application user in Dataverse and grant it access to the Foundry resource; set the two environment variables and bind the two connection references in the solution.

## Status

| Piece | Status |
| --- | --- |
| Guard rules (`DiscoveryToScope.Core`) | Built and tested |
| Plug-in package | Builds as a `.nupkg` for .NET Framework 4.6.2; the adapter is tested against a fake pipeline; not registered in an environment |
| Solution source (tables, app, views, forms, flows, environment variables) | Generated from one spec; packs with `pac solution pack` (one warning about the environment variable root components); not imported |
| Cloud flows | Definitions written; never run |
| Azure Function | Builds; not deployed, never run |
| Live mode (Claude on Microsoft Foundry) | Built on the official client; tested against a recorded HTTP exchange only, never called |
| Dataverse Web API store | Tested against recorded request shapes; never run against an environment |
| Fixture demo and sample SOW | Runs end to end on the local store; `docs/sample-sow.html` is its output |
| Tests | 100 C# tests and 13 offline Python checks passing |

## Taking it to production

Simplified for this sample:

- Fixture mode returns the same stored reply for every session.
- The demo plays the reviewer, so one user approves everything. There is no separation yet between who runs the assist and who approves.
- No security role, and no column security on Approved By, Approved On, Hours or the assist run log. The plug-ins guard those columns, but people can still see edit controls the save will refuse.
- Hours are planning estimates by role; rates belong in the commercial proposal and are not modeled.
- Generated On on a scope document can be typed while the scope is Draft or In Review, which would let a person skip the "changed after it was generated" check. In Salesforce, field-level security keeps people out of that field; here the matching column security profile is not built yet. Total Hours cannot be typed past review: a scope whose hours differ from the approved lines cannot advance.
- Two assist runs started at the same moment could both pass the "drafts still waiting" check; the check is a read, not a lock.
- Rejecting a requirement leaves its estimate lines as they were. They never print, because the statement of work only reads lines under approved requirements.
- The flows show their result in the flow run history and in the session's Assist Runs list, not in a message on screen.
- For the `CallerObjectId` header to work, the Function's application user needs the privilege to act on behalf of another user.

A rollout would add:

- The first import and deployment, with the plug-in steps and the solution checked in an environment
- Security roles for reviewers and approvers, and column security on the system-set columns
- Microsoft Entra authentication on the Function, so it does not rely on the function key alone
- An approved snapshot and a PDF of the statement of work, merged into the team's own proposal template
- Monitoring of assist runs and the Function, a usage budget for Foundry, and a privacy review of what discovery notes are sent to Claude

## What's in this repo

| Path | What it holds |
| --- | --- |
| `solution/DiscoveryToScope` | The unpacked solution: five tables with choices, keys and auditing, relationships, main forms, views, the model-driven app and site map, two cloud flows, two environment variables, two connection references |
| `tools/generate_solution.py` | Writes the solution source from one spec; `--check` fails if the files differ |
| `src/DiscoveryToScope.Core` | The guard rules and the SOW renderer |
| `src/DiscoveryToScope.Plugins` | The Dataverse plug-ins, built as a plug-in package |
| `src/DiscoveryToScope.Assist` | Claude assist, the fixture, the Foundry client, the Dataverse Web API store and the local store |
| `src/DiscoveryToScope.Functions` | The Azure Function the flows call |
| `deploy/plugin-steps.json` | The plug-in step registrations |
| `demo/DiscoveryToScope.Demo` | The fixture demo that writes `docs/sample-sow.html` |
| `seed/sample-session.json` | The sample discovery session, the same conversation the Salesforce version seeds |
| `tests` | C# tests (`dotnet test tests/DiscoveryToScope.Tests`) and offline checks (`python3 -m unittest discover -s tests`) |
| `docs` | Architecture, decisions, the sample statement of work and its screenshot |

The publisher is Discovery to Scope Demo, prefix `rvb`. Choice values start at 729100000.

---

Built by Andrea K. Cook.
