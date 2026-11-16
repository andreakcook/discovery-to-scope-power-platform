using DiscoveryToScope.Assist;

namespace DiscoveryToScope.Functions;

/// <summary>
/// Function app settings. None of them is a secret: Dataverse and Foundry are both reached with the
/// Function's managed identity, so no key or password is configured anywhere.
/// </summary>
public sealed record AssistSettings(Uri DataverseUrl, string Mode, string? FoundryResource, string Model)
{
    public static AssistSettings FromEnvironment()
    {
        var url = Environment.GetEnvironmentVariable("DATAVERSE_URL");
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var dataverseUrl))
        {
            throw new InvalidOperationException("Set DATAVERSE_URL to the environment URL, for example https://yourorg.crm.dynamics.com.");
        }
        var mode = Environment.GetEnvironmentVariable("SCOPE_ASSIST_MODE");
        var settings = new AssistSettings(
            dataverseUrl,
            string.Equals(mode, "Live", StringComparison.OrdinalIgnoreCase) ? "Live" : "Fixture",
            Environment.GetEnvironmentVariable("FOUNDRY_RESOURCE"),
            Environment.GetEnvironmentVariable("FOUNDRY_MODEL") is { Length: > 0 } model ? model : FoundryClaudeClient.DefaultModel);
        if (settings.Mode == "Live" && string.IsNullOrWhiteSpace(settings.FoundryResource))
        {
            throw new InvalidOperationException("SCOPE_ASSIST_MODE is Live, so set FOUNDRY_RESOURCE to the Microsoft Foundry resource name.");
        }
        return settings;
    }

    /// <summary>Fixture mode unless the app is set to Live; fixture mode needs no Foundry resource.</summary>
    public IAssistClient CreateClient() =>
        Mode == "Live" ? FoundryClaudeClient.ForResource(FoundryResource!, Model) : new FixtureAssistClient();
}
