#nullable enable
using System.Threading;
using System.Threading.Tasks;
using LoreTest.Data;
using LoreTest.Utilities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LoreTest.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(AuthenticationSchemes = "Identity.Application," + JwtBearerDefaults.AuthenticationScheme)]
    public class AttachmentsController(
        ApplicationDbContext context,
        IFileStorageService fileStorage) : ControllerBase
    {
        [HttpGet("{id:int}")]
        public async Task<IActionResult> Download(int id, CancellationToken cancellationToken)
        {
            var attachment = await context.BugAttachments
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

            if (attachment == null)
                return NotFound();

            var stored = await fileStorage.OpenReadAsync(attachment.FilePath, cancellationToken);
            if (stored == null)
                return NotFound();

            string contentType = !string.IsNullOrWhiteSpace(attachment.ContentType)
                ? attachment.ContentType
                : (!string.IsNullOrWhiteSpace(stored.ContentType) ? stored.ContentType : "application/octet-stream");

            return File(stored.Content, contentType, attachment.FileName);
        }
    }
}
