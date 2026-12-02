using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LoreTest.Utilities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Moq.Protected;

namespace LoreTest.Tests
{
    [TestClass]
    public class AzureKeyVaultAndEntraIdTests
    {
        [TestMethod]
        public void MapSecretNameToConfigKey_ReplacesDoubleDashWithColon()
        {
            Assert.AreEqual(
                "ConnectionStrings:DefaultConnection",
                AzureKeyVaultConfigurationProvider.MapSecretNameToConfigKey("ConnectionStrings--DefaultConnection"));
            Assert.AreEqual(
                "Authentication:EntraId:ClientSecret",
                AzureKeyVaultConfigurationProvider.MapSecretNameToConfigKey("Authentication--EntraId--ClientSecret"));
        }

        [TestMethod]
        public async Task AzureKeyVaultProvider_LoadsEnabledSecretsViaManagedIdentity()
        {
            var handlerMock = new Mock<HttpMessageHandler>();

            // 1. Managed Identity token endpoint
            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().StartsWith("http://127.0.0.1:42356/msi/token") &&
                        req.Headers.Contains("X-IDENTITY-HEADER")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { access_token = "kv-mi-token" }))
                });

            // 2. List secrets
            var listPayload = """
            {
              "value": [
                { "id": "https://myvault.vault.azure.net/secrets/Jwt--Secret", "attributes": { "enabled": true } },
                { "id": "https://myvault.vault.azure.net/secrets/Disabled--Secret", "attributes": { "enabled": false } }
              ]
            }
            """;
            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString() == "https://myvault.vault.azure.net/secrets?api-version=7.4" &&
                        req.Headers.Authorization != null &&
                        req.Headers.Authorization.Parameter == "kv-mi-token"),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(listPayload) });

            // 3. Get enabled secret value
            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString() == "https://myvault.vault.azure.net/secrets/Jwt--Secret?api-version=7.4"),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"value\":\"super-secret-from-kv\"}")
                });

            using var httpClient = new HttpClient(handlerMock.Object);
            var provider = new AzureKeyVaultConfigurationProvider(
                new AzureKeyVaultOptions("https://myvault.vault.azure.net"),
                httpClient,
                env => env switch
                {
                    "IDENTITY_ENDPOINT" => "http://127.0.0.1:42356/msi/token",
                    "IDENTITY_HEADER" => "mi-header-secret",
                    _ => null
                });

            await provider.LoadAsync();

            Assert.IsTrue(provider.TryGet("Jwt:Secret", out var jwtVal));
            Assert.AreEqual("super-secret-from-kv", jwtVal);
            Assert.IsFalse(provider.TryGet("Disabled:Secret", out _));
        }

        [TestMethod]
        public async Task AddOptionalEntraId_WhenDisabled_DoesNotRegisterScheme()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Authentication:EntraId:Enabled"] = "false"
                })
                .Build();

            var services = new ServiceCollection();
            services.AddAuthentication().AddOptionalEntraId(config);
            using var sp = services.BuildServiceProvider();

            var schemeProvider = sp.GetRequiredService<IAuthenticationSchemeProvider>();
            var scheme = await schemeProvider.GetSchemeAsync(EntraIdAuthenticationExtensions.SchemeName);

            Assert.IsNull(scheme);
        }

        [TestMethod]
        public async Task AddOptionalEntraId_WhenEnabled_RegistersMicrosoftScheme()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Authentication:EntraId:Enabled"] = "true",
                    ["Authentication:EntraId:TenantId"] = "tenant-guid",
                    ["Authentication:EntraId:ClientId"] = "client-guid",
                    ["Authentication:EntraId:ClientSecret"] = "secret-val",
                    ["Authentication:EntraId:DisplayName"] = "Microsoft"
                })
                .Build();

            var services = new ServiceCollection();
            services.AddAuthentication().AddOptionalEntraId(config);
            using var sp = services.BuildServiceProvider();

            var schemeProvider = sp.GetRequiredService<IAuthenticationSchemeProvider>();
            var scheme = await schemeProvider.GetSchemeAsync(EntraIdAuthenticationExtensions.SchemeName);

            Assert.IsNotNull(scheme);
            Assert.AreEqual("Microsoft", scheme.DisplayName);
        }

        [TestMethod]
        public void AddOptionalEntraId_WhenEnabledWithoutCredentials_Throws()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Authentication:EntraId:Enabled"] = "true"
                })
                .Build();

            var services = new ServiceCollection();
            bool threw = false;
            try
            {
                services.AddAuthentication().AddOptionalEntraId(config);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Assert.IsTrue(threw, "Expected missing Entra ID credentials to throw InvalidOperationException.");
        }
    }
}
