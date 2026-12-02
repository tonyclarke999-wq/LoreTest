#nullable enable
using System.ComponentModel.DataAnnotations;

namespace LoreTest.Data
{
    public class TestProject
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;

        public string? Description { get; set; }

        public IssueTrackerType IssueTracker { get; set; } = IssueTrackerType.None;

        [StringLength(500)]
        public string? JiraReference { get; set; }

        [StringLength(500)]
        public string? AzureDevOpsReference { get; set; }

        [StringLength(200)]
        public string? AzureDevOpsProject { get; set; }

        [StringLength(100)]
        public string? AzureDevOpsWorkItemType { get; set; }

        public IssueTrackerType GetEffectiveIssueTracker()
        {
            if (IssueTracker != IssueTrackerType.None)
                return IssueTracker;
            if (!string.IsNullOrWhiteSpace(AzureDevOpsReference))
                return IssueTrackerType.AzureDevOps;
            if (!string.IsNullOrWhiteSpace(JiraReference))
                return IssueTrackerType.Jira;
            return IssueTrackerType.None;
        }

        public ICollection<TestSuite> TestSuites { get; set; } = [];
    }
}
