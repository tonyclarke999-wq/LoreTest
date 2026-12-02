#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LoreTest.Data;

namespace LoreTest.Utilities
{
    public class AzureDevOpsIntegrationService(HttpClient httpClient) : IIssueTrackerService
    {
        private const string ApiVersion = "7.1";
        private const string AzureDevOpsOAuthScope = "499b84ac-1321-427f-aa17-267ca6975798/.default";

        private static readonly ConcurrentDictionary<string, (string AccessToken, DateTimeOffset ExpiresAt)> _tokenCache = new();
        private static readonly SemaphoreSlim _tokenLock = new(1, 1);

        private readonly HttpClient _httpClient = httpClient;

        public IssueTrackerType TrackerType => IssueTrackerType.AzureDevOps;

        public bool IsConfigured(AppSettings? settings) => settings?.IsAzureDevOpsConfigured() ?? false;

        public string? BuildWebUrl(string reference, AppSettings? settings, string? projectOverride = null)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;

            if (Uri.TryCreate(reference.Trim(), UriKind.Absolute, out _))
                return reference.Trim();

            var orgUrl = settings?.AzureDevOpsOrganizationUrl?.Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(orgUrl))
                return null;

            var (project, workItemId) = ParseReference(reference, settings, projectOverride);
            if (!workItemId.HasValue)
                return string.IsNullOrWhiteSpace(project) ? orgUrl : $"{orgUrl}/{Uri.EscapeDataString(project)}";

