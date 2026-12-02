#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace LoreTest.Utilities
{
    public record AzureKeyVaultOptions(
        string VaultUri,
        string? TenantId = null,
        string? ClientId = null,
        string? ClientSecret = null);

    /// <summary>
    /// Zero-dependency Azure Key Vault configuration provider using the Key Vault REST API (7.4).
    /// Supports Azure Container Apps / App Service Managed Identity (IDENTITY_ENDPOINT + IDENTITY_HEADER)
    /// as well as Entra ID Service Principal client credentials.
    /// Maps Key Vault secret names using '--' as the hierarchical ':' separator.
    /// </summary>
    public class AzureKeyVaultConfigurationProvider : ConfigurationProvider
    {
        private const string KeyVaultApiVersion = "7.4";
        private const string KeyVaultResource = "https://vault.azure.net";

        private readonly AzureKeyVaultOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Func<string, string?> _getEnvVar;

        public AzureKeyVaultConfigurationProvider(
            AzureKeyVaultOptions options,
            HttpClient? httpClient = null,
            Func<string, string?>? getEnvVar = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _httpClient = httpClient ?? new HttpClient();
            _getEnvVar = getEnvVar ?? Environment.GetEnvironmentVariable;
        }

        public override void Load()
        {
            LoadAsync().GetAwaiter().GetResult();
        }

        public async Task LoadAsync()
        {
            string vaultUri = _options.VaultUri.Trim().TrimEnd('/');
            string accessToken = await AcquireAccessTokenAsync();

            var loaded = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            string? nextUrl = $"{vaultUri}/secrets?api-version={KeyVaultApiVersion}";

            while (!string.IsNullOrWhiteSpace(nextUrl))
            {
                using var listReq = new HttpRequestMessage(HttpMethod.Get, nextUrl);
                listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                using var listResp = await _httpClient.SendAsync(listReq);
                listResp.EnsureSuccessStatusCode();

                string listJson = await listResp.Content.ReadAsStringAsync();
                using var listDoc = JsonDocument.Parse(listJson);

                if (listDoc.RootElement.TryGetProperty("value", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        bool enabled = true;
                        if (item.TryGetProperty("attributes", out var attrs) &&
                            attrs.TryGetProperty("enabled", out var enabledProp) &&
                            enabledProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            enabled = enabledProp.GetBoolean();
                        }

                        if (!enabled) continue;

                        string? secretId = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                        if (string.IsNullOrWhiteSpace(secretId)) continue;

                        string secretName = secretId.TrimEnd('/').Split('/')[^1];
                        string secretUrl = $"{secretId}?api-version={KeyVaultApiVersion}";

                        using var getReq = new HttpRequestMessage(HttpMethod.Get, secretUrl);
                        getReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                        using var getResp = await _httpClient.SendAsync(getReq);
                        if (!getResp.IsSuccessStatusCode) continue;

                        string secretJson = await getResp.Content.ReadAsStringAsync();
                        using var secretDoc = JsonDocument.Parse(secretJson);
                        if (secretDoc.RootElement.TryGetProperty("value", out var valProp))
                        {
                            string configKey = MapSecretNameToConfigKey(secretName);
                            loaded[configKey] = valProp.GetString();
                        }
                    }
                }

                nextUrl = listDoc.RootElement.TryGetProperty("nextLink", out var nextProp)
                    ? nextProp.GetString()
                    : null;
            }

            Data = loaded;
        }

        public static string MapSecretNameToConfigKey(string secretName) =>
            secretName.Replace("--", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);

        private async Task<string> AcquireAccessTokenAsync()
        {
            // 1. Azure Container Apps / App Service Managed Identity
            string? identityEndpoint = _getEnvVar("IDENTITY_ENDPOINT");
            string? identityHeader = _getEnvVar("IDENTITY_HEADER");
            if (!string.IsNullOrWhiteSpace(identityEndpoint) && !string.IsNullOrWhiteSpace(identityHeader))
            {
                string miUrl = $"{identityEndpoint}?api-version=2019-08-01&resource={Uri.EscapeDataString(KeyVaultResource)}";
                using var miReq = new HttpRequestMessage(HttpMethod.Get, miUrl);
                miReq.Headers.Add("X-IDENTITY-HEADER", identityHeader);

                using var miResp = await _httpClient.SendAsync(miReq);
                miResp.EnsureSuccessStatusCode();
                return ExtractAccessToken(await miResp.Content.ReadAsStringAsync());
            }

            // 2. Service Principal Client Credentials (Entra ID)
            if (!string.IsNullOrWhiteSpace(_options.TenantId) &&
                !string.IsNullOrWhiteSpace(_options.ClientId) &&
                !string.IsNullOrWhiteSpace(_options.ClientSecret))
            {
                string tokenUrl = $"https://login.microsoftonline.com/{Uri.EscapeDataString(_options.TenantId)}/oauth2/v2.0/token";
                using var spReq = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = _options.ClientId,
                        ["client_secret"] = _options.ClientSecret,
                        ["grant_type"] = "client_credentials",
                        ["scope"] = $"{KeyVaultResource}/.default"
                    })
                };

                using var spResp = await _httpClient.SendAsync(spReq);
                spResp.EnsureSuccessStatusCode();
                return ExtractAccessToken(await spResp.Content.ReadAsStringAsync());
            }

            throw new InvalidOperationException(
                "Azure Key Vault is configured (Azure:KeyVaultUri), but neither Managed Identity (IDENTITY_ENDPOINT/IDENTITY_HEADER) nor Service Principal credentials (Azure:TenantId, Azure:ClientId, Azure:ClientSecret) are available.");
        }

        private static string ExtractAccessToken(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("access_token", out var tokenProp) &&
                !string.IsNullOrWhiteSpace(tokenProp.GetString()))
            {
                return tokenProp.GetString()!;
            }
            throw new InvalidOperationException("Token response did not contain an access_token.");
        }
    }

    public sealed class AzureKeyVaultConfigurationSource(AzureKeyVaultOptions options) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) =>
            new AzureKeyVaultConfigurationProvider(options);
    }

    public static class AzureKeyVaultConfigurationExtensions
    {
        public static IConfigurationBuilder AddOptionalAzureKeyVault(this IConfigurationBuilder builder)
        {
            var preConfig = builder.Build();
            string? vaultUri = preConfig["Azure:KeyVaultUri"];
            if (string.IsNullOrWhiteSpace(vaultUri))
                return builder;

            var options = new AzureKeyVaultOptions(
                VaultUri: vaultUri,
                TenantId: preConfig["Azure:TenantId"],
                ClientId: preConfig["Azure:ClientId"],
                ClientSecret: preConfig["Azure:ClientSecret"]);

            builder.Add(new AzureKeyVaultConfigurationSource(options));
            return builder;
        }
    }
}
