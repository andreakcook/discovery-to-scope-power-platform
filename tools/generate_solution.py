"""Write the unpacked Dataverse solution under solution/DiscoveryToScope from one spec.

The tables, choices, relationships, forms, views, model-driven app, site map, environment variables,
connection references and both cloud flows all come from the spec below, so they cannot drift apart.
Choice values must match src/DiscoveryToScope.Core/Choices.cs; SolutionSourceTests checks that.

Run: python3 tools/generate_solution.py          (writes the files)
     python3 tools/generate_solution.py --check  (exit 1 if the checked-in files differ)

The output follows the folder layout `pac solution unpack` produces. It is hand-authored, not exported
from an environment: `pac solution pack` packs it, but it has not yet been imported into an environment.
"""
from __future__ import annotations

import argparse
import json
import sys
import uuid
from pathlib import Path
from xml.sax.saxutils import escape, quoteattr

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "solution" / "DiscoveryToScope"
NS = uuid.UUID("7c1f8a52-5d0e-4c11-9a43-2d9e6b1e0a01")
FIRST_VALUE = 729100000
XML_HEAD = '<?xml version="1.0" encoding="utf-8"?>\n'


def gid(*parts: str) -> str:
    """Stable GUIDs, so regenerating never churns ids."""
    return str(uuid.uuid5(NS, "/".join(parts)))


# ---------- spec ----------
# Column: (SchemaName, kind, display name, description, options)
CHOICES = {
    "reviewstatus": ["Draft", "Approved", "Rejected"],
    "source": ["Claude assist", "Person"],
    "type": ["Membership", "Programs", "Data", "Integration", "Reporting", "Security", "Training"],
    "priority": ["Must have", "Should have", "Could have"],
    "fit": ["Standard", "Configure", "Build", "Out of Scope"],
    "phase": ["Discover and Design", "Configure and Build", "Data and Integration", "Train and Launch"],
    "role": ["Solution Architect", "Power Platform Maker", "Developer", "Data Specialist", "Trainer"],
    "effortsize": ["S", "M", "L"],
    "scopestatus": ["Draft", "In Review", "Approved"],
    "sessionstatus": ["Planned", "Complete"],
    "mode": ["Fixture", "Live"],
    "outcome": ["Success", "Refused", "Failed"],
}

REVIEW_COLUMNS = [
    ("rvb_Source", "choice:source", "Source", "Who first proposed this item. Set when the row is created and never changed.", {"default": "Person"}),
    ("rvb_ReviewStatus", "choice:reviewstatus", "Review Status", "Draft until a person approves or rejects it.", {"default": "Draft"}),
    ("rvb_ReviewerNote", "memo", "Reviewer Note", "Required to reject.", {}),
    ("rvb_ApprovedBy", "lookup:systemuser", "Approved By", "Set by the system when a person approves. Cleared if approved content changes.", {}),
    ("rvb_ApprovedOn", "datetime", "Approved On", "Set by the system when a person approves.", {}),
    ("rvb_AssistRun", "lookup:rvb_assistrun", "Assist Run", "The Claude assist run that proposed this item.", {}),
]

TABLES = [
    {
        "schema": "rvb_DiscoverySession", "display": "Discovery Session", "plural": "Discovery Sessions",
        "description": "One discovery conversation, captured question-first.",
        "name": ("Session Name", 200, None),
        "columns": [
            ("rvb_Account", "lookup:account", "Organization", "The client organization.", {}),
            ("rvb_Engagement", "text:200", "Engagement", "What the engagement is called.", {}),
            ("rvb_SessionDate", "date", "Session Date", "", {}),
            ("rvb_SessionStatus", "choice:sessionstatus", "Session Status", "", {"default": "Planned"}),
            ("rvb_LeaderQuestion", "memo", "The Question", "The leader's answer to: What's the decision standing between you and your next stage of growth?", {}),
            ("rvb_Goals", "memo", "Goals", "", {}),
            ("rvb_CurrentState", "memo", "How It Runs Today", "", {}),
            ("rvb_Pains", "memo", "Pains", "", {}),
            ("rvb_SystemsInUse", "memo", "Systems In Use", "", {}),
            ("rvb_SuccessMeasures", "memo", "Success Measures", "", {}),
            ("rvb_Notes", "memo", "Notes", "", {}),
            ("rvb_DatasetId", "text:50", "Dataset ID", "Key for rerunnable demo loads.", {}),
        ],
        "key": "rvb_DatasetId",
    },
    {
        "schema": "rvb_Requirement", "display": "Requirement", "plural": "Requirements",
        "description": "A requirement heard in discovery, with its fit. Claude assist proposes; a person approves.",
        "name": ("Title", 80, None),
        "columns": [
            ("rvb_DiscoverySession", "lookup:rvb_discoverysession", "Discovery Session", "", {"parent": True}),
            ("rvb_ProposalKey", "text:20", "Key", "R1, R2 and so on.", {}),
            ("rvb_Description", "memo", "Description", "", {}),
            ("rvb_Type", "choice:type", "Type", "", {}),
            ("rvb_Priority", "choice:priority", "Priority", "", {}),
            ("rvb_Fit", "choice:fit", "Fit", "Standard works as shipped; Configure is setup with no code; Build is custom code or an integration; Out of Scope belongs elsewhere.", {}),
            ("rvb_Rationale", "memo", "Rationale", "", {}),
        ] + REVIEW_COLUMNS,
    },
    {
        "schema": "rvb_EstimateLine", "display": "Estimate Line", "plural": "Estimate Lines",
        "description": "Effort for one requirement: phase, role and size. Hours follow the size.",
        "name": ("Line Number", 100, "EST-{SEQNUM:5}"),
        "columns": [
            ("rvb_Requirement", "lookup:rvb_requirement", "Requirement", "", {"parent": True}),
            ("rvb_Phase", "choice:phase", "Phase", "", {}),
            ("rvb_Role", "choice:role", "Role", "", {}),
            ("rvb_EffortSize", "choice:effortsize", "Effort Size", "S, M or L. Hours follow the size.", {}),
            ("rvb_Hours", "decimal", "Hours", "Set by the system from the effort size.", {}),
            ("rvb_Assumptions", "memo", "Assumptions", "", {}),
        ] + REVIEW_COLUMNS,
    },
    {
        "schema": "rvb_ScopeDocument", "display": "Scope Document", "plural": "Scope Documents",
        "description": "The draft statement of work for a session, built only from approved items.",
        "name": ("Name", 100, None),
        "columns": [
            ("rvb_DiscoverySession", "lookup:rvb_discoverysession", "Discovery Session", "", {"parent": True}),
            ("rvb_Status", "choice:scopestatus", "Status", "Draft, In Review, Approved. Cannot move forward while any proposal is Draft.", {"default": "Draft"}),
            ("rvb_Version", "int", "Version", "", {}),
            ("rvb_ClientQuestion", "memo", "Client Question", "Copied from the session when the draft is generated.", {}),
            ("rvb_GeneratedOn", "datetime", "Generated On", "", {}),
            ("rvb_TotalHours", "decimal", "Total Hours", "Approved hours only.", {}),
            ("rvb_ApprovedBy", "lookup:systemuser", "Approved By", "Set by the system.", {}),
            ("rvb_ApprovedOn", "datetime", "Approved On", "Set by the system.", {}),
        ],
        "notes": True,
    },
    {
        "schema": "rvb_AssistRun", "display": "Assist Run", "plural": "Assist Runs",
        "description": "Audit log: one row for every Claude assist run that reaches the assist client. Created By is the person who ran it.",
        "name": ("Run Number", 100, "RUN-{SEQNUM:4}"),
        "columns": [
            ("rvb_DiscoverySession", "lookup:rvb_discoverysession", "Discovery Session", "", {"parent": True}),
            ("rvb_Mode", "choice:mode", "Mode", "", {}),
            ("rvb_Model", "text:100", "Model", "", {}),
            ("rvb_Outcome", "choice:outcome", "Outcome", "", {}),
            ("rvb_Message", "memo", "Message", "", {}),
            ("rvb_RequirementsProposed", "int", "Requirements Proposed", "", {}),
            ("rvb_EstimateLinesProposed", "int", "Estimate Lines Proposed", "", {}),
        ],
    },
]

