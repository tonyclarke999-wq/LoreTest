using System.Security.Claims;
using LoreTest.Data;
using LoreTest.Utilities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LoreTest.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [IgnoreAntiforgeryToken]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("api-policy")]
    public class BugsController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly JiraIntegrationService _jiraService;
        private readonly AzureDevOpsIntegrationService? _azureDevOpsService;

        public BugsController(
            ApplicationDbContext context,
            JiraIntegrationService jiraService,
            AzureDevOpsIntegrationService? azureDevOpsService = null)
        {
            _context = context;
            _jiraService = jiraService;
            _azureDevOpsService = azureDevOpsService;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<BugDto>>> GetBugs()
        {
            var bugs = await _context.Bugs
                .Select(b => new BugDto
                {
                    Id = b.Id,
                    Title = b.Title,
                    OriginalCulture = b.OriginalCulture,
                    Description = b.Description,
                    ExpectedResult = b.ExpectedResult,
                    ActualResult = b.ActualResult,
                    Severity = b.Severity.ToString(),
                    Priority = b.Priority.ToString(),
                    Status = b.Status.ToString(),
                    Environment = b.Environment,
                    Components = b.Components,
                    Labels = b.Labels,
                    ReporterId = b.ReporterId,
                    AssigneeId = b.AssigneeId,
                    ReportedDate = b.ReportedDate,
                    DueDate = b.DueDate,
                    AffectedVersion = b.AffectedVersion,
                    FixVersion = b.FixVersion,
                    Resolution = b.Resolution,
                    ProjectId = b.ProjectId,
                    JiraBugReference = b.JiraBugReference,
                    AzureDevOpsBugReference = b.AzureDevOpsBugReference,
                    AzureDevOpsProject = b.AzureDevOpsProject
                })
                .ToListAsync();

            return Ok(bugs);
        }

        [HttpGet("{id}")]
        public async Task<ActionResult<BugDto>> GetBug(int id)
        {
            var bug = await _context.Bugs.FindAsync(id);
            if (bug == null)
            {
                return NotFound($"Bug with ID {id} not found.");
            }

            return Ok(new BugDto
            {
                Id = bug.Id,
                Title = bug.Title,
                OriginalCulture = bug.OriginalCulture,
                Description = bug.Description,
                ExpectedResult = bug.ExpectedResult,
                ActualResult = bug.ActualResult,
                Severity = bug.Severity.ToString(),
                Priority = bug.Priority.ToString(),
                Status = bug.Status.ToString(),
                Environment = bug.Environment,
                Components = bug.Components,
                Labels = bug.Labels,
                ReporterId = bug.ReporterId,
                AssigneeId = bug.AssigneeId,
                ReportedDate = bug.ReportedDate,
                DueDate = bug.DueDate,
                AffectedVersion = bug.AffectedVersion,
                FixVersion = bug.FixVersion,
                Resolution = bug.Resolution,
                ProjectId = bug.ProjectId,
                JiraBugReference = bug.JiraBugReference,
                AzureDevOpsBugReference = bug.AzureDevOpsBugReference,
                AzureDevOpsProject = bug.AzureDevOpsProject
            });
        }

        [HttpPost]
        public async Task<ActionResult<BugDto>> CreateBug([FromBody] CreateBugDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Title) || string.IsNullOrWhiteSpace(dto.Description))
            {
                return BadRequest("Title and Description are required.");
            }

            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            Enum.TryParse<BugSeverity>(dto.Severity, true, out var severity);
            Enum.TryParse<BugPriority>(dto.Priority, true, out var priority);
            Enum.TryParse<BugStatus>(dto.Status, true, out var status);

            var bug = new Bug
            {
                Title = dto.Title,
                OriginalCulture = dto.OriginalCulture ?? "en",
                Description = dto.Description,
                ExpectedResult = dto.ExpectedResult,
                ActualResult = dto.ActualResult,
                Severity = severity,
                Priority = priority,
                Status = status,
                Environment = dto.Environment,
                Components = dto.Components,
                Labels = dto.Labels,
                ReporterId = userId,
                AssigneeId = dto.AssigneeId,
                ReportedDate = DateTime.UtcNow,
                DueDate = dto.DueDate,
                AffectedVersion = dto.AffectedVersion,
                FixVersion = dto.FixVersion,
                Resolution = dto.Resolution,
                ProjectId = dto.ProjectId
            };

            _context.Bugs.Add(bug);
            await _context.SaveChangesAsync();

            // Handle Jira / Azure DevOps Integration Sync
            var settings = await _context.AppSettings.FirstOrDefaultAsync();
            var project = bug.ProjectId.HasValue
                ? await _context.TestProjects.FindAsync(bug.ProjectId.Value)
                : null;
            var projectTracker = project?.GetEffectiveIssueTracker() ?? IssueTrackerType.None;

            bool hasJiraSettings = settings?.IsJiraConfigured() ?? false;
            bool hasAdoSettings = (settings?.IsAzureDevOpsConfigured() ?? false) && _azureDevOpsService != null;

            bool shouldSyncAdo = hasAdoSettings && (dto.SyncToAzureDevOps || projectTracker == IssueTrackerType.AzureDevOps);
            bool shouldSyncJira = hasJiraSettings && !shouldSyncAdo && (dto.SyncToJira || (bug.ProjectId.HasValue && projectTracker != IssueTrackerType.AzureDevOps));

            if (shouldSyncJira)
            {
                try
                {
                    string targetKey = dto.JiraProjectOrIssueKey ?? "";
                    if (string.IsNullOrWhiteSpace(targetKey) && project != null)
                    {
                        targetKey = project.JiraReference ?? "";
                    }

                    if (!string.IsNullOrWhiteSpace(targetKey))
                    {
                        string jiraKey = await _jiraService.CreateBugAsync(bug, targetKey, settings!);
                        bug.JiraBugReference = jiraKey;

                        _context.Bugs.Update(bug);
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    return CreatedAtAction(nameof(GetBug), new { id = bug.Id }, MapToBugDto(bug, jiraWarning: $"Warning: Saved in LoreTest but failed to sync to Jira: {ex.Message}"));
                }
            }
            else if (shouldSyncAdo)
            {
                try
                {
                    string targetRef = dto.AzureDevOpsProjectOrWorkItemReference
                        ?? project?.AzureDevOpsReference
                        ?? project?.AzureDevOpsProject
                        ?? settings!.AzureDevOpsDefaultProject
                        ?? "";

                    if (!string.IsNullOrWhiteSpace(targetRef))
                    {
                        var result = await _azureDevOpsService!.CreateBugAsync(
                            bug,
                            targetRef,
                            settings!,
                            project?.AzureDevOpsProject,
                            dto.AzureDevOpsWorkItemType ?? project?.AzureDevOpsWorkItemType);

                        bug.AzureDevOpsBugReference = result.Reference;
                        bug.AzureDevOpsProject = result.Project;

                        _context.Bugs.Update(bug);
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    return CreatedAtAction(nameof(GetBug), new { id = bug.Id }, MapToBugDto(bug, adoWarning: $"Warning: Saved in LoreTest but failed to sync to Azure DevOps: {ex.Message}"));
                }
            }

            return CreatedAtAction(nameof(GetBug), new { id = bug.Id }, MapToBugDto(bug));
        }

        [HttpPost("{id}/sync/push")]
        public async Task<ActionResult<ExternalSyncResult>> PushBugUpdate(int id, [FromQuery] string? tracker = null)
        {
            var bug = await _context.Bugs.Include(b => b.Project).FirstOrDefaultAsync(b => b.Id == id);
            if (bug == null)
                return NotFound($"Bug with ID {id} not found.");

            var settings = await _context.AppSettings.FirstOrDefaultAsync();
            if (settings == null)
                return BadRequest("Integration settings are not configured.");

            bool useAdo = string.Equals(tracker, "AzureDevOps", StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(tracker) && !string.IsNullOrWhiteSpace(bug.AzureDevOpsBugReference));

            if (useAdo)
            {
                if (_azureDevOpsService == null || !settings.IsAzureDevOpsConfigured())
                    return BadRequest("Azure DevOps integration is not enabled or configured.");
                if (string.IsNullOrWhiteSpace(bug.AzureDevOpsBugReference))
                    return BadRequest("Bug is not linked to an Azure DevOps work item.");

                var result = await _azureDevOpsService.UpdateBugAsync(bug, bug.AzureDevOpsBugReference, settings, bug.AzureDevOpsProject ?? bug.Project?.AzureDevOpsProject);
                return Ok(result);
            }

            if (!settings.IsJiraConfigured())
                return BadRequest("Jira integration is not enabled or configured.");
            if (string.IsNullOrWhiteSpace(bug.JiraBugReference))
                return BadRequest("Bug is not linked to a Jira ticket.");

            var jiraResult = await _jiraService.UpdateBugAsync(bug, bug.JiraBugReference, settings);
            return Ok(jiraResult);
        }

        [HttpPost("{id}/sync/pull")]
        public async Task<ActionResult<BugDto>> PullBugUpdate(int id, [FromQuery] string? tracker = null)
        {
            var bug = await _context.Bugs.Include(b => b.Project).FirstOrDefaultAsync(b => b.Id == id);
            if (bug == null)
                return NotFound($"Bug with ID {id} not found.");

            var settings = await _context.AppSettings.FirstOrDefaultAsync();
            if (settings == null)
                return BadRequest("Integration settings are not configured.");

            bool useAdo = string.Equals(tracker, "AzureDevOps", StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(tracker) && !string.IsNullOrWhiteSpace(bug.AzureDevOpsBugReference));

            ExternalWorkItemDetails? details;
            if (useAdo)
            {
                if (_azureDevOpsService == null || !settings.IsAzureDevOpsConfigured())
                    return BadRequest("Azure DevOps integration is not enabled or configured.");
                if (string.IsNullOrWhiteSpace(bug.AzureDevOpsBugReference))
                    return BadRequest("Bug is not linked to an Azure DevOps work item.");

                details = await _azureDevOpsService.FetchWorkItemDetailsAsync(bug.AzureDevOpsBugReference, settings, bug.AzureDevOpsProject ?? bug.Project?.AzureDevOpsProject);
            }
            else
            {
                if (!settings.IsJiraConfigured())
                    return BadRequest("Jira integration is not enabled or configured.");
                if (string.IsNullOrWhiteSpace(bug.JiraBugReference))
                    return BadRequest("Bug is not linked to a Jira ticket.");

                details = await _jiraService.FetchWorkItemDetailsAsync(bug.JiraBugReference, settings);
            }

            if (details == null)
                return NotFound("Could not retrieve details from external tracker.");

            bug.Title = details.Title;
            if (!string.IsNullOrWhiteSpace(details.Description))
                bug.Description = details.Description.Replace("<br>", "\n");
            if (details.Status.HasValue) bug.Status = details.Status.Value;
            if (details.Priority.HasValue) bug.Priority = details.Priority.Value;
            if (details.Severity.HasValue) bug.Severity = details.Severity.Value;
            if (useAdo && string.IsNullOrWhiteSpace(bug.AzureDevOpsProject) && !string.IsNullOrWhiteSpace(details.Project))
                bug.AzureDevOpsProject = details.Project;

            await _context.SaveChangesAsync();
            return Ok(MapToBugDto(bug));
        }

        private static BugDto MapToBugDto(Bug bug, string? jiraWarning = null, string? adoWarning = null) => new()
        {
            Id = bug.Id,
            Title = bug.Title,
            OriginalCulture = bug.OriginalCulture,
            Description = bug.Description,
            ExpectedResult = bug.ExpectedResult,
            ActualResult = bug.ActualResult,
            Severity = bug.Severity.ToString(),
            Priority = bug.Priority.ToString(),
            Status = bug.Status.ToString(),
            Environment = bug.Environment,
            Components = bug.Components,
            Labels = bug.Labels,
            ReporterId = bug.ReporterId,
            AssigneeId = bug.AssigneeId,
            ReportedDate = bug.ReportedDate,
            DueDate = bug.DueDate,
            AffectedVersion = bug.AffectedVersion,
            FixVersion = bug.FixVersion,
            Resolution = bug.Resolution,
            ProjectId = bug.ProjectId,
            JiraBugReference = jiraWarning ?? bug.JiraBugReference,
            AzureDevOpsBugReference = adoWarning ?? bug.AzureDevOpsBugReference,
            AzureDevOpsProject = bug.AzureDevOpsProject
        };

        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateBug(int id, [FromBody] UpdateBugDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Title) || string.IsNullOrWhiteSpace(dto.Description))
            {
                return BadRequest("Title and Description are required.");
            }

            var bug = await _context.Bugs.FindAsync(id);
            if (bug == null)
            {
                return NotFound($"Bug with ID {id} not found.");
            }

            Enum.TryParse<BugSeverity>(dto.Severity, true, out var severity);
            Enum.TryParse<BugPriority>(dto.Priority, true, out var priority);
            Enum.TryParse<BugStatus>(dto.Status, true, out var status);

            bug.Title = dto.Title;
            bug.Description = dto.Description;
            bug.ExpectedResult = dto.ExpectedResult;
            bug.ActualResult = dto.ActualResult;
            bug.Severity = severity;
            bug.Priority = priority;
            bug.Status = status;
            bug.Environment = dto.Environment;
            bug.Components = dto.Components;
            bug.Labels = dto.Labels;
            bug.AssigneeId = dto.AssigneeId;
            bug.DueDate = dto.DueDate;
            bug.AffectedVersion = dto.AffectedVersion;
            bug.FixVersion = dto.FixVersion;
            bug.Resolution = dto.Resolution;
            bug.ProjectId = dto.ProjectId;

            await _context.SaveChangesAsync();

            return NoContent();
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteBug(int id)
        {
            var bug = await _context.Bugs.FindAsync(id);
            if (bug == null)
            {
                return NotFound($"Bug with ID {id} not found.");
            }

            _context.Bugs.Remove(bug);
            await _context.SaveChangesAsync();

            return NoContent();
        }
    }

    public class BugDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string OriginalCulture { get; set; } = "en";
        public string Description { get; set; } = string.Empty;
        public string? ExpectedResult { get; set; }
        public string? ActualResult { get; set; }
        public string Severity { get; set; } = string.Empty;
        public string Priority { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Environment { get; set; }
        public string? Components { get; set; }
        public string? Labels { get; set; }
        public string? ReporterId { get; set; }
        public string? AssigneeId { get; set; }
        public DateTime ReportedDate { get; set; }
        public DateTime? DueDate { get; set; }
        public string? AffectedVersion { get; set; }
        public string? FixVersion { get; set; }
        public string? Resolution { get; set; }
        public int? ProjectId { get; set; }
        public string? JiraBugReference { get; set; }
        public string? AzureDevOpsBugReference { get; set; }
        public string? AzureDevOpsProject { get; set; }
    }

    public class CreateBugDto
    {
        public string Title { get; set; } = string.Empty;
        public string? OriginalCulture { get; set; } = "en";
        public string Description { get; set; } = string.Empty;
        public string? ExpectedResult { get; set; }
        public string? ActualResult { get; set; }
        public string Severity { get; set; } = "Minor";
        public string Priority { get; set; } = "Medium";
        public string Status { get; set; } = "Open";
        public string? Environment { get; set; }
        public string? Components { get; set; }
        public string? Labels { get; set; }
        public string? AssigneeId { get; set; }
        public DateTime? DueDate { get; set; }
        public string? AffectedVersion { get; set; }
        public string? FixVersion { get; set; }
        public string? Resolution { get; set; }
        public int? ProjectId { get; set; }

        // Jira Sync properties
        public bool SyncToJira { get; set; } = false;
        public string? JiraProjectOrIssueKey { get; set; }

        // Azure DevOps Sync properties
        public bool SyncToAzureDevOps { get; set; } = false;
        public string? AzureDevOpsProjectOrWorkItemReference { get; set; }
        public string? AzureDevOpsWorkItemType { get; set; }
    }

    public class UpdateBugDto
    {
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? ExpectedResult { get; set; }
        public string? ActualResult { get; set; }
        public string Severity { get; set; } = "Minor";
        public string Priority { get; set; } = "Medium";
        public string Status { get; set; } = "Open";
        public string? Environment { get; set; }
        public string? Components { get; set; }
        public string? Labels { get; set; }
        public string? AssigneeId { get; set; }
        public DateTime? DueDate { get; set; }
        public string? AffectedVersion { get; set; }
        public string? FixVersion { get; set; }
        public string? Resolution { get; set; }
        public int? ProjectId { get; set; }
    }
}
