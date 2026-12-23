# Decisions

The choices that shape this solution, and what each one costs. The code that carries each decision is named in backticks.

## 1. Guard rules in synchronous plug-ins, not business rules or flows

Chose Dataverse plug-ins registered PreOperation and synchronous (`RequirementGuardPlugin`, `EstimateLineGuardPlugin`, `ScopeDocumentGuardPlugin`, `KeepOnRecordPlugin`) over business rules and Power Automate, because the guardrails need things only a plug-in has: the row as it was before the save (to see that approved content changed), the user who is saving (to stamp the approver), a query across the session (to count Drafts), and the power to refuse the save inside its transaction. A business rule cannot compare old and new values or set the current user, and a cloud flow runs after the save is already committed. Cost we accepted: C# code and a plug-in registration step that a maker cannot do in the designer, a PreImage that must be registered on every Update step (`GuardPlugin` refuses to run without one), and the .NET Framework 4.6.2 target Dataverse requires.

## 2. One rules library for the plug-in, the Function and the demo

Chose a dependency-free `DiscoveryToScope.Core`, built for .NET Framework 4.6.2 and .NET Standard 2.0, over writing the rules once in the plug-in and again for testing, because the plug-in, the Azure Function and the local demo store must refuse exactly the same saves. The plug-in classes only map `Entity` values to plain values and back (`EntityMapper`). Cost we accepted: Core cannot use packages or newer runtime features, and the guards work on a plain `Row` type rather than Dataverse types, so the mapping layer is code a reader has to trust. `PluginTests` compiles the real plug-in source against the .NET build of the Dataverse SDK to cover that layer.

## 3. Claude through Microsoft Foundry, signed in with Microsoft Entra ID

Chose the official `Anthropic.Foundry` client with `AnthropicFoundryIdentityTokenCredentials` and `DefaultAzureCredential` (`FoundryClaudeClient.ForResource`) over an API key stored in an environment variable or Key Vault, because a managed identity leaves no key to store, rotate or leak, the same goal the Salesforce version meets with a Named Credential. Cost we accepted: the Function's identity must be granted access on the Foundry resource before live mode works, and this repo has never called Foundry: live mode is tested only against a recorded HTTP exchange (`FoundryClaudeClientTests`), which does not exercise the Entra sign-in.

## 4. Claude runs in an Azure Function, not inside the plug-in

Chose an Azure Function called by a cloud flow (`ScopeFunctions.ProposeScope`) over calling Claude from a plug-in, because a plug-in has a two-minute limit and a .NET Framework sandbox, while the Anthropic SDK targets modern .NET and a scoping reply can take longer than a plug-in may run. Cost we accepted: one more Azure resource to deploy and monitor, a function key held as a Key Vault secret in a Dataverse environment variable, and a step between the click and the drafts that the Salesforce version does in one Apex transaction.

## 5. The Function writes as the person who clicked

Chose the `CallerObjectId` header on every Web API request (`DataverseHttp.Create`) over writing as the Function's application user, because Dataverse then reads the session with that person's security roles, the plug-ins see that person as the user saving, and every row's Created By names them. That is how the assist run log records who ran it, with no extra column. Cost we accepted: the Function trusts the flow to send the right object id, which the flow reads from Office 365 Users; the function key is what keeps other callers out. Entra authentication on the Function itself would close that gap and is not built yet.

## 6. Drafts in one changeset, with estimate lines nested

Chose one Web API `$batch` with a single changeset, each requirement posted with its estimate lines nested (`DataverseScopeStore.BuildDraftBatch`), over creating rows one by one from a flow loop, because Dataverse runs a changeset as one transaction with the plug-ins inside it, so one refused row keeps nothing. Cost we accepted: the batch body is assembled by hand, a failed changeset comes back as HTTP 200 with the error inside the body (`BatchFailure` reads it), and the run is logged before the write and then marked Failed if the write fails, rather than rolled back with it.

## 7. Fixture mode is the default

Chose a stored reply (`FixtureAssistClient`, embedded `scope-assist-fixture.json`, selected by `SCOPE_ASSIST_MODE`) over making Foundry the default, because the demo and the tests must run with no Azure subscription and no key, and the stored reply still goes through the same validation and the same Draft-only write path as a live one. Cost we accepted: every session gets the same 15 proposals in fixture mode, and the stored reply was written for the demo, not captured from Claude. It is the Salesforce fixture with Power Platform wording.

## 8. Solution source generated from one spec

Chose `tools/generate_solution.py` writing the unpacked solution over exporting it from an environment, because nothing in this repo is deployed yet, and one spec keeps the choice values, forms, views, relationship names and flows in step with the code (`SolutionSourceTests` checks them against `Choices`, `Schema` and `DataverseScopeStore`). Cost we accepted: the XML is hand-authored. `pac solution pack` packs it (with one warning about the environment variable root components), but it has not been imported, and a first import may need changes. The plug-in step registrations are written down in `deploy/plugin-steps.json`, not in the solution.

## 9. Deletes are refused by a plug-in

Chose a Delete step on all five tables (`KeepOnRecordPlugin`) over relying on a security role, because no security role is built yet and the guardrail should hold for every user, including a system administrator using the API. Parent relationships are also set to Restrict. Cost we accepted: removing a test row means turning the step off first, and an organization that needs a retention policy will have to change this rule on purpose.

## 10. A refusal fails the run; no fallback model

Chose to log a refused or cut-off reply as Failed and write nothing (`FoundryClaudeClient.ProposeAsync`) over retrying on a fallback model, because the run log should name the one model that wrote a set of drafts, and a person can run the assist again. Cost we accepted: a refused session needs a person to try again. The Anthropic SDK's client-side refusal fallback handler would add a fallback on Foundry if a team wants one.