VIEWS = {
    "rvb_DiscoverySession": [("Active Discovery Sessions", True, ["rvb_name", "rvb_account", "rvb_sessiondate", "rvb_sessionstatus"], [], "rvb_sessiondate")],
    "rvb_Requirement": [
        ("Active Requirements", True, ["rvb_proposalkey", "rvb_name", "rvb_discoverysession", "rvb_fit", "rvb_priority", "rvb_reviewstatus", "rvb_approvedby"], [], "rvb_proposalkey"),
        ("Requirements Waiting for Review", False, ["rvb_proposalkey", "rvb_name", "rvb_discoverysession", "rvb_fit", "rvb_source"], [("rvb_reviewstatus", "reviewstatus", "Draft")], "rvb_proposalkey"),
    ],
    "rvb_EstimateLine": [
        ("Active Estimate Lines", True, ["rvb_name", "rvb_requirement", "rvb_phase", "rvb_role", "rvb_effortsize", "rvb_hours", "rvb_reviewstatus"], [], "rvb_name"),
        ("Estimate Lines Waiting for Review", False, ["rvb_name", "rvb_requirement", "rvb_phase", "rvb_role", "rvb_effortsize", "rvb_hours"], [("rvb_reviewstatus", "reviewstatus", "Draft")], "rvb_name"),
    ],
    "rvb_ScopeDocument": [("Active Scope Documents", True, ["rvb_name", "rvb_discoverysession", "rvb_status", "rvb_version", "rvb_totalhours", "rvb_approvedby"], [], "rvb_name")],
    "rvb_AssistRun": [("Assist Runs", True, ["rvb_name", "rvb_discoverysession", "rvb_mode", "rvb_outcome", "rvb_requirementsproposed", "rvb_estimatelinesproposed", "createdby", "createdon"], [], "createdon")],
}

SUBGRIDS = {  # parent form -> (label, child schema, relationship)
    "rvb_DiscoverySession": [
        ("Requirements", "rvb_requirement", "rvb_discoverysession_requirement"),
        ("Scope Documents", "rvb_scopedocument", "rvb_discoverysession_scopedocument"),
        ("Assist Runs", "rvb_assistrun", "rvb_discoverysession_assistrun"),
    ],
    "rvb_Requirement": [("Estimate Lines", "rvb_estimateline", "rvb_requirement_estimateline")],
}

ENV_VARS = [
    ("rvb_ScopeAssistBaseUrl", "Scope Assist Function URL", "The Azure Function app base URL, for example https://yourapp.azurewebsites.net/api.", "String", 100000000),
    ("rvb_ScopeAssistFunctionKey", "Scope Assist Function Key", "The function key, held in Azure Key Vault. Set it as a Key Vault secret reference.", "Secret", 100000005),
]

CLASS = {
    "text": "{4273EDBD-AC1D-40d3-9FB2-095C621B552D}", "memo": "{E0DECE4B-6FC8-4a8f-A065-082708572369}",
    "choice": "{3EF39988-22BB-4f0b-BBBE-64B5A3748AEE}", "lookup": "{270BD3DB-D9AF-4782-9025-509E298DEC0A}",
    "datetime": "{5B773807-9FB2-42db-97C3-7A91EFF8ADFF}", "date": "{5B773807-9FB2-42db-97C3-7A91EFF8ADFF}",
    "decimal": "{C3EFE0C3-0EC6-42be-8349-CBD9079DFD8E}", "int": "{C6D124CA-7EDA-4a60-AEA9-7FB8D318B68F}",
    "subgrid": "{E7A81278-8635-4d9e-8D4D-59480B391C5B}",
}


def logical(schema: str) -> str:
    return schema.lower()


def entity_set(table_logical: str) -> str:
    return table_logical + "s"


# ---------- attributes ----------

COMMON_FLAGS = """          <IntroducedVersion>1.0.0.0</IntroducedVersion>
          <IsCustomizable>1</IsCustomizable>
          <IsRenameable>1</IsRenameable>
          <CanModifySearchSettings>1</CanModifySearchSettings>
          <CanModifyRequirementLevelSettings>1</CanModifyRequirementLevelSettings>
          <CanModifyAdditionalSettings>1</CanModifyAdditionalSettings>
          <SourceType>0</SourceType>
          <IsGlobalFilterEnabled>0</IsGlobalFilterEnabled>
          <IsSortableEnabled>0</IsSortableEnabled>
          <CanModifyGlobalFilterSettings>1</CanModifyGlobalFilterSettings>
          <CanModifyIsSortableSettings>1</CanModifyIsSortableSettings>
          <IsDataSourceSecret>0</IsDataSourceSecret>
"""


