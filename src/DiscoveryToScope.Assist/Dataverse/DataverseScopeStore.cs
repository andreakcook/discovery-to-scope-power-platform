using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DiscoveryToScope.Core;

namespace DiscoveryToScope.Assist.Dataverse;

/// <summary>
/// IScopeStore over the Dataverse Web API (v9.2).
///
/// Every request carries the CallerObjectId header, so Dataverse runs it as the person who clicked
/// the command in the model-driven app: their security roles decide which session columns can be read,
/// the plug-ins see them as the user who saved, and Created By on each row is that person. The
/// HttpClient is built by DataverseHttp, which signs in with a Microsoft Entra token.
///
/// Built and tested against recorded request shapes only. It has not yet run against a live environment.
/// </summary>
public sealed class DataverseScopeStore(HttpClient http) : IScopeStore
{
    public const string ApiPath = "api/data/v9.2/";

    // Single-valued navigation properties are the lookup's schema name (case matters in @odata.bind).
    public const string SessionNavigation = "rvb_DiscoverySession";
    public const string AccountNavigation = "rvb_Account";
    public const string RequirementNavigation = "rvb_Requirement";
    public const string AssistRunNavigation = "rvb_AssistRun";
    public const string LinesOfRequirement = "rvb_requirement_estimateline";
    public const string RequirementsOfSession = "rvb_discoverysession_requirement";

