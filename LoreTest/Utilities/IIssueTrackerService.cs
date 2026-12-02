#nullable enable
using System.Threading.Tasks;
using LoreTest.Data;

namespace LoreTest.Utilities
{
    public record ExternalWorkItemDetails(
        string Reference,
        string Title,
        string Description,
        BugStatus? Status = null,
        BugPriority? Priority = null,
        BugSeverity? Severity = null,
        string? WebUrl = null,
        string? Project = null);

    public record ExternalSyncResult(
        bool Success,
        string? Reference,
        string? WebUrl,
        string? Warning = null,
        string? Project = null);

    public interface IIssueTrackerService
    {
        IssueTrackerType TrackerType { get; }

        bool IsConfigured(AppSettings? settings);

        string? BuildWebUrl(string reference, AppSettings? settings, string? projectOverride = null);

        Task<(bool Success, string Message)> TestConnectionAsync(AppSettings settings);

        Task<ExternalWorkItemDetails?> FetchWorkItemDetailsAsync(
            string reference,
            AppSettings settings,
            string? projectOverride = null);

        Task<ExternalSyncResult> CreateBugAsync(
            Bug bug,
            string targetProjectOrParentReference,
            AppSettings settings,
            string? projectOverride = null,
            string? workItemTypeOverride = null);

        Task<ExternalSyncResult> UpdateBugAsync(
            Bug bug,
            string existingReference,
            AppSettings settings,
            string? projectOverride = null);
    }

    public class IssueTrackerServiceFactory(
        JiraIntegrationService jiraService,
        AzureDevOpsIntegrationService azureDevOpsService)
    {
        public IIssueTrackerService? GetService(IssueTrackerType trackerType) => trackerType switch
        {
            IssueTrackerType.Jira => jiraService,
            IssueTrackerType.AzureDevOps => azureDevOpsService,
            _ => null
        };
    }
}
