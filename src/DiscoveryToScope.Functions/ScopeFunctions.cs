using System.Net;
using System.Text.Json;
using DiscoveryToScope.Assist;
using DiscoveryToScope.Assist.Dataverse;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace DiscoveryToScope.Functions;

/// <summary>What the flows send: the session row and the Microsoft Entra object id of the person who clicked.</summary>
public sealed record SessionRequest(Guid SessionId, Guid CallerObjectId)
{
    public static SessionRequest? TryRead(string body)
    {
        try
        {
            var request = JsonSerializer.Deserialize<SessionRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return request is { SessionId: var session, CallerObjectId: var caller } && session != Guid.Empty && caller != Guid.Empty ? request : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Two HTTP endpoints, each called by one Power Automate flow from the model-driven app. Function-key
/// authorization; the key lives in a Dataverse environment variable of type Secret, backed by Azure Key Vault.
/// Every Dataverse call runs as the person who clicked (CallerObjectId), so the plug-ins guard it like any other save.
/// </summary>
public sealed class ScopeFunctions(AssistSettings settings, ILogger<ScopeFunctions> logger)
{
    [Function("ProposeScope")]
    public async Task<HttpResponseData> ProposeScope(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "propose-scope")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        var input = SessionRequest.TryRead(await request.ReadAsStringAsync() ?? "");
        if (input == null)
        {
            return await Reply(request, HttpStatusCode.BadRequest, new { message = "Send sessionId and callerObjectId as GUIDs." });
        }
        using var http = DataverseHttp.Create(settings.DataverseUrl, input.CallerObjectId);
        var service = new ScopeAssistService(new DataverseScopeStore(http), settings.CreateClient());
        var result = await service.ProposeAsync(input.SessionId, userId: null, cancellationToken);
        logger.LogInformation("Claude assist run {RunId} on session {SessionId}: {Outcome}", result.RunId, input.SessionId, result.Outcome);
        return await Reply(request, HttpStatusCode.OK, result);
    }

    [Function("GenerateSow")]
    public async Task<HttpResponseData> GenerateSow(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "generate-sow")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        var input = SessionRequest.TryRead(await request.ReadAsStringAsync() ?? "");
        if (input == null)
        {
            return await Reply(request, HttpStatusCode.BadRequest, new { message = "Send sessionId and callerObjectId as GUIDs." });
        }
        using var http = DataverseHttp.Create(settings.DataverseUrl, input.CallerObjectId);
        var result = await new ScopeDocumentService(new DataverseScopeStore(http), () => DateTime.UtcNow).GenerateAsync(input.SessionId, cancellationToken);
        logger.LogInformation("Draft SOW v{Version} on session {SessionId}: {Hours} hours", result.Version, input.SessionId, result.TotalHours);
        return await Reply(request, HttpStatusCode.OK, new { result.ScopeDocumentId, result.Version, result.TotalHours, result.Message });
    }

    private static async Task<HttpResponseData> Reply(HttpRequestData request, HttpStatusCode status, object body)
    {
        var response = request.CreateResponse();
        await response.WriteAsJsonAsync(body);
        response.StatusCode = status;
        return response;
    }
}