def attribute(physical: str, type_: str, display: str, description: str, body: str, *, custom: bool = True,
              required: str = "none", mask: str = "ValidForAdvancedFind|ValidForForm|ValidForGrid",
              create: int = 1, update: int = 1, audit: int = 1, autonumber: str = "", searchable: int = 0) -> str:
    return f"""        <attribute PhysicalName="{physical}">
          <Type>{type_}</Type>
          <Name>{physical.lower()}</Name>
          <LogicalName>{physical.lower()}</LogicalName>
          <RequiredLevel>{required}</RequiredLevel>
          <DisplayMask>{mask}</DisplayMask>
          <ImeMode>auto</ImeMode>
          <ValidForUpdateApi>{update}</ValidForUpdateApi>
          <ValidForReadApi>1</ValidForReadApi>
          <ValidForCreateApi>{create}</ValidForCreateApi>
          <IsCustomField>{1 if custom else 0}</IsCustomField>
          <IsAuditEnabled>{audit}</IsAuditEnabled>
          <IsSecured>0</IsSecured>
{COMMON_FLAGS}          <AutoNumberFormat>{escape(autonumber)}</AutoNumberFormat>
          <IsSearchable>{searchable}</IsSearchable>
          <IsFilterable>1</IsFilterable>
          <IsRetrievable>1</IsRetrievable>
          <IsLocalizable>0</IsLocalizable>
{body}          <displaynames>
            <displayname description={quoteattr(display)} languagecode="1033" />
          </displaynames>
          <Descriptions>
            <Description description={quoteattr(description)} languagecode="1033" />
          </Descriptions>
        </attribute>
"""


def options_xml(labels: list[str]) -> str:
    rows = []
    for index, label in enumerate(labels):
        rows.append(f"""              <option value="{FIRST_VALUE + index}" ExternalValue="" IsHidden="0">
                <labels>
                  <label description={quoteattr(label)} languagecode="1033" />
                </labels>
              </option>
""")
    return "".join(rows)


def column_xml(table_logical: str, column: tuple) -> str:
    physical, kind, display, description, extra = column
    base, _, arg = kind.partition(":")
    if base == "text":
        return attribute(physical, "nvarchar", display, description, f"          <Format>text</Format>\n          <MaxLength>{arg}</MaxLength>\n          <Length>{int(arg) * 2}</Length>\n")
    if base == "memo":
        return attribute(physical, "ntext", display, description, "          <Format>textarea</Format>\n          <MaxLength>10000</MaxLength>\n")
    if base in ("datetime", "date"):
        fmt = "datetime" if base == "datetime" else "date"
        behavior = 1 if base == "datetime" else 2
        return attribute(physical, "datetime", display, description, f"          <Format>{fmt}</Format>\n          <CanChangeDateTimeBehavior>1</CanChangeDateTimeBehavior>\n          <Behavior>{behavior}</Behavior>\n")
    if base == "decimal":
        return attribute(physical, "decimal", display, description, "          <MinValue>0</MinValue>\n          <MaxValue>100000</MaxValue>\n          <Accuracy>2</Accuracy>\n")
    if base == "int":
        return attribute(physical, "int", display, description, "          <Format>none</Format>\n          <MinValue>0</MinValue>\n          <MaxValue>2147483647</MaxValue>\n")
    if base == "lookup":
        return attribute(physical, "lookup", display, description, "          <LookupStyle>single</LookupStyle>\n          <LookupTypes />\n",
                         required="applicationrequired" if extra.get("parent") else "none")
    if base == "choice":
        labels = CHOICES[arg]
        default = extra.get("default")
        default_xml = f"          <AppDefaultValue>{FIRST_VALUE + labels.index(default)}</AppDefaultValue>\n" if default else "          <AppDefaultValue>-1</AppDefaultValue>\n"
        body = default_xml + f"""          <optionset Name="{table_logical}_{physical.lower()}">
            <OptionSetType>picklist</OptionSetType>
            <IntroducedVersion>1.0.0.0</IntroducedVersion>
            <IsCustomizable>1</IsCustomizable>
            <displaynames>
              <displayname description={quoteattr(display)} languagecode="1033" />
            </displaynames>
            <Descriptions>
              <Description description="" languagecode="1033" />
            </Descriptions>
            <options>
{options_xml(labels)}            </options>
          </optionset>
"""
        return attribute(physical, "picklist", display, description, body)
    raise ValueError(kind)


def state_status(table_logical: str, display: str) -> str:
    state = attribute("statecode", "state", "Status", f"Status of the {display}", f"""          <optionset Name="{table_logical}_statecode">
            <OptionSetType>state</OptionSetType>
            <IntroducedVersion>1.0.0.0</IntroducedVersion>
            <IsCustomizable>1</IsCustomizable>
            <displaynames>
              <displayname description="Status" languagecode="1033" />
            </displaynames>
            <Descriptions>
              <Description description="Status of the {display}" languagecode="1033" />
            </Descriptions>
            <states>
              <state value="0" defaultstatus="1" invariantname="Active" IsHidden="0">
                <labels>
                  <label description="Active" languagecode="1033" />
                </labels>
              </state>
              <state value="1" defaultstatus="2" invariantname="Inactive" IsHidden="0">
                <labels>
                  <label description="Inactive" languagecode="1033" />
                </labels>
              </state>
            </states>
          </optionset>
""", custom=False, required="systemrequired", create=0)
    status = attribute("statuscode", "status", "Status Reason", f"Reason for the status of the {display}", f"""          <optionset Name="{table_logical}_statuscode">
            <OptionSetType>status</OptionSetType>
            <IntroducedVersion>1.0.0.0</IntroducedVersion>
            <IsCustomizable>1</IsCustomizable>
            <displaynames>
              <displayname description="Status Reason" languagecode="1033" />
            </displaynames>
            <Descriptions>
              <Description description="Reason for the status of the {display}" languagecode="1033" />
            </Descriptions>
            <statuses>
              <status value="1" state="0" IsHidden="0">
                <labels>
                  <label description="Active" languagecode="1033" />
                </labels>
              </status>
              <status value="2" state="1" IsHidden="0">
                <labels>
                  <label description="Inactive" languagecode="1033" />
                </labels>
              </status>
            </statuses>
          </optionset>
""", custom=False)
    return state + status


