#nullable enable
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LoreTest.Utilities
{
    public static class EntraIdAuthenticationExtensions
    {
        public const string SchemeName = "EntraId";

        /// <summary>
        /// Registers optional Microsoft Entra ID external login alongside ASP.NET Core Identity
        /// when Authentication:EntraId:Enabled is true.
        /// </summary>
        public static AuthenticationBuilder AddOptionalEntraId(
            this AuthenticationBuilder authBuilder,
            IConfiguration configuration)
        {
            var section = configuration.GetSection("Authentication:EntraId");
            if (!section.GetValue<bool>("Enabled"))
                return authBuilder;

            string? tenantId = section["TenantId"]?.Trim();
            string? clientId = section["ClientId"]?.Trim();
            string? clientSecret = section["ClientSecret"]?.Trim();
            string displayName = section["DisplayName"]?.Trim() ?? "Microsoft";
            string callbackPath = section["CallbackPath"]?.Trim() ?? "/signin-microsoft";

            if (string.IsNullOrWhiteSpace(tenantId) ||
                string.IsNullOrWhiteSpace(clientId) ||
                string.IsNullOrWhiteSpace(clientSecret))
            {
                throw new InvalidOperationException(
                    "Authentication:EntraId:Enabled is true, but TenantId, ClientId, and ClientSecret must all be configured.");
            }

            authBuilder.AddOAuth(SchemeName, displayName, options =>
            {
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                options.CallbackPath = new PathString(callbackPath);
                options.AuthorizationEndpoint = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenantId)}/oauth2/v2.0/authorize";
                options.TokenEndpoint = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenantId)}/oauth2/v2.0/token";
                options.UserInformationEndpoint = "https://graph.microsoft.com/oidc/userinfo";

                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("email");

                options.SaveTokens = true;
                options.UsePkce = true;

                options.ClaimActions.MapJsonKey(ClaimTypes.NameIdentifier, "sub");
                options.ClaimActions.MapJsonKey(ClaimTypes.Name, "name");
                options.ClaimActions.MapJsonKey(ClaimTypes.Email, "email");
                options.ClaimActions.MapJsonKey(ClaimTypes.GivenName, "given_name");
                options.ClaimActions.MapJsonKey(ClaimTypes.Surname, "family_name");

                options.Events = new OAuthEvents
                {
                    OnCreatingTicket = async context =>
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, context.Options.UserInformationEndpoint);
                        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);

                        using var response = await context.Backchannel.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            context.HttpContext.RequestAborted);
                        response.EnsureSuccessStatusCode();

                        using var user = JsonDocument.Parse(await response.Content.ReadAsStringAsync(context.HttpContext.RequestAborted));
                        context.RunClaimActions(user.RootElement);
                    }
                };
            });

            return authBuilder;
        }
    }
}
