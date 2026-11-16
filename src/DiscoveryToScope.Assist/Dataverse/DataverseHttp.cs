using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;

namespace DiscoveryToScope.Assist.Dataverse;

/// <summary>
/// Builds the HttpClient DataverseScopeStore uses: the environment's Web API address, a Microsoft
/// Entra token for the Function's managed identity (an application user in Dataverse), and the
/// CallerObjectId header so each request runs as the person who clicked.
/// </summary>
public static class DataverseHttp
{
    public static HttpClient Create(Uri environmentUrl, Guid callerObjectId, TokenCredential? credential = null, HttpMessageHandler? inner = null)
    {
        var handler = new BearerTokenHandler(credential ?? new DefaultAzureCredential(), environmentUrl)
        {
            InnerHandler = inner ?? new HttpClientHandler(),
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri(environmentUrl, DataverseScopeStore.ApiPath) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        client.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
        client.DefaultRequestHeaders.Add("OData-Version", "4.0");
        client.DefaultRequestHeaders.Add("CallerObjectId", callerObjectId.ToString());
        return client;
    }

    private sealed class BearerTokenHandler(TokenCredential credential, Uri environmentUrl) : DelegatingHandler
    {
        private readonly string[] scopes = [new Uri(environmentUrl, "/.default").ToString()];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext(scopes), cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