def entity_xml(table: dict) -> str:
    schema = table["schema"]
    table_logical = logical(schema)
    name_display, name_length, autonumber = table["name"]
    attributes = [
        attribute(f"{schema}Id", "primarykey", table["display"], "Unique identifier for entity instances", "", custom=False,
                  required="systemrequired", mask="ValidForAdvancedFind|RequiredForGrid", update=0, audit=0),
        attribute("rvb_Name", "nvarchar", name_display, "", f"          <Format>text</Format>\n          <MaxLength>{name_length}</MaxLength>\n          <Length>{name_length * 2}</Length>\n",
                  required="none" if autonumber else "applicationrequired",
                  mask="PrimaryName|ValidForAdvancedFind|ValidForForm|ValidForGrid|RequiredForForm" + ("|ReadOnlyInUI" if autonumber else ""),
                  autonumber=autonumber or "", searchable=1),
    ]
    attributes += [column_xml(table_logical, column) for column in sorted(table["columns"], key=lambda c: c[0].lower())]
    attributes.append(state_status(table_logical, table["display"]))
    keys = ""
    if table.get("key"):
        key = table["key"]
        keys = f"""      <EntityKeys>
        <EntityKey>
          <Name>{key}_Key</Name>
          <LogicalName>{key.lower()}_key</LogicalName>
          <IntroducedVersion>1.0.0.0</IntroducedVersion>
          <IsCustomizable>0</IsCustomizable>
          <EntityKeyAttributes>
            <AttributeName>{key.lower()}</AttributeName>
          </EntityKeyAttributes>
          <displaynames>
            <displayname description="Dataset ID" languagecode="1033" />
          </displaynames>
        </EntityKey>
      </EntityKeys>
"""
    return XML_HEAD + f"""<Entity xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <Name LocalizedName={quoteattr(table["display"])} OriginalName={quoteattr(table["display"])}>{schema}</Name>
  <EntityInfo>
    <entity Name="{schema}">
      <LocalizedNames>
        <LocalizedName description={quoteattr(table["display"])} languagecode="1033" />
      </LocalizedNames>
      <LocalizedCollectionNames>
        <LocalizedCollectionName description={quoteattr(table["plural"])} languagecode="1033" />
      </LocalizedCollectionNames>
      <Descriptions>
        <Description description={quoteattr(table["description"])} languagecode="1033" />
      </Descriptions>
      <attributes>
{"".join(attributes)}      </attributes>
{keys}      <EntitySetName>{entity_set(table_logical)}</EntitySetName>
      <IsDuplicateCheckSupported>0</IsDuplicateCheckSupported>
      <IsBusinessProcessEnabled>0</IsBusinessProcessEnabled>
      <IsRequiredOffline>0</IsRequiredOffline>
      <IsInteractionCentricEnabled>0</IsInteractionCentricEnabled>
      <IsCollaboration>0</IsCollaboration>
      <AutoRouteToOwnerQueue>0</AutoRouteToOwnerQueue>
      <IsConnectionsEnabled>0</IsConnectionsEnabled>
      <EntityColor></EntityColor>
      <IsDocumentManagementEnabled>0</IsDocumentManagementEnabled>
      <AutoCreateAccessTeams>0</AutoCreateAccessTeams>
      <IsOneNoteIntegrationEnabled>0</IsOneNoteIntegrationEnabled>
      <IsKnowledgeManagementEnabled>0</IsKnowledgeManagementEnabled>
      <IsSLAEnabled>0</IsSLAEnabled>
      <IsDocumentRecommendationsEnabled>0</IsDocumentRecommendationsEnabled>
      <IsBPFEntity>0</IsBPFEntity>
      <OwnershipTypeMask>UserOwned</OwnershipTypeMask>
      <IsAuditEnabled>1</IsAuditEnabled>
      <IsRetrieveAuditEnabled>0</IsRetrieveAuditEnabled>
      <IsRetrieveMultipleAuditEnabled>0</IsRetrieveMultipleAuditEnabled>
      <IsActivity>0</IsActivity>
      <ActivityTypeMask></ActivityTypeMask>
      <IsActivityParty>0</IsActivityParty>
      <IsReplicated>0</IsReplicated>
      <IsReplicationUserFiltered>0</IsReplicationUserFiltered>
      <IsMailMergeEnabled>0</IsMailMergeEnabled>
      <IsVisibleInMobile>0</IsVisibleInMobile>
      <IsVisibleInMobileClient>1</IsVisibleInMobileClient>
      <IsReadOnlyInMobileClient>0</IsReadOnlyInMobileClient>
      <IsOfflineInMobileClient>0</IsOfflineInMobileClient>
      <DaysSinceRecordLastModified>0</DaysSinceRecordLastModified>
      <MobileOfflineFilters></MobileOfflineFilters>
      <IsMapiGridEnabled>1</IsMapiGridEnabled>
      <IsReadingPaneEnabled>1</IsReadingPaneEnabled>
      <IsQuickCreateEnabled>0</IsQuickCreateEnabled>
      <SyncToExternalSearchIndex>0</SyncToExternalSearchIndex>
      <IntroducedVersion>1.0.0.0</IntroducedVersion>
      <IsCustomizable>1</IsCustomizable>
      <IsRenameable>1</IsRenameable>
      <IsMappable>1</IsMappable>
      <CanModifyAuditSettings>1</CanModifyAuditSettings>
      <CanModifyMobileVisibility>1</CanModifyMobileVisibility>
      <CanModifyMobileClientVisibility>1</CanModifyMobileClientVisibility>
      <CanModifyMobileClientReadOnly>1</CanModifyMobileClientReadOnly>
      <CanModifyMobileClientOffline>1</CanModifyMobileClientOffline>
      <CanModifyConnectionSettings>1</CanModifyConnectionSettings>
      <CanModifyDuplicateDetectionSettings>1</CanModifyDuplicateDetectionSettings>
      <CanModifyMailMergeSettings>1</CanModifyMailMergeSettings>
      <CanModifyQueueSettings>1</CanModifyQueueSettings>
      <CanCreateAttributes>1</CanCreateAttributes>
      <CanCreateForms>1</CanCreateForms>
      <CanCreateCharts>1</CanCreateCharts>
      <CanCreateViews>1</CanCreateViews>
      <CanModifyAdditionalSettings>1</CanModifyAdditionalSettings>
      <CanEnableSyncToExternalSearchIndex>1</CanEnableSyncToExternalSearchIndex>
      <EnforceStateTransitions>0</EnforceStateTransitions>
      <CanChangeHierarchicalRelationship>1</CanChangeHierarchicalRelationship>
      <EntityHelpUrlEnabled>0</EntityHelpUrlEnabled>
      <ChangeTrackingEnabled>0</ChangeTrackingEnabled>
      <CanChangeTrackingBeEnabled>1</CanChangeTrackingBeEnabled>
      <IsEnabledForExternalChannels>0</IsEnabledForExternalChannels>
      <IsMSTeamsIntegrationEnabled>0</IsMSTeamsIntegrationEnabled>
      <IsSolutionAware>0</IsSolutionAware>
      <HasNotes>{1 if table.get("notes") else 0}</HasNotes>
    </entity>
  </EntityInfo>
  <FormXml />
  <SavedQueries />
  <RibbonDiffXml />
</Entity>
"""


# ---------- relationships ----------