    public async Task<DiscoverySession> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var row = await GetJsonAsync(
            $"rvb_discoverysessions({sessionId})?$select=rvb_name,rvb_engagement,rvb_leaderquestion,rvb_goals,rvb_currentstate," +
            "rvb_pains,rvb_systemsinuse,rvb_successmeasures,rvb_notes&$expand=rvb_Account($select=name)", cancellationToken);
        return new DiscoverySession
        {
            Id = sessionId,
            Name = Text(row, Schema.Session.Name) ?? "",
            Organization = Text(row[AccountNavigation], "name") ?? "",
            Engagement = Text(row, Schema.Session.Engagement) ?? "",
            LeaderQuestion = Text(row, Schema.Session.LeaderQuestion),
            Goals = Text(row, Schema.Session.Goals),
            CurrentState = Text(row, Schema.Session.CurrentState),
            Pains = Text(row, Schema.Session.Pains),
            SystemsInUse = Text(row, Schema.Session.SystemsInUse),
            SuccessMeasures = Text(row, Schema.Session.SuccessMeasures),
            Notes = Text(row, Schema.Session.Notes),
        };
    }

    public async Task<int> CountPendingClaudeDraftsAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var pending = $"rvb_source eq {Choices.Source.Value(Choices.ClaudeAssist)} and rvb_reviewstatus eq {Choices.ReviewStatus.Value(Choices.Draft)}";
        var requirements = await GetJsonAsync(
            $"rvb_requirements?$select=rvb_requirementid&$count=true&$filter=_rvb_discoverysession_value eq {sessionId} and {pending}", cancellationToken);
        var lines = await GetJsonAsync(
            $"rvb_estimatelines?$select=rvb_estimatelineid&$count=true&$filter={RequirementNavigation}/_rvb_discoverysession_value eq {sessionId} and {pending}", cancellationToken);
        return requirements["@odata.count"]!.GetValue<int>() + lines["@odata.count"]!.GetValue<int>();
    }

    public async Task<Guid> CreateRunAsync(AssistRunEntry run, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            [SessionNavigation + "@odata.bind"] = $"/rvb_discoverysessions({run.SessionId})",
            [Schema.AssistRun.Mode] = Choices.RunMode.Value(run.Mode),
            [Schema.AssistRun.Model] = run.Model,
            [Schema.AssistRun.Outcome] = Choices.RunOutcome.Value(run.Outcome),
            [Schema.AssistRun.Message] = run.Message,
            [Schema.AssistRun.RequirementsProposed] = run.RequirementsProposed,
            [Schema.AssistRun.EstimateLinesProposed] = run.EstimateLinesProposed,
        };
        return await CreateAsync("rvb_assistruns", body, cancellationToken);
    }

    public Task MarkRunFailedAsync(Guid runId, string message, CancellationToken cancellationToken = default) =>
        PatchAsync($"rvb_assistruns({runId})", new JsonObject
        {
            [Schema.AssistRun.Outcome] = Choices.RunOutcome.Value(ScopeAssistService.Failed),
            [Schema.AssistRun.Message] = message,
            [Schema.AssistRun.RequirementsProposed] = 0,
            [Schema.AssistRun.EstimateLinesProposed] = 0,
        }, cancellationToken);

    /// <summary>
    /// One $batch request with a single changeset: each requirement is created with its estimate lines
    /// in the same POST (deep insert). Dataverse runs a changeset as one transaction, and the plug-ins
    /// run inside it, so one refused row rolls back every row.
    /// </summary>
    public async Task WriteDraftsAsync(Guid sessionId, Guid runId, ScopeProposal proposal, CancellationToken cancellationToken = default)
    {
        var batch = BuildDraftBatch(http.BaseAddress!, sessionId, runId, proposal, Guid.NewGuid());
        using var request = new HttpRequestMessage(HttpMethod.Post, "$batch") { Content = batch };
        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var failure = BatchFailure(response, text);
        if (failure != null)
        {
            throw new DraftWriteException(failure);
        }
    }

    public static MultipartContent BuildDraftBatch(Uri baseAddress, Guid sessionId, Guid runId, ScopeProposal proposal, Guid boundary)
    {
        var changeset = new MultipartContent("mixed", "changeset_" + boundary.ToString("N"));
        var contentId = 1;
        foreach (var item in proposal.Requirements)
        {
            var requirement = ToJson(DraftWriter.Requirement(sessionId, runId, item));
            var lines = new JsonArray();
            foreach (var estimate in item.Estimates)
            {
                // Nested under its requirement, so Dataverse sets the requirement link itself.
                var values = DraftWriter.EstimateLine(Guid.Empty, runId, estimate);
                values.Remove(Schema.EstimateLine.Requirement);
                lines.Add(ToJson(values));
            }
            if (lines.Count > 0)
            {
                requirement[LinesOfRequirement] = lines;
            }
            var part = new StringContent(
                $"POST {new Uri(baseAddress, "rvb_requirements")} HTTP/1.1\r\nContent-Type: application/json\r\n\r\n{requirement.ToJsonString()}\r\n",
                Encoding.UTF8);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/http");
            part.Headers.Add("Content-Transfer-Encoding", "binary");
            part.Headers.Add("Content-ID", (contentId++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            changeset.Add(part);
        }
        var batch = new MultipartContent("mixed", "batch_" + boundary.ToString("N"));
        batch.Add(changeset);
        return batch;
    }

    /// <summary>A changeset that fails comes back as HTTP 200 with the failing part's status inside the body.</summary>
    public static string? BatchFailure(HttpResponseMessage response, string body)
    {
        if (!response.IsSuccessStatusCode)
        {
            return $"Dataverse returned HTTP {(int)response.StatusCode}: {Shorten(body)}";
        }
        var failedPart = System.Text.RegularExpressions.Regex.Match(body, @"HTTP/1\.1 [45]\d\d[^\r\n]*");
        if (!failedPart.Success)
        {
            return null;
        }
        var message = System.Text.RegularExpressions.Regex.Match(body, "\"message\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return message.Success ? JsonSerializer.Deserialize<string>("\"" + message.Groups[1].Value + "\"")! : failedPart.Value.Trim();
    }

    public async Task<ScopeDocumentEntry?> GetLatestScopeDocumentAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var page = await GetJsonAsync(
            "rvb_scopedocuments?$select=rvb_name,rvb_status,rvb_version,rvb_clientquestion,rvb_generatedon,rvb_totalhours" +
            $"&$filter=_rvb_discoverysession_value eq {sessionId}&$orderby=rvb_version desc&$top=1", cancellationToken);
        var row = page["value"]!.AsArray().FirstOrDefault();
        if (row == null)
        {
            return null;
        }
        return new ScopeDocumentEntry
        {
            Id = row["rvb_scopedocumentid"]!.GetValue<Guid>(),
            SessionId = sessionId,
            Name = Text(row, Schema.ScopeDocument.Name) ?? "",
            Status = Choices.ScopeStatus.Label(Int(row, Schema.ScopeDocument.Status)) ?? Choices.Draft,
            Version = Int(row, Schema.ScopeDocument.Version) ?? 1,
            ClientQuestion = Text(row, Schema.ScopeDocument.ClientQuestion),
            GeneratedOn = Date(row, Schema.ScopeDocument.GeneratedOn),
            TotalHours = Decimal(row, Schema.ScopeDocument.TotalHours),
        };
    }

    public async Task<Guid> SaveScopeDocumentAsync(ScopeDocumentEntry document, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            [Schema.ScopeDocument.Name] = document.Name,
            [Schema.ScopeDocument.Status] = Choices.ScopeStatus.Value(document.Status),
            [Schema.ScopeDocument.Version] = document.Version,
            [Schema.ScopeDocument.ClientQuestion] = document.ClientQuestion,
            [Schema.ScopeDocument.GeneratedOn] = document.GeneratedOn,
            [Schema.ScopeDocument.TotalHours] = document.TotalHours,
        };
        if (document.Id is Guid id)
        {
            await PatchAsync($"rvb_scopedocuments({id})", body, cancellationToken);
            return id;
        }
        body[SessionNavigation + "@odata.bind"] = $"/rvb_discoverysessions({document.SessionId})";
        return await CreateAsync("rvb_scopedocuments", body, cancellationToken);
    }

    public async Task<SowDocument> LoadSowAsync(Guid scopeDocumentId, CancellationToken cancellationToken = default)
    {
        var doc = await GetJsonAsync(
            $"rvb_scopedocuments({scopeDocumentId})?$select=rvb_status,rvb_version,rvb_clientquestion,rvb_generatedon,rvb_approvedon,_rvb_discoverysession_value" +
            "&$expand=rvb_ApprovedBy($select=fullname)", cancellationToken);
        var sessionId = doc["_rvb_discoverysession_value"]!.GetValue<Guid>();
        var session = await GetSessionAsync(sessionId, cancellationToken);
        var requirements = await GetJsonAsync(
            "rvb_requirements?$select=rvb_name,rvb_description,rvb_priority,rvb_fit,rvb_rationale,rvb_proposalkey,rvb_reviewstatus" +
            $"&$filter=_rvb_discoverysession_value eq {sessionId}" +
            $"&$expand={LinesOfRequirement}($select=rvb_phase,rvb_role,rvb_effortsize,rvb_hours,rvb_assumptions,rvb_reviewstatus;$orderby=rvb_name)",
            cancellationToken);
        return ToSowDocument(doc, session, requirements);
    }

    public static SowDocument ToSowDocument(JsonNode doc, DiscoverySession session, JsonNode requirements)
    {
        var result = new SowDocument
        {
            Organization = session.Organization,
            Engagement = session.Engagement,
            Status = Choices.ScopeStatus.Label(Int(doc, Schema.ScopeDocument.Status)) ?? Choices.Draft,
            Version = Int(doc, Schema.ScopeDocument.Version) ?? 1,
            ClientQuestion = Text(doc, Schema.ScopeDocument.ClientQuestion),
            GeneratedOn = Date(doc, Schema.ScopeDocument.GeneratedOn),
            ApprovedByName = Text(doc["rvb_ApprovedBy"], "fullname"),
            ApprovedOn = Date(doc, Schema.ScopeDocument.ApprovedOn),
            CurrentState = session.CurrentState,
            SuccessMeasures = session.SuccessMeasures,
        };
        foreach (var row in requirements["value"]!.AsArray())
        {
            var requirement = new SowRequirement
            {
                Key = Text(row, Schema.Requirement.ProposalKey),
                Title = Text(row, Schema.Requirement.Title) ?? "",
                Description = Text(row, Schema.Requirement.Description),
                Priority = Choices.Priority.Label(Int(row, Schema.Requirement.Priority)),
                Fit = Choices.Fit.Label(Int(row, Schema.Requirement.Fit)),
                Rationale = Text(row, Schema.Requirement.Rationale),
                ReviewStatus = Choices.ReviewStatus.Label(Int(row, Schema.Review.Status)) ?? Choices.Draft,
            };
            foreach (var line in row![LinesOfRequirement]?.AsArray() ?? [])
            {
                requirement.Lines.Add(new SowLine
                {
                    Phase = Choices.Phase.Label(Int(line, Schema.EstimateLine.Phase)) ?? "",
                    Role = Choices.Role.Label(Int(line, Schema.EstimateLine.Role)) ?? "",
                    Size = Choices.EffortSize.Label(Int(line, Schema.EstimateLine.EffortSize)) ?? "",
                    Hours = Decimal(line, Schema.EstimateLine.Hours),
                    Assumptions = Text(line, Schema.EstimateLine.Assumptions),
                    ReviewStatus = Choices.ReviewStatus.Label(Int(line, Schema.Review.Status)) ?? Choices.Draft,
                });
            }
            result.Requirements.Add(requirement);
        }
        return result;
    }

    public async Task AttachSowAsync(Guid scopeDocumentId, string fileName, string html, CancellationToken cancellationToken = default) =>
        await CreateAsync("annotations", new JsonObject
        {
            ["subject"] = "Draft statement of work",
            ["filename"] = fileName,
            ["mimetype"] = "text/html",
            ["documentbody"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(html)),
            ["objectid_rvb_scopedocument@odata.bind"] = $"/rvb_scopedocuments({scopeDocumentId})",
        }, cancellationToken);

    // ---------- HTTP helpers ----------

    private async Task<JsonNode> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GET {path} returned HTTP {(int)response.StatusCode}: {Shorten(text)}");
        }
        return JsonNode.Parse(text)!;
    }

    private async Task<Guid> CreateAsync(string entitySet, JsonObject body, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(entitySet, Json(body), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"POST {entitySet} returned HTTP {(int)response.StatusCode}: {Shorten(await response.Content.ReadAsStringAsync(cancellationToken))}");
        }
        var entityId = response.Headers.TryGetValues("OData-EntityId", out var values) ? values.First() : "";
        var start = entityId.LastIndexOf('(');
        return start >= 0 && Guid.TryParse(entityId[(start + 1)..^1], out var id)
            ? id
            : throw new HttpRequestException($"POST {entitySet} did not return the new row's id.");
    }

    private async Task PatchAsync(string path, JsonObject body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = Json(body) };
        request.Headers.Add("If-Match", "*");
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"PATCH {path} returned HTTP {(int)response.StatusCode}: {Shorten(await response.Content.ReadAsStringAsync(cancellationToken))}");
        }
    }

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static JsonObject ToJson(Dictionary<string, object?> values)
    {
        var json = new JsonObject();
        foreach (var (column, value) in values)
        {
            if (value is Guid id && Schema.LookupTargets.TryGetValue(column, out var table))
            {
                json[Navigation(column) + "@odata.bind"] = $"/{EntitySet(table)}({id})";
            }
            else
            {
                json[column] = JsonValue.Create(value);
            }
        }
        return json;
    }

    private static string Navigation(string lookupColumn) => lookupColumn switch
    {
        Schema.Requirement.Session => SessionNavigation,
        Schema.EstimateLine.Requirement => RequirementNavigation,
        Schema.Review.AssistRun => AssistRunNavigation,
        Schema.Review.ApprovedBy => "rvb_ApprovedBy",
        _ => lookupColumn,
    };

    private static string EntitySet(string table) => table switch
    {
        "systemuser" => "systemusers",
        _ => table + "s",
    };

    private static string? Text(JsonNode? row, string column) => row?[column]?.GetValue<string>();

    private static int? Int(JsonNode? row, string column) => row?[column]?.GetValue<int>();

    private static decimal? Decimal(JsonNode? row, string column) => row?[column]?.GetValue<decimal>();

    private static DateTime? Date(JsonNode? row, string column) =>
        row?[column] is JsonNode value ? DateTime.Parse(value.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal) : null;

    private static string Shorten(string text) => text.Length > 500 ? text[..500] : text;
}
