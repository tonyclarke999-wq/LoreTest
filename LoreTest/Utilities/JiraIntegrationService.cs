#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LoreTest.Data;

namespace LoreTest.Utilities
{
    public class JiraIntegrationService(HttpClient httpClient) : IIssueTrackerService
    {
        private readonly HttpClient _httpClient = httpClient;

        public IssueTrackerType TrackerType => IssueTrackerType.Jira;

        public bool IsConfigured(AppSettings? settings) => settings?.IsJiraConfigured() ?? false;

        public string? BuildWebUrl(string reference, AppSettings? settings, string? projectOverride = null)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;

            string trimmed = reference.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out _))
                return trimmed;

            string? baseUrl = settings?.JiraBaseUrl?.Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl))
                return null;

            return $"{baseUrl}/browse/{trimmed}";
        }

        public async Task<(bool Success, string Message)> TestConnectionAsync(AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            string token = settings.JiraApiToken ?? "";
            string baseUrl = settings.JiraBaseUrl ?? "";
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(baseUrl))
                return (false, "Jira Base URL and API Token are required.");

            try
            {
                string apiUrl = $"{baseUrl.Trim().TrimEnd('/')}/rest/api/2/myself";
                using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                ApplyAuthHeader(request, settings);

                var response = await _httpClient.SendAsync(request);
                if (response.IsSuccessStatusCode)
                    return (true, "Successfully connected to Jira.");

                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    return (false, $"Authentication failed ({(int)response.StatusCode}). Check your Jira email and API token.");

                return (false, $"Jira returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
            }
            catch (Exception ex)
            {
                return (false, $"Connection failed: {ex.Message}");
            }
        }

        public async Task<(string Title, string Description)?> FetchIssueDetailsAsync(string jiraReference, AppSettings settings)
        {
            var details = await FetchWorkItemDetailsAsync(jiraReference, settings);
            if (details == null)
                return null;

            return (details.Title, details.Description);
        }

        public async Task<ExternalWorkItemDetails?> FetchWorkItemDetailsAsync(
            string reference,
            AppSettings settings,
            string? projectOverride = null)
        {
            if (string.IsNullOrWhiteSpace(reference))
                return null;

            string token = settings?.JiraApiToken ?? "";
            string baseUrl = settings?.JiraBaseUrl ?? "";

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(baseUrl))
                throw new ArgumentException("Jira API Token and Base URL must be configured in Admin Settings.");

            string issueKey = ExtractIssueKey(reference);
            baseUrl = baseUrl.Trim().TrimEnd('/');
            string apiUrl = $"{baseUrl}/rest/api/2/issue/{issueKey}";

            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            ApplyAuthHeader(request, settings!);

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception("Jira issue not found.");
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new Exception("Authentication failed. Please check the Jira API token in Settings.");
                throw new Exception($"Failed to fetch Jira details. Status code: {response.StatusCode}");
            }

            var content = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;

            if (root.TryGetProperty("fields", out var fields))
            {
                string title = fields.TryGetProperty("summary", out var summaryProp) ? summaryProp.GetString() ?? "" : "";
                string description = "";
                if (fields.TryGetProperty("description", out var descProp) && descProp.ValueKind == JsonValueKind.String)
                {
                    description = descProp.GetString() ?? "";
                    description = description.Replace("\r\n", "<br>").Replace("\n", "<br>");
                }

                BugStatus? status = null;
                if (fields.TryGetProperty("status", out var statusProp) &&
                    statusProp.TryGetProperty("name", out var statusNameProp))
                {
                    status = MapJiraStatusToBugStatus(statusNameProp.GetString());
                }

                BugPriority? priority = null;
                if (fields.TryGetProperty("priority", out var prioProp) &&
                    prioProp.TryGetProperty("name", out var prioNameProp))
                {
                    priority = MapJiraPriorityToBugPriority(prioNameProp.GetString());
                }

                string? projectKey = null;
                if (fields.TryGetProperty("project", out var projectProp) &&
                    projectProp.TryGetProperty("key", out var keyProp))
                {
                    projectKey = keyProp.GetString();
                }

                return new ExternalWorkItemDetails(
                    Reference: issueKey,
                    Title: title,
                    Description: description,
                    Status: status,
                    Priority: priority,
                    Severity: null,
                    WebUrl: BuildWebUrl(issueKey, settings),
                    Project: projectKey);
            }

            return null;
        }

        public virtual async Task<string> CreateBugAsync(Bug bug, string targetProjectOrIssue, AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            string token = settings.JiraApiToken ?? "";
            string baseUrl = settings.JiraBaseUrl ?? "";

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(baseUrl))
                throw new ArgumentException("Jira API Token and Base URL must be configured in Admin Settings.");

            string target = ExtractIssueKey(targetProjectOrIssue);

            string projectKey = "";
            string parentKey = "";

            if (target.Contains('-'))
            {
                parentKey = target;
                try
                {
                    var (_, _, parentProjectKey) = await FetchIssueDetailsInternalAsync(parentKey, settings);
                    projectKey = parentProjectKey;
                }
                catch (Exception ex)
                {
                    var hyphenIndex = parentKey.IndexOf('-');
                    if (hyphenIndex > 0)
                    {
                        projectKey = parentKey[..hyphenIndex];
                    }
                    else
                    {
                        throw new Exception($"Could not determine Jira project space from issue key '{parentKey}'. Error: {ex.Message}");
                    }
                }
            }
            else
            {
                projectKey = target;
            }

            baseUrl = baseUrl.Trim().TrimEnd('/');
            string apiUrl = $"{baseUrl}/rest/api/2/issue";

            var payload = new
            {
                fields = new
                {
                    project = new { key = projectKey },
                    summary = bug.Title,
                    description = bug.Description,
                    issuetype = new { name = "Bug" }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            ApplyAuthHeader(request, settings);

            var response = await _httpClient.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new Exception($"Failed to create Jira bug. Status code: {response.StatusCode}. Response: {content}");
            }

            using var doc = JsonDocument.Parse(content);
            if (!doc.RootElement.TryGetProperty("key", out var keyProp))
            {
                throw new Exception("Jira issue was created, but no key was returned.");
            }

            string newIssueKey = keyProp.GetString() ?? "";

            if (!string.IsNullOrWhiteSpace(parentKey))
            {
                try
                {
                    string linkUrl = $"{baseUrl}/rest/api/2/issueLink";
                    var linkPayload = new
                    {
                        type = new { name = "Relates" },
                        inwardIssue = new { key = parentKey },
                        outwardIssue = new { key = newIssueKey }
                    };

                    using var linkRequest = new HttpRequestMessage(HttpMethod.Post, linkUrl)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(linkPayload), Encoding.UTF8, "application/json")
                    };
                    ApplyAuthHeader(linkRequest, settings);

                    await _httpClient.SendAsync(linkRequest);
                }
                catch
                {
                    // Ignore issue linking errors to prevent failing the entire bug creation process
                }
            }

            return newIssueKey;
        }

        async Task<ExternalSyncResult> IIssueTrackerService.CreateBugAsync(
            Bug bug,
            string targetProjectOrParentReference,
            AppSettings settings,
            string? projectOverride,
            string? workItemTypeOverride)
        {
            string key = await CreateBugAsync(bug, targetProjectOrParentReference, settings);
            return new ExternalSyncResult(
                Success: true,
                Reference: key,
                WebUrl: BuildWebUrl(key, settings));
        }

        public virtual async Task<ExternalSyncResult> UpdateBugAsync(
            Bug bug,
            string existingReference,
            AppSettings settings,
            string? projectOverride = null)
        {
            ArgumentNullException.ThrowIfNull(bug);
            ArgumentNullException.ThrowIfNull(settings);

            string token = settings.JiraApiToken ?? "";
            string baseUrl = settings.JiraBaseUrl ?? "";

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(baseUrl))
                throw new ArgumentException("Jira API Token and Base URL must be configured in Admin Settings.");

            string issueKey = ExtractIssueKey(existingReference);
            baseUrl = baseUrl.Trim().TrimEnd('/');
            string apiUrl = $"{baseUrl}/rest/api/2/issue/{issueKey}";

            string descriptionText = BuildJiraDescription(bug);
            var warnings = new List<string>();

            var fullPayload = new
            {
                fields = new
                {
                    summary = bug.Title,
                    description = descriptionText,
                    priority = new { name = MapBugPriorityToJiraPriority(bug.Priority) }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Put, apiUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(fullPayload), Encoding.UTF8, "application/json")
            };
            ApplyAuthHeader(request, settings);

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode && response.StatusCode == HttpStatusCode.BadRequest)
            {
                // Graceful fallback: retry without priority in case the Jira project uses custom priority names
                var minimalPayload = new
                {
                    fields = new
                    {
                        summary = bug.Title,
                        description = descriptionText
                    }
                };
                using var retryRequest = new HttpRequestMessage(HttpMethod.Put, apiUrl)
                {
                    Content = new StringContent(JsonSerializer.Serialize(minimalPayload), Encoding.UTF8, "application/json")
                };
                ApplyAuthHeader(retryRequest, settings);
                response = await _httpClient.SendAsync(retryRequest);
                if (response.IsSuccessStatusCode)
                {
                    warnings.Add("Priority was skipped because the Jira project uses custom priority values.");
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                throw new Exception($"Failed to update Jira issue '{issueKey}'. Status code: {response.StatusCode}. Response: {errorContent}");
            }

            // Best-effort status transition
            var transitionWarning = await TryTransitionJiraStatusAsync(baseUrl, issueKey, bug.Status, settings);
            if (!string.IsNullOrWhiteSpace(transitionWarning))
            {
                warnings.Add(transitionWarning);
            }

            return new ExternalSyncResult(
                Success: true,
                Reference: issueKey,
                WebUrl: BuildWebUrl(issueKey, settings),
                Warning: warnings.Count > 0 ? string.Join(" ", warnings) : null);
        }

        private async Task<string?> TryTransitionJiraStatusAsync(
            string baseUrl,
            string issueKey,
            BugStatus desiredStatus,
            AppSettings settings)
        {
            try
            {
                string transitionsUrl = $"{baseUrl}/rest/api/2/issue/{issueKey}/transitions";
                using var getReq = new HttpRequestMessage(HttpMethod.Get, transitionsUrl);
                ApplyAuthHeader(getReq, settings);

                var getResp = await _httpClient.SendAsync(getReq);
                if (!getResp.IsSuccessStatusCode)
                    return $"Fields updated, but could not query Jira transitions for status '{desiredStatus}'.";

                var body = await getResp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("transitions", out var transitions) || transitions.ValueKind != JsonValueKind.Array)
                    return null;

                var candidateNames = GetJiraStatusCandidates(desiredStatus);
                string? matchingTransitionId = null;

                foreach (var t in transitions.EnumerateArray())
                {
                    string? id = t.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                    string? tName = t.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    string? toName = t.TryGetProperty("to", out var toProp) && toProp.TryGetProperty("name", out var toNameProp)
                        ? toNameProp.GetString()
                        : null;

                    if (string.IsNullOrWhiteSpace(id)) continue;

                    if (candidateNames.Any(c =>
                        (!string.IsNullOrWhiteSpace(toName) && toName.Equals(c, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(tName) && tName.Equals(c, StringComparison.OrdinalIgnoreCase))))
                    {
                        matchingTransitionId = id;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(matchingTransitionId))
                {
                    return $"Fields updated, but no matching Jira workflow transition was available for status '{desiredStatus}'.";
                }

                var postPayload = new { transition = new { id = matchingTransitionId } };
                using var postReq = new HttpRequestMessage(HttpMethod.Post, transitionsUrl)
                {
                    Content = new StringContent(JsonSerializer.Serialize(postPayload), Encoding.UTF8, "application/json")
                };
                ApplyAuthHeader(postReq, settings);

                var postResp = await _httpClient.SendAsync(postReq);
                if (!postResp.IsSuccessStatusCode)
                {
                    return $"Fields updated, but Jira rejected the status transition to '{desiredStatus}'.";
                }

                return null;
            }
            catch
            {
                return $"Fields updated, but status transition to '{desiredStatus}' could not be completed.";
            }
        }

        private async Task<(string Title, string Description, string ProjectKey)> FetchIssueDetailsInternalAsync(string issueKey, AppSettings settings)
        {
            string baseUrl = (settings.JiraBaseUrl ?? "").Trim().TrimEnd('/');
            string apiUrl = $"{baseUrl}/rest/api/2/issue/{issueKey}";

            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            ApplyAuthHeader(request, settings);

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                throw new Exception($"Failed to fetch Jira parent details. Status: {response.StatusCode}");
            }

            var content = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;

            if (root.TryGetProperty("fields", out var fields))
            {
                string title = fields.TryGetProperty("summary", out var summaryProp) ? summaryProp.GetString() ?? "" : "";
                string description = fields.TryGetProperty("description", out var descProp) ? descProp.GetString() ?? "" : "";
                string projectKey = fields.TryGetProperty("project", out var projectProp) && projectProp.TryGetProperty("key", out var keyProp) ? keyProp.GetString() ?? "" : "";

                return (title, description, projectKey);
            }

            throw new Exception("Invalid Jira API response.");
        }

        private static void ApplyAuthHeader(HttpRequestMessage request, AppSettings settings)
        {
            string cleanToken = (settings.JiraApiToken ?? "").Trim();
            string email = (settings.JiraEmail ?? "").Trim();

            if (!string.IsNullOrWhiteSpace(email))
            {
                var bytes = Encoding.UTF8.GetBytes($"{email}:{cleanToken}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
            }
            else
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cleanToken);
            }
        }

        private static string ExtractIssueKey(string reference)
        {
            string trimmed = reference.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                var segments = uri.Segments;
                return segments[^1].Trim('/');
            }
            return trimmed;
        }

        private static string BuildJiraDescription(Bug bug)
        {
            var sb = new StringBuilder(bug.Description ?? "");
            if (!string.IsNullOrWhiteSpace(bug.ExpectedResult))
                sb.Append($"\n\nExpected Result:\n{bug.ExpectedResult}");
            if (!string.IsNullOrWhiteSpace(bug.ActualResult))
                sb.Append($"\n\nActual Result:\n{bug.ActualResult}");
            if (!string.IsNullOrWhiteSpace(bug.Resolution))
                sb.Append($"\n\nResolution Notes:\n{bug.Resolution}");
            return sb.ToString();
        }

        private static string[] GetJiraStatusCandidates(BugStatus status) => status switch
        {
            BugStatus.Open => ["To Do", "Open", "Backlog", "New"],
            BugStatus.InProgress => ["In Progress", "In Review", "Active"],
            BugStatus.Resolved => ["Resolved", "Done"],
            BugStatus.Closed => ["Closed", "Done"],
            BugStatus.Reopened => ["Reopened", "To Do", "Open"],
            _ => ["To Do"]
        };

        public static BugStatus? MapJiraStatusToBugStatus(string? jiraStatus)
        {
            if (string.IsNullOrWhiteSpace(jiraStatus)) return null;
            return jiraStatus.Trim().ToLowerInvariant() switch
            {
                "to do" or "open" or "backlog" or "new" => BugStatus.Open,
                "in progress" or "in review" or "active" => BugStatus.InProgress,
                "resolved" => BugStatus.Resolved,
                "closed" or "done" => BugStatus.Closed,
                "reopened" => BugStatus.Reopened,
                _ => null
            };
        }

        public static string MapBugPriorityToJiraPriority(BugPriority priority) => priority switch
        {
            BugPriority.High => "High",
            BugPriority.Medium => "Medium",
            BugPriority.Low => "Low",
            _ => "Medium"
        };

        public static BugPriority? MapJiraPriorityToBugPriority(string? jiraPriority)
        {
            if (string.IsNullOrWhiteSpace(jiraPriority)) return null;
            return jiraPriority.Trim().ToLowerInvariant() switch
            {
                "highest" or "high" or "critical" or "blocker" => BugPriority.High,
                "medium" or "normal" => BugPriority.Medium,
                "low" or "lowest" or "trivial" or "minor" => BugPriority.Low,
                _ => null
            };
        }
    }
}