def relationships() -> list[dict]:
    result = []
    for table in TABLES:
        for physical, kind, display, _, extra in table["columns"]:
            base, _, target = kind.partition(":")
            if base != "lookup":
                continue
            referenced = {"account": "Account", "systemuser": "SystemUser"}.get(target) or next(t["schema"] for t in TABLES if logical(t["schema"]) == target)
            child = logical(table["schema"]).removeprefix("rvb_")
            name = f"rvb_{target.removeprefix('rvb_')}_{child}"
            if physical.lower().removeprefix("rvb_") != target.removeprefix("rvb_"):
                name += "_" + physical.lower().removeprefix("rvb_")
            result.append({
                "name": name, "referencing": table["schema"], "referenced": referenced, "attribute": physical,
                # Parents are kept: deleting a session or requirement is refused while children exist.
                "delete": "Restrict" if extra.get("parent") else "RemoveLink",
            })
    return result


def relationship_xml(rel: dict) -> str:
    return f"""  <EntityRelationship Name="{rel['name']}">
    <EntityRelationshipType>OneToMany</EntityRelationshipType>
    <IsCustomizable>1</IsCustomizable>
    <IntroducedVersion>1.0.0.0</IntroducedVersion>
    <IsHierarchical>0</IsHierarchical>
    <ReferencingEntityName>{rel['referencing']}</ReferencingEntityName>
    <ReferencedEntityName>{rel['referenced']}</ReferencedEntityName>
    <CascadeAssign>NoCascade</CascadeAssign>
    <CascadeDelete>{rel['delete']}</CascadeDelete>
    <CascadeArchive>RemoveLink</CascadeArchive>
    <CascadeReparent>NoCascade</CascadeReparent>
    <CascadeShare>NoCascade</CascadeShare>
    <CascadeUnshare>NoCascade</CascadeUnshare>
    <CascadeRollupView>NoCascade</CascadeRollupView>
    <IsValidForAdvancedFind>1</IsValidForAdvancedFind>
    <ReferencingAttributeName>{rel['attribute']}</ReferencingAttributeName>
    <RelationshipDescription />
    <EntityRelationshipRoles>
      <EntityRelationshipRole>
        <NavPaneDisplayOption>UseCollectionName</NavPaneDisplayOption>
        <NavPaneArea>Details</NavPaneArea>
        <NavPaneOrder>10000</NavPaneOrder>
        <NavigationPropertyName>{rel['attribute']}</NavigationPropertyName>
        <RelationshipRoleType>1</RelationshipRoleType>
      </EntityRelationshipRole>
      <EntityRelationshipRole>
        <NavigationPropertyName>{rel['name']}</NavigationPropertyName>
        <RelationshipRoleType>0</RelationshipRoleType>
      </EntityRelationshipRole>
    </EntityRelationshipRoles>
  </EntityRelationship>
"""


# ---------- forms and views ----------

def control(column: tuple) -> str:
    physical, kind, display, _, _ = column
    base = kind.partition(":")[0]
    return f"""                    <row>
                      <cell id="{{{gid('cell', physical)}}}">
                        <labels>
                          <label description={quoteattr(display)} languagecode="1033" />
                        </labels>
                        <control id="{physical.lower()}" classid="{CLASS[base]}" datafieldname="{physical.lower()}" />
                      </cell>
                    </row>
"""


def section(table_schema: str, label: str, rows: str) -> str:
    return f"""                <section showlabel="true" showbar="false" IsUserDefined="0" id="{{{gid('section', table_schema, label)}}}" columns="1">
                  <labels>
                    <label description={quoteattr(label)} languagecode="1033" />
                  </labels>
                  <rows>
{rows}                  </rows>
                </section>
"""


def subgrid(table_schema: str, label: str, child: str, relationship: str) -> str:
    child_schema = next(t["schema"] for t in TABLES if logical(t["schema"]) == child)
    view = gid("view", child_schema, VIEWS[child_schema][0][0])
    return f"""                    <row>
                      <cell id="{{{gid('gridcell', table_schema, relationship)}}}" showlabel="true" rowspan="8" colspan="1" auto="false">
                        <labels>
                          <label description={quoteattr(label)} languagecode="1033" />
                        </labels>
                        <control indicationOfSubgrid="true" id="grid_{relationship}" classid="{CLASS['subgrid']}" uniqueid="{{{gid('grid', relationship)}}}">
                          <parameters>
                            <ViewId>{{{view}}}</ViewId>
                            <IsUserView>false</IsUserView>
                            <RelationshipName>{relationship}</RelationshipName>
                            <TargetEntityType>{child}</TargetEntityType>
                            <AutoExpand>Fixed</AutoExpand>
                            <EnableQuickFind>false</EnableQuickFind>
                            <EnableViewPicker>false</EnableViewPicker>
                            <EnableJumpBar>false</EnableJumpBar>
                            <ChartGridMode>Grid</ChartGridMode>
                            <VisualizationId />
                            <IsUserChart>false</IsUserChart>
                            <EnableChartPicker>false</EnableChartPicker>
                            <RecordsPerPage>25</RecordsPerPage>
                          </parameters>
                        </control>
                      </cell>
                    </row>
""" + "                    <row />\n" * 7


def form_xml(table: dict) -> str:
    schema = table["schema"]
    review_names = {c[0] for c in REVIEW_COLUMNS}
    name_column = ("rvb_Name", "text:100", table["name"][0], "", {})
    main = [name_column] + [c for c in table["columns"] if c[0] not in review_names and c[0] != "rvb_DatasetId"]
    sections = section(schema, table["display"], "".join(control(c) for c in main))
    if any(c[0] in review_names for c in table["columns"]):
        sections += section(schema, "Review", "".join(control(c) for c in REVIEW_COLUMNS))
    for label, child, relationship in SUBGRIDS.get(schema, []):
        sections += section(schema, label, subgrid(schema, label, child, relationship))
    form_id = gid("form", schema)
    return XML_HEAD + f"""<forms xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <systemform>
    <formid>{{{form_id}}}</formid>
    <IntroducedVersion>1.0.0.0</IntroducedVersion>
    <FormPresentation>1</FormPresentation>
    <FormActivationState>1</FormActivationState>
    <form>
      <tabs>
        <tab verticallayout="true" id="{{{gid('tab', schema)}}}" IsUserDefined="1">
          <labels>
            <label description="General" languagecode="1033" />
          </labels>
          <columns>
            <column width="100%">
              <sections>
{sections}              </sections>
            </column>
          </columns>
        </tab>
      </tabs>
    </form>
    <IsCustomizable>1</IsCustomizable>
    <CanBeDeleted>1</CanBeDeleted>
    <LocalizedNames>
      <LocalizedName description="Information" languagecode="1033" />
    </LocalizedNames>
    <Descriptions>
      <Description description={quoteattr(table["description"])} languagecode="1033" />
    </Descriptions>
  </systemform>
</forms>
"""