            return string.IsNullOrWhiteSpace(project)
                ? $"{orgUrl}/_workitems/edit/{workItemId.Value}"
                : $"{orgUrl}/{Uri.EscapeDataString(project)}/_workitems/edit/{workItemId.Value}";
        }

        public static (string? Project, int? WorkItemId) ParseReference(
            string? reference,
            AppSettings? settings,
            string? projectOverride = null)
        {
            string? defaultProject = !string.IsNullOrWhiteSpace(projectOverride)
                ? projectOverride.Trim()
                : settings?.AzureDevOpsDefaultProject?.Trim();

            if (string.IsNullOrWhiteSpace(reference))
                return (defaultProject, null);

            string trimmed = reference.Trim();

            // Full URL: https://dev.azure.com/{org}/{project}/_workitems/edit/{id}
            // or https://{org}.visualstudio.com/{project}/_workitems/edit/{id}
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                var segments = uri.Segments
                    .Select(s => Uri.UnescapeDataString(s.Trim('/')))
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();

                int? id = null;
                for (int i = segments.Count - 1; i >= 0; i--)
                {
                    if (int.TryParse(segments[i], out int parsedId))
                    {
                        id = parsedId;
                        break;
                    }
                }

                string? urlProject = null;
                int witIndex = segments.FindIndex(s => s.Equals("_workitems", StringComparison.OrdinalIgnoreCase));
                if (witIndex > 0)
                {
                    urlProject = segments[witIndex - 1];
                }

                return (urlProject ?? defaultProject, id);
            }

            // Numeric ID with optional leading '#'
            string withoutHash = trimmed.TrimStart('#');
            if (int.TryParse(withoutHash, out int directId))
            {
                return (defaultProject, directId);
            }

            // "ProjectName/123" or "ProjectName#123"
            var slashMatch = Regex.Match(trimmed, @"^([^/#]+)[/#](\d+)$");
            if (slashMatch.Success && int.TryParse(slashMatch.Groups[2].Value, out int combinedId))
            {
                return (slashMatch.Groups[1].Value.Trim(), combinedId);
            }

            // Otherwise treat as a project name with no parent work item ID
            return (trimmed, null);
        }

        public async Task<(bool Success, string Message)> TestConnectionAsync(AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            if (string.IsNullOrWhiteSpace(settings.AzureDevOpsOrganizationUrl))
                return (false, "Azure DevOps Organization URL is required.");

            try
            {
                string orgUrl = settings.AzureDevOpsOrganizationUrl.Trim().TrimEnd('/');
                string url = !string.IsNullOrWhiteSpace(settings.AzureDevOpsDefaultProject)
                    ? $"{orgUrl}/_apis/projects/{Uri.EscapeDataString(settings.AzureDevOpsDefaultProject.Trim())}?api-version={ApiVersion}"
                    : $"{orgUrl}/_apis/projects?$top=1&api-version={ApiVersion}";

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                await ApplyAuthHeaderAsync(request, settings);

                var response = await _httpClient.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    return (true, "Successfully connected to Azure DevOps.");
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                {
                    return (false, $"Authentication failed ({(int)response.StatusCode}). Check your PAT/OAuth credentials and Work Items permissions.");
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return (false, "Organization or default project not found (404). Check the Organization URL and Default Project name.");
                }

                return (false, $"Azure DevOps returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
            }
            catch (Exception ex)
            {
                return (false, $"Connection failed: {ex.Message}");
            }
        }

        public async Task<ExternalWorkItemDetails?> FetchWorkItemDetailsAsync(
            string reference,
            AppSettings settings,
            string? projectOverride = null)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;

            ArgumentNullException.ThrowIfNull(settings);

            if (string.IsNullOrWhiteSpace(settings.AzureDevOpsOrganizationUrl))
                throw new ArgumentException("Azure DevOps Organization URL must be configured in Admin Settings.");

            var (project, workItemId) = ParseReference(reference, settings, projectOverride);
            if (!workItemId.HasValue)
                throw new ArgumentException($"Could not parse a numeric Azure DevOps work item ID from '{reference}'.");

            string orgUrl = settings.AzureDevOpsOrganizationUrl.Trim().TrimEnd('/');
            string apiUrl = !string.IsNullOrWhiteSpace(project)
                ? $"{orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workitems/{workItemId.Value}?api-version={ApiVersion}"
                : $"{orgUrl}/_apis/wit/workitems/{workItemId.Value}?api-version={ApiVersion}";

            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            await ApplyAuthHeaderAsync(request, settings);

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception($"Azure DevOps work item #{workItemId.Value} not found.");
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new Exception("Authentication failed. Please check your Azure DevOps credentials in Admin Settings.");
                throw new Exception($"Failed to fetch Azure DevOps work item. Status code: {response.StatusCode}");
            }

            var content = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;

            if (!root.TryGetProperty("fields", out var fields))
                return null;

            string title = GetStringField(fields, "System.Title");
            string reproSteps = GetStringField(fields, "Microsoft.VSTS.TCM.ReproSteps");
            string description = !string.IsNullOrWhiteSpace(reproSteps)
                ? reproSteps
                : GetStringField(fields, "System.Description");

            string teamProject = GetStringField(fields, "System.TeamProject");
            if (string.IsNullOrWhiteSpace(teamProject))
                teamProject = project ?? "";

            string stateStr = GetStringField(fields, "System.State");
            BugStatus? mappedStatus = MapAdoStateToBugStatus(stateStr);

            BugPriority? mappedPriority = null;
            if (fields.TryGetProperty("Microsoft.VSTS.Common.Priority", out var prioProp) && prioProp.ValueKind == JsonValueKind.Number && prioProp.TryGetInt32(out int adoPrio))
            {
                mappedPriority = MapAdoPriorityToBugPriority(adoPrio);
            }

            string severityStr = GetStringField(fields, "Microsoft.VSTS.Common.Severity");
            BugSeverity? mappedSeverity = MapAdoSeverityToBugSeverity(severityStr);

            string? webUrl = null;
            if (root.TryGetProperty("_links", out var links) &&
                links.TryGetProperty("html", out var htmlLink) &&
                htmlLink.TryGetProperty("href", out var hrefProp))
            {
                webUrl = hrefProp.GetString();
            }
            webUrl ??= BuildWebUrl(workItemId.Value.ToString(), settings, teamProject);

            return new ExternalWorkItemDetails(
                Reference: workItemId.Value.ToString(),
                Title: title,
                Description: description,
                Status: mappedStatus,
                Priority: mappedPriority,
                Severity: mappedSeverity,
                WebUrl: webUrl,
                Project: string.IsNullOrWhiteSpace(teamProject) ? null : teamProject);
        }

        public virtual async Task<ExternalSyncResult> CreateBugAsync(
            Bug bug,
            string targetProjectOrParentReference,
            AppSettings settings,
            string? projectOverride = null,
            string? workItemTypeOverride = null)
        {
            ArgumentNullException.ThrowIfNull(bug);
            ArgumentNullException.ThrowIfNull(settings);

            if (string.IsNullOrWhiteSpace(settings.AzureDevOpsOrganizationUrl))
                throw new ArgumentException("Azure DevOps Organization URL must be configured in Admin Settings.");

            var (project, parentWorkItemId) = ParseReference(targetProjectOrParentReference, settings, projectOverride);
            if (string.IsNullOrWhiteSpace(project))
                throw new ArgumentException("An Azure DevOps Project name is required (configure a Default Project in Admin Settings or specify it on the Project/Bug).");

            string workItemType = !string.IsNullOrWhiteSpace(workItemTypeOverride)
                ? workItemTypeOverride.Trim()
                : (!string.IsNullOrWhiteSpace(settings.AzureDevOpsDefaultWorkItemType)
                    ? settings.AzureDevOpsDefaultWorkItemType.Trim()
                    : "Bug");

            string orgUrl = settings.AzureDevOpsOrganizationUrl.Trim().TrimEnd('/');
            string apiUrl = $"{orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workitems/${Uri.EscapeDataString(workItemType)}?api-version={ApiVersion}";

            bool isBugType = workItemType.Equals("Bug", StringComparison.OrdinalIgnoreCase);
            string formattedBody = FormatBugBodyHtml(bug);

            var fullOps = BuildCreatePatchOperations(bug, formattedBody, isBugType, orgUrl, parentWorkItemId, includeExtendedFields: true);
            var (response, content) = await SendJsonPatchAsync(HttpMethod.Post, apiUrl, fullOps, settings);

            string? warning = null;
            if (!response.IsSuccessStatusCode && response.StatusCode == HttpStatusCode.BadRequest)
            {
                // Fallback for custom or Basic templates that may not support Severity/ReproSteps
                var minimalOps = BuildCreatePatchOperations(bug, formattedBody, isBugType: false, orgUrl, parentWorkItemId, includeExtendedFields: false);
                var retry = await SendJsonPatchAsync(HttpMethod.Post, apiUrl, minimalOps, settings);
                if (retry.Response.IsSuccessStatusCode)
                {
                    response = retry.Response;
                    content = retry.Content;
                    warning = "Work item created with core fields only (some Bug-specific fields were not accepted by the Azure DevOps process template).";
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception($"Failed to create Azure DevOps work item. Status code: {response.StatusCode}. Response: {content}");
            }

            using var doc = JsonDocument.Parse(content);
            if (!doc.RootElement.TryGetProperty("id", out var idProp))
                throw new Exception("Azure DevOps work item was created, but no ID was returned.");

            string newId = idProp.GetInt32().ToString();
            string? webUrl = null;
            if (doc.RootElement.TryGetProperty("_links", out var links) &&
                links.TryGetProperty("html", out var htmlLink) &&
                htmlLink.TryGetProperty("href", out var hrefProp))
            {
                webUrl = hrefProp.GetString();
            }
            webUrl ??= BuildWebUrl(newId, settings, project);

            return new ExternalSyncResult(
                Success: true,
                Reference: newId,
                WebUrl: webUrl,
                Warning: warning,
                Project: project);
        }

        public virtual async Task<ExternalSyncResult> UpdateBugAsync(
            Bug bug,
            string existingReference,
            AppSettings settings,
            string? projectOverride = null)
        {
            ArgumentNullException.ThrowIfNull(bug);
            ArgumentNullException.ThrowIfNull(settings);

            if (string.IsNullOrWhiteSpace(settings.AzureDevOpsOrganizationUrl))
                throw new ArgumentException("Azure DevOps Organization URL must be configured in Admin Settings.");

            var (project, workItemId) = ParseReference(existingReference, settings, projectOverride ?? bug.AzureDevOpsProject);
            if (!workItemId.HasValue)
                throw new ArgumentException($"Could not parse a numeric Azure DevOps work item ID from '{existingReference}'.");

            string orgUrl = settings.AzureDevOpsOrganizationUrl.Trim().TrimEnd('/');
            string apiUrl = !string.IsNullOrWhiteSpace(project)
                ? $"{orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workitems/{workItemId.Value}?api-version={ApiVersion}"
                : $"{orgUrl}/_apis/wit/workitems/{workItemId.Value}?api-version={ApiVersion}";

            string formattedBody = FormatBugBodyHtml(bug);
            string mappedState = MapBugStatusToAdoState(bug.Status);

            // Attempt full update including State, Priority, Severity, ReproSteps
            var fullOps = BuildUpdatePatchOperations(bug, formattedBody, mappedState, includeState: true, includeExtendedFields: true);
            var (response, content) = await SendJsonPatchAsync(HttpMethod.Patch, apiUrl, fullOps, settings);

            string? warning = null;
            if (!response.IsSuccessStatusCode && response.StatusCode == HttpStatusCode.BadRequest)
            {
                // Graceful fallback 1: retry without State (in case process template uses different workflow states)
                var withoutStateOps = BuildUpdatePatchOperations(bug, formattedBody, mappedState, includeState: false, includeExtendedFields: true);
                var retry1 = await SendJsonPatchAsync(HttpMethod.Patch, apiUrl, withoutStateOps, settings);
                if (retry1.Response.IsSuccessStatusCode)
                {
                    response = retry1.Response;
                    content = retry1.Content;
                    warning = $"Fields updated, but Status ('{bug.Status}' -> '{mappedState}') was not accepted by the Azure DevOps workflow.";
                }
                else if (retry1.Response.StatusCode == HttpStatusCode.BadRequest)
                {
                    // Graceful fallback 2: minimal Title + Description only
                    var minimalOps = BuildUpdatePatchOperations(bug, formattedBody, mappedState, includeState: false, includeExtendedFields: false);
                    var retry2 = await SendJsonPatchAsync(HttpMethod.Patch, apiUrl, minimalOps, settings);
                    if (retry2.Response.IsSuccessStatusCode)
                    {
                        response = retry2.Response;
                        content = retry2.Content;
                        warning = "Title and Description updated, but Status/Severity fields were skipped due to Azure DevOps template constraints.";
                    }
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception($"Failed to update Azure DevOps work item #{workItemId.Value}. Status code: {response.StatusCode}. Response: {content}");
            }

            string? webUrl = BuildWebUrl(workItemId.Value.ToString(), settings, project);
            return new ExternalSyncResult(
                Success: true,
                Reference: workItemId.Value.ToString(),
                WebUrl: webUrl,
                Warning: warning,
                Project: project);
        }

        private async Task<(HttpResponseMessage Response, string Content)> SendJsonPatchAsync(
            HttpMethod method,
            string url,
            List<object> patchOperations,
            AppSettings settings)
        {
            using var request = new HttpRequestMessage(method, url)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(patchOperations),
                    Encoding.UTF8,
                    "application/json-patch+json")
            };

            await ApplyAuthHeaderAsync(request, settings);
            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            return (response, content);
        }

        private async Task ApplyAuthHeaderAsync(HttpRequestMessage request, AppSettings settings)
        {
            if (settings.AzureDevOpsAuthType == AzureDevOpsAuthType.OAuth)
            {
                string bearerToken = await GetOAuthAccessTokenAsync(settings);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }
            else
            {
                string pat = settings.AzureDevOpsPat?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(pat))
                    throw new ArgumentException("Azure DevOps PAT must be configured in Admin Settings.");

                var bytes = Encoding.UTF8.GetBytes($":{pat}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
            }
        }

        private async Task<string> GetOAuthAccessTokenAsync(AppSettings settings)
        {
            string tenantId = settings.AzureDevOpsTenantId?.Trim() ?? "";
            string clientId = settings.AzureDevOpsClientId?.Trim() ?? "";
            string clientSecret = settings.AzureDevOpsClientSecret?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
                throw new ArgumentException("Azure DevOps OAuth requires Tenant ID, Client ID, and Client Secret in Admin Settings.");

            string cacheKey = $"{tenantId}:{clientId}";
            if (_tokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(60))
            {
                return cached.AccessToken;
            }

            await _tokenLock.WaitAsync();
            try
            {
                if (_tokenCache.TryGetValue(cacheKey, out cached) && cached.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(60))
                {
                    return cached.AccessToken;
                }

                string tokenEndpoint = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenantId)}/oauth2/v2.0/token";
                using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = clientId,
                        ["client_secret"] = clientSecret,
                        ["grant_type"] = "client_credentials",
                        ["scope"] = AzureDevOpsOAuthScope
                    })
                };

                var response = await _httpClient.SendAsync(tokenRequest);
                var body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    throw new Exception($"Failed to acquire Entra ID OAuth token. Status: {response.StatusCode}.");
                }

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("access_token", out var tokenProp))
                    throw new Exception("Entra ID OAuth response did not contain an access_token.");

                string accessToken = tokenProp.GetString() ?? "";
                int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt32(out int secs)
                    ? secs
                    : 3600;

                _tokenCache[cacheKey] = (accessToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn));
                return accessToken;
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        private static List<object> BuildCreatePatchOperations(
            Bug bug,
            string formattedBody,
            bool isBugType,
            string orgUrl,
            int? parentWorkItemId,
            bool includeExtendedFields)
        {
            var ops = new List<object>
            {
                new { op = "add", path = "/fields/System.Title", value = bug.Title },
                new
                {
                    op = "add",
                    path = isBugType ? "/fields/Microsoft.VSTS.TCM.ReproSteps" : "/fields/System.Description",
                    value = formattedBody
                }
            };

            if (includeExtendedFields)
            {
                ops.Add(new { op = "add", path = "/fields/Microsoft.VSTS.Common.Priority", value = MapBugPriorityToAdoPriority(bug.Priority) });
                if (isBugType)
                {
                    ops.Add(new { op = "add", path = "/fields/Microsoft.VSTS.Common.Severity", value = MapBugSeverityToAdoSeverity(bug.Severity) });
                }
            }

            if (parentWorkItemId.HasValue)
            {
                ops.Add(new
                {
                    op = "add",
                    path = "/relations/-",
                    value = new
                    {
                        rel = "System.LinkTypes.Related",
                        url = $"{orgUrl}/_apis/wit/workItems/{parentWorkItemId.Value}"
                    }
                });
            }

            return ops;
        }

        private static List<object> BuildUpdatePatchOperations(
            Bug bug,
            string formattedBody,
            string mappedState,
            bool includeState,
            bool includeExtendedFields)
        {
            var ops = new List<object>
            {
                new { op = "add", path = "/fields/System.Title", value = bug.Title },
                new { op = "add", path = "/fields/Microsoft.VSTS.TCM.ReproSteps", value = formattedBody }
            };

            if (!includeExtendedFields)
            {
                ops.Add(new { op = "add", path = "/fields/System.Description", value = formattedBody });
            }
            else
            {
                ops.Add(new { op = "add", path = "/fields/Microsoft.VSTS.Common.Priority", value = MapBugPriorityToAdoPriority(bug.Priority) });
                ops.Add(new { op = "add", path = "/fields/Microsoft.VSTS.Common.Severity", value = MapBugSeverityToAdoSeverity(bug.Severity) });
            }

            if (includeState)
            {
                ops.Add(new { op = "add", path = "/fields/System.State", value = mappedState });
            }

            return ops;
        }

        private static string FormatBugBodyHtml(Bug bug)
        {
            var sb = new StringBuilder();
            sb.Append((bug.Description ?? "").Replace("\r\n", "<br>").Replace("\n", "<br>"));

            if (!string.IsNullOrWhiteSpace(bug.ExpectedResult))
            {
                sb.Append("<br><br><strong>Expected Result:</strong><br>");
                sb.Append(bug.ExpectedResult.Replace("\r\n", "<br>").Replace("\n", "<br>"));
            }

            if (!string.IsNullOrWhiteSpace(bug.ActualResult))
            {
                sb.Append("<br><br><strong>Actual Result:</strong><br>");
                sb.Append(bug.ActualResult.Replace("\r\n", "<br>").Replace("\n", "<br>"));
            }

            if (!string.IsNullOrWhiteSpace(bug.Resolution))
            {
                sb.Append("<br><br><strong>Resolution Notes:</strong><br>");
                sb.Append(bug.Resolution.Replace("\r\n", "<br>").Replace("\n", "<br>"));
            }

            return sb.ToString();
        }

        private static string GetStringField(JsonElement fields, string fieldName) =>
            fields.TryGetProperty(fieldName, out var prop) && prop.ValueKind == JsonValueKind.String
                ? prop.GetString() ?? ""
                : "";

        public static string MapBugStatusToAdoState(BugStatus status) => status switch
        {
            BugStatus.Open => "New",
            BugStatus.InProgress => "Active",
            BugStatus.Resolved => "Resolved",
            BugStatus.Closed => "Closed",
            BugStatus.Reopened => "Active",
            _ => "New"
        };

        public static BugStatus? MapAdoStateToBugStatus(string? adoState)
        {
            if (string.IsNullOrWhiteSpace(adoState))
                return null;

            return adoState.Trim().ToLowerInvariant() switch
            {
                "new" or "to do" or "proposed" => BugStatus.Open,
                "active" or "doing" or "committed" or "in progress" or "approved" => BugStatus.InProgress,
                "resolved" => BugStatus.Resolved,
                "closed" or "done" or "removed" => BugStatus.Closed,
                _ => null
            };
        }

        public static int MapBugPriorityToAdoPriority(BugPriority priority) => priority switch
        {
            BugPriority.High => 1,
            BugPriority.Medium => 2,
            BugPriority.Low => 3,
            _ => 2
        };

        public static BugPriority MapAdoPriorityToBugPriority(int adoPriority) => adoPriority switch
        {
            <= 1 => BugPriority.High,
            2 or 3 => BugPriority.Medium,
            _ => BugPriority.Low
        };

        public static string MapBugSeverityToAdoSeverity(BugSeverity severity) => severity switch
        {
            BugSeverity.Critical => "1 - Critical",
            BugSeverity.Major => "2 - High",
            BugSeverity.Minor => "3 - Medium",
            BugSeverity.Cosmetic => "4 - Low",
            _ => "3 - Medium"
        };

        public static BugSeverity? MapAdoSeverityToBugSeverity(string? adoSeverity)
        {
            if (string.IsNullOrWhiteSpace(adoSeverity))
                return null;

            string lower = adoSeverity.Trim().ToLowerInvariant();
            if (lower.Contains("critical") || lower.StartsWith('1')) return BugSeverity.Critical;
            if (lower.Contains("high") || lower.StartsWith('2')) return BugSeverity.Major;
            if (lower.Contains("medium") || lower.StartsWith('3')) return BugSeverity.Minor;
            if (lower.Contains("low") || lower.StartsWith('4')) return BugSeverity.Cosmetic;
            return null;
        }
    }
}
