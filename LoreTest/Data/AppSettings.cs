#nullable enable
using System.ComponentModel.DataAnnotations;

namespace LoreTest.Data
{
    public enum IssueTrackerType
    {
        None = 0,
        Jira = 1,
        AzureDevOps = 2
    }

    public enum AzureDevOpsAuthType
    {
        Pat = 0,
        OAuth = 1
    }

    public class AppSettings
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(100)]
        public string TranslationApi { get; set; } = "Mock"; // e.g. "Google", "Azure", "Mock"

        [Required]
        [StringLength(50)]
        public string TelemetryLevel { get; set; } = "LoginOnly"; // e.g. "None", "LoginOnly", "Full"

        [StringLength(500)]
        public string? TranslationApiKey { get; set; }

        public bool JiraEnabled { get; set; } = true;

        [StringLength(500)]
        public string? JiraApiToken { get; set; }

        [StringLength(200)]
        public string? JiraBaseUrl { get; set; }

        [StringLength(200)]
        public string? JiraEmail { get; set; }

        public bool AzureDevOpsEnabled { get; set; } = false;

        [StringLength(300)]
        public string? AzureDevOpsOrganizationUrl { get; set; }

        [StringLength(200)]
        public string? AzureDevOpsDefaultProject { get; set; }

        [StringLength(100)]
        public string AzureDevOpsDefaultWorkItemType { get; set; } = "Bug";

        public AzureDevOpsAuthType AzureDevOpsAuthType { get; set; } = AzureDevOpsAuthType.Pat;

        [StringLength(500)]
        public string? AzureDevOpsPat { get; set; }

        [StringLength(100)]
        public string? AzureDevOpsTenantId { get; set; }

        [StringLength(100)]
        public string? AzureDevOpsClientId { get; set; }

        [StringLength(500)]
        public string? AzureDevOpsClientSecret { get; set; }

        public string? PrivacyPolicy { get; set; }

        public string? TermsAndConditions { get; set; }

        public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
        public string? UpdatedBy { get; set; }

        public bool IsJiraConfigured() =>
            JiraEnabled &&
            !string.IsNullOrWhiteSpace(JiraBaseUrl) &&
            !string.IsNullOrWhiteSpace(JiraApiToken);

        public bool IsAzureDevOpsConfigured() =>
            AzureDevOpsEnabled &&
            !string.IsNullOrWhiteSpace(AzureDevOpsOrganizationUrl) &&
            (AzureDevOpsAuthType == AzureDevOpsAuthType.Pat
                ? !string.IsNullOrWhiteSpace(AzureDevOpsPat)
                : !string.IsNullOrWhiteSpace(AzureDevOpsTenantId) &&
                  !string.IsNullOrWhiteSpace(AzureDevOpsClientId) &&
                  !string.IsNullOrWhiteSpace(AzureDevOpsClientSecret));
    }
}