def view_xml(table: dict, view: tuple) -> str:
    schema = table["schema"]
    table_logical = logical(schema)
    name, default, columns, filters, order = view
    cells = "".join(f'          <cell name="{c}" width="150" />\n' for c in columns)
    attrs = "".join(f'          <attribute name="{c}" />\n' for c in columns + [f"{table_logical}id"])
    conditions = '            <condition attribute="statecode" operator="eq" value="0" />\n'
    for column, choice, label in filters:
        conditions += f'            <condition attribute="{column}" operator="eq" value="{FIRST_VALUE + CHOICES[choice].index(label)}" />\n'
    descending = "true" if order in ("createdon", "rvb_sessiondate") else "false"
    return XML_HEAD + f"""<savedqueries xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <savedquery>
    <IsCustomizable>1</IsCustomizable>
    <CanBeDeleted>{0 if default else 1}</CanBeDeleted>
    <isquickfindquery>0</isquickfindquery>
    <isprivate>0</isprivate>
    <isdefault>{1 if default else 0}</isdefault>
    <savedqueryid>{{{gid('view', schema, name)}}}</savedqueryid>
    <layoutxml>
      <grid name="resultset" jump="{columns[0]}" select="1" icon="1" preview="1">
        <row name="result" id="{table_logical}id">
{cells}        </row>
      </grid>
    </layoutxml>
    <querytype>0</querytype>
    <fetchxml>
      <fetch version="1.0" output-format="xml-platform" mapping="logical">
        <entity name="{table_logical}">
{attrs}          <order attribute="{order}" descending="{descending}" />
          <filter type="and">
{conditions}          </filter>
        </entity>
      </fetch>
    </fetchxml>
    <IntroducedVersion>1.0.0.0</IntroducedVersion>
    <LocalizedNames>
      <LocalizedName description={quoteattr(name)} languagecode="1033" />
    </LocalizedNames>
  </savedquery>
</savedqueries>
"""


# ---------- cloud flows ----------

FLOWS = [
    {
        "name": "Propose Requirements (Claude assist)",
        "file": "ProposeRequirementsClaudeAssist",
        "description": "Run from a discovery session in the model-driven app. Calls the Scope Assist function, which writes Claude's proposals as Drafts for a person to review.",
        "route": "propose-scope",
        "reply": "@{body('Call_Scope_Assist')?['message']}",
    },
    {
        "name": "Generate Draft SOW",
        "file": "GenerateDraftSow",
        "description": "Run from a discovery session in the model-driven app. Builds the draft statement of work from approved items only and keeps it as a note on the scope document.",
        "route": "generate-sow",
        "reply": "@{body('Call_Scope_Assist')?['message']}",
    },
]


def flow_json(flow: dict) -> dict:
    return {
        "properties": {
            "connectionReferences": {
                "shared_commondataserviceforapps": {
                    "runtimeSource": "embedded",
                    "connection": {"connectionReferenceLogicalName": "rvb_dataverseconnection"},
                    "api": {"name": "shared_commondataserviceforapps"},
                },
                "shared_office365users": {
                    "runtimeSource": "embedded",
                    "connection": {"connectionReferenceLogicalName": "rvb_office365usersconnection"},
                    "api": {"name": "shared_office365users"},
                },
            },
            "definition": {
                "$schema": "https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#",
                "contentVersion": "1.0.0.0",
                "parameters": {
                    "$connections": {"defaultValue": {}, "type": "Object"},
                    "$authentication": {"defaultValue": {}, "type": "SecureObject"},
                    "Scope Assist Function URL (rvb_ScopeAssistBaseUrl)": {
                        "defaultValue": "", "type": "String",
                        "metadata": {"schemaName": "rvb_ScopeAssistBaseUrl"},
                    },
                    "Scope Assist Function Key (rvb_ScopeAssistFunctionKey)": {
                        "defaultValue": "", "type": "SecureString",
                        "metadata": {"schemaName": "rvb_ScopeAssistFunctionKey"},
                    },
                },
                "triggers": {
                    "When_a_discovery_session_is_selected": {
                        "type": "OpenApiConnectionWebhook",
                        "description": "Run from the Flow menu on a Discovery Session, as the signed-in user.",
                        "inputs": {
                            "host": {
                                "connectionName": "shared_commondataserviceforapps",
                                "operationId": "SubscribeWebhookTrigger_Selected",
                                "apiId": "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
                            },
                            "parameters": {"entityName": "rvb_discoverysessions"},
                            "authentication": "@parameters('$authentication')",
                        },
                    }
                },
                "actions": {
                    "Get_my_profile": {
                        "runAfter": {},
                        "type": "OpenApiConnection",
                        "description": "The Microsoft Entra object id of the person who clicked. The function runs every Dataverse call as this person.",
                        "inputs": {
                            "host": {
                                "connectionName": "shared_office365users",
                                "operationId": "MyProfile_V2",
                                "apiId": "/providers/Microsoft.PowerApps/apis/shared_office365users",
                            },
                            "parameters": {"$select": "id"},
                            "authentication": "@parameters('$authentication')",
                        },
                    },
                    "Call_Scope_Assist": {
                        "runAfter": {"Get_my_profile": ["Succeeded"]},
                        "type": "Http",
                        "inputs": {
                            "method": "POST",
                            "uri": f"@{{parameters('Scope Assist Function URL (rvb_ScopeAssistBaseUrl)')}}/{flow['route']}",
                            "headers": {
                                "Content-Type": "application/json",
                                "x-functions-key": "@parameters('Scope Assist Function Key (rvb_ScopeAssistFunctionKey)')",
                            },
                            "body": {
                                "sessionId": "@triggerOutputs()?['body/rvb_discoverysessionid']",
                                "callerObjectId": "@body('Get_my_profile')?['id']",
                            },
                        },
                        "runtimeConfiguration": {"secureData": {"properties": ["inputs"]}},
                    },
                    "Tell_the_user": {
                        "runAfter": {"Call_Scope_Assist": ["Succeeded"]},
                        "type": "Compose",
                        "description": "The run history shows the outcome. The Assist Runs list on the session shows it too.",
                        "inputs": flow["reply"],
                    },
                },
                "outputs": {},
            },
        },
        "schemaVersion": "1.0.0.0",
    }


def flow_data_xml(flow: dict) -> str:
    workflow_id = gid("flow", flow["file"])
    return XML_HEAD + f"""<Workflow WorkflowId="{{{workflow_id}}}" Name={quoteattr(flow["name"])} Description={quoteattr(flow["description"])} xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <JsonFileName>/Workflows/{flow["file"]}-{workflow_id.upper()}.json</JsonFileName>
  <Type>1</Type>
  <Subprocess>0</Subprocess>
  <Category>5</Category>
  <Mode>0</Mode>
  <Scope>4</Scope>
  <OnDemand>0</OnDemand>
  <TriggerOnCreate>0</TriggerOnCreate>
  <TriggerOnDelete>0</TriggerOnDelete>
  <AsyncAutodelete>0</AsyncAutodelete>
  <SyncWorkflowLogOnFailure>0</SyncWorkflowLogOnFailure>
  <StateCode>1</StateCode>
  <StatusCode>2</StatusCode>
  <RunAs>1</RunAs>
  <IsTransacted>1</IsTransacted>
  <IntroducedVersion>1.0.0.0</IntroducedVersion>
  <IsCustomizable>1</IsCustomizable>
  <BusinessProcessType>0</BusinessProcessType>
  <IsCustomProcessingStepAllowedForOtherPublishers>1</IsCustomProcessingStepAllowedForOtherPublishers>
  <ModernFlowType>0</ModernFlowType>
  <PrimaryEntity>none</PrimaryEntity>
  <LocalizedNames>
    <LocalizedName languagecode="1033" description={quoteattr(flow["name"])} />
  </LocalizedNames>
  <Descriptions>
    <Description languagecode="1033" description={quoteattr(flow["description"])} />
  </Descriptions>
</Workflow>
"""


# ---------- app, site map, environment variables, manifest ----------

def app_module_xml() -> str:
    components = "".join(f'    <AppModuleComponent type="1" schemaName="{logical(t["schema"])}" />\n' for t in TABLES)
    components += "".join(f'    <AppModuleComponent type="26" id="{{{gid("view", t["schema"], v[0])}}}" />\n' for t in TABLES for v in VIEWS[t["schema"]])
    components += "".join(f'    <AppModuleComponent type="60" id="{{{gid("form", t["schema"])}}}" />\n' for t in TABLES)
    components += '    <AppModuleComponent type="62" schemaName="rvb_DiscoveryToScope" />\n'
    return XML_HEAD + f"""<AppModule>
  <UniqueName>rvb_DiscoveryToScope</UniqueName>
  <IntroducedVersion>1.0.0.0</IntroducedVersion>
  <WebResourceId>953b9fac-1e5e-e611-80d6-00155ded156f</WebResourceId>
  <OptimizedFor></OptimizedFor>
  <statecode>0</statecode>
  <statuscode>1</statuscode>
  <FormFactor>1</FormFactor>
  <ClientType>4</ClientType>
  <NavigationType>0</NavigationType>
  <AppModuleComponents>
{components}  </AppModuleComponents>
  <LocalizedNames>
    <LocalizedName description="Discovery to Scope" languagecode="1033" />
  </LocalizedNames>
  <Descriptions>
    <Description description="Discovery, Claude assist proposals, human review and the draft statement of work." languagecode="1033" />
  </Descriptions>
  <appsettings>
    <appsetting settingdefinitionid.uniquename="AppChannel">
      <iscustomizable>1</iscustomizable>
      <value>1</value>
    </appsetting>
  </appsettings>
</AppModule>
"""


def sitemap_xml() -> str:
    groups = [
        ("rvb_grp_discover", "1. Discover", ["rvb_discoverysession"]),
        ("rvb_grp_review", "2. Review", ["rvb_requirement", "rvb_estimateline"]),
        ("rvb_grp_scope", "3. Scope", ["rvb_scopedocument"]),
        ("rvb_grp_audit", "Audit", ["rvb_assistrun"]),
    ]
    plural = {logical(t["schema"]): t["plural"] for t in TABLES}
    body = ""
    for group_id, title, entities in groups:
        subareas = "".join(f"""        <SubArea Id="rvb_sub_{e}" Entity="{e}">
          <Titles>
            <Title LCID="1033" Title={quoteattr(plural[e])} />
          </Titles>
        </SubArea>
""" for e in entities)
        body += f"""      <Group Id="{group_id}">
        <Titles>
          <Title LCID="1033" Title={quoteattr(title)} />
        </Titles>
{subareas}      </Group>
"""
    return XML_HEAD + f"""<AppModuleSiteMap xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <SiteMapUniqueName>rvb_DiscoveryToScope</SiteMapUniqueName>
  <EnableCollapsibleGroups>False</EnableCollapsibleGroups>
  <ShowHome>True</ShowHome>
  <ShowPinned>True</ShowPinned>
  <ShowRecents>True</ShowRecents>
  <SiteMap IntroducedVersion="7.0.0.0">
    <Area Id="rvb_area_scope" ShowGroups="true">
      <Titles>
        <Title LCID="1033" Title="Discovery to Scope" />
      </Titles>
{body}    </Area>
  </SiteMap>
  <LocalizedNames>
    <LocalizedName description="Discovery to Scope" languagecode="1033" />
  </LocalizedNames>
</AppModuleSiteMap>
"""


def env_var_xml(schema: str, display: str, description: str, type_code: int) -> str:
    return XML_HEAD + f"""<environmentvariabledefinition schemaname="{schema}">
  <description default={quoteattr(description)}>
    <label description={quoteattr(description)} languagecode="1033" />
  </description>
  <displayname default={quoteattr(display)}>
    <label description={quoteattr(display)} languagecode="1033" />
  </displayname>
  <introducedversion>1.0.0.0</introducedversion>
  <iscustomizable>1</iscustomizable>
  <isrequired>1</isrequired>
  <secretstore>{1 if type_code == 100000005 else 0}</secretstore>
  <type>{type_code}</type>
</environmentvariabledefinition>
"""


def customizations_xml() -> str:
    refs = [
        ("rvb_dataverseconnection", "Discovery to Scope Dataverse", "shared_commondataserviceforapps", "Dataverse connection for the two flows. Bind it on import."),
        ("rvb_office365usersconnection", "Discovery to Scope Office 365 Users", "shared_office365users", "Reads the signed-in person's Microsoft Entra object id. Bind it on import."),
    ]
    body = "".join(f"""    <connectionreference connectionreferencelogicalname="{name}">
      <connectionreferencedisplayname>{escape(display)}</connectionreferencedisplayname>
      <connectorid>/providers/Microsoft.PowerApps/apis/{api}</connectorid>
      <description>{escape(description)}</description>
      <iscustomizable>1</iscustomizable>
      <promptingbehavior>0</promptingbehavior>
      <statecode>0</statecode>
      <statuscode>1</statuscode>
    </connectionreference>
""" for name, display, api, description in refs)
    return XML_HEAD + f"""<ImportExportXml xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" OrganizationVersion="9.2.0.0" OrganizationSchemaType="Standard" CRMServerServiceabilityVersion="9.2.0.0">
  <Entities />
  <Roles />
  <Workflows />
  <FieldSecurityProfiles />
  <Templates />
  <EntityMaps />
  <EntityRelationships />
  <OrganizationSettings />
  <optionsets />
  <CustomControls />
  <AppModuleSiteMaps />
  <AppModules />
  <EntityDataProviders />
  <connectionreferences>
{body}  </connectionreferences>
  <Languages>
    <Language>1033</Language>
  </Languages>
</ImportExportXml>
"""


def solution_xml() -> str:
    roots = "".join(f'      <RootComponent type="1" schemaName="{logical(t["schema"])}" behavior="0" />\n' for t in TABLES)
    roots += "".join(f'      <RootComponent type="29" id="{{{gid("flow", f["file"])}}}" behavior="0" />\n' for f in FLOWS)
    roots += '      <RootComponent type="62" schemaName="rvb_DiscoveryToScope" behavior="0" />\n'
    roots += '      <RootComponent type="80" schemaName="rvb_DiscoveryToScope" behavior="0" />\n'
    roots += "".join(f'      <RootComponent type="380" schemaName="{e[0]}" behavior="0" />\n' for e in ENV_VARS)
    return XML_HEAD + f"""<ImportExportXml version="9.2.0.0" SolutionPackageVersion="9.2" languagecode="1033" generatedBy="CrmLive" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" OrganizationVersion="9.2.0.0" OrganizationSchemaType="Standard" CRMServerServiceabilityVersion="9.2.0.0">
  <SolutionManifest>
    <UniqueName>DiscoveryToScope</UniqueName>
    <LocalizedNames>
      <LocalizedName description="Discovery to Scope" languagecode="1033" />
    </LocalizedNames>
    <Descriptions>
      <Description description="Discovery sessions, Claude assist proposals, human review and the draft statement of work, for the fictional Riverbend Community Association." languagecode="1033" />
    </Descriptions>
    <Version>1.0.0.0</Version>
    <Managed>0</Managed>
    <Publisher>
      <UniqueName>RiverbendDemo</UniqueName>
      <LocalizedNames>
        <LocalizedName description="Riverbend Demo" languagecode="1033" />
      </LocalizedNames>
      <Descriptions>
        <Description description="Publisher for the fictional Riverbend Community Association demo." languagecode="1033" />
      </Descriptions>
      <EMailAddress xsi:nil="true"></EMailAddress>
      <SupportingWebsiteUrl xsi:nil="true"></SupportingWebsiteUrl>
      <CustomizationPrefix>rvb</CustomizationPrefix>
      <CustomizationOptionValuePrefix>72910</CustomizationOptionValuePrefix>
      <Addresses />
    </Publisher>
    <RootComponents>
{roots}    </RootComponents>
    <MissingDependencies />
  </SolutionManifest>
</ImportExportXml>
"""


def ribbon_xml() -> str:
    return XML_HEAD + """<RibbonDiffXml xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <CustomActions />
  <Templates>
    <RibbonTemplates Id="Mscrm.Templates"></RibbonTemplates>
  </Templates>
  <CommandDefinitions />
  <RuleDefinitions>
    <TabDisplayRules />
    <DisplayRules />
    <EnableRules />
  </RuleDefinitions>
  <LocLabels />
</RibbonDiffXml>
"""


def build() -> dict[Path, str]:
    files: dict[Path, str] = {}
    files[OUT / "Other" / "Solution.xml"] = solution_xml()
    files[OUT / "Other" / "Customizations.xml"] = customizations_xml()
    rels = relationships()
    files[OUT / "Other" / "Relationships.xml"] = XML_HEAD + '<EntityRelationships xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">\n' + \
        "".join(f'  <EntityRelationship Name="{r["name"]}" />\n' for r in sorted(rels, key=lambda r: r["name"])) + "</EntityRelationships>\n"
    for referenced in sorted({r["referenced"] for r in rels}):
        group = [r for r in rels if r["referenced"] == referenced]
        files[OUT / "Other" / "Relationships" / f"{referenced}.xml"] = XML_HEAD + \
            '<EntityRelationships xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">\n' + "".join(relationship_xml(r) for r in group) + "</EntityRelationships>\n"
    for table in TABLES:
        folder = OUT / "Entities" / table["schema"]
        files[folder / "Entity.xml"] = entity_xml(table)
        files[folder / "RibbonDiff.xml"] = ribbon_xml()
        files[folder / "FormXml" / "main" / f"{{{gid('form', table['schema'])}}}.xml"] = form_xml(table)
        for view in VIEWS[table["schema"]]:
            files[folder / "SavedQueries" / f"{{{gid('view', table['schema'], view[0])}}}.xml"] = view_xml(table, view)
    files[OUT / "AppModules" / "rvb_DiscoveryToScope" / "AppModule.xml"] = app_module_xml()
    files[OUT / "AppModuleSiteMaps" / "rvb_DiscoveryToScope" / "AppModuleSiteMap.xml"] = sitemap_xml()
    for flow in FLOWS:
        workflow_id = gid("flow", flow["file"]).upper()
        files[OUT / "Workflows" / f"{flow['file']}-{workflow_id}.json"] = json.dumps(flow_json(flow), indent=2) + "\n"
        files[OUT / "Workflows" / f"{flow['file']}-{workflow_id}.json.data.xml"] = flow_data_xml(flow)
    for schema, display, description, _, type_code in ENV_VARS:
        files[OUT / "environmentvariabledefinitions" / schema / "environmentvariabledefinition.xml"] = env_var_xml(schema, display, description, type_code)
    return files


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="exit 1 if the checked-in files differ from the spec")
    args = parser.parse_args()
    files = build()
    existing = {p for p in OUT.rglob("*") if p.is_file()} if OUT.exists() else set()
    stale = sorted(str(p.relative_to(ROOT)) for p, text in files.items() if not p.exists() or p.read_text() != text)
    extra = sorted(str(p.relative_to(ROOT)) for p in existing - set(files))
    if args.check:
        if stale or extra:
            print("Solution source is out of date. Run python3 tools/generate_solution.py", *stale, *extra, sep="\n  ")
            return 1
        print(f"Solution source matches the spec ({len(files)} files).")
        return 0
    for path in extra:
        (ROOT / path).unlink()
    for path, text in files.items():
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text)
    print(f"Wrote {len(files)} files under {OUT.relative_to(ROOT)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
