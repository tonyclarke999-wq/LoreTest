#nullable enable
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace LoreTest.Utilities
{
    public record StoredFileResult(Stream Content, string? ContentType);

    public interface IFileStorageService
    {
        /// <summary>
        /// Saves a file at the given logical relative path (e.g. "bugs/42/screenshot.png")
        /// and returns the stored key/path to persist in the database.
        /// </summary>
        Task<string> SaveAsync(
            string relativePath,
            Stream content,
            string? contentType = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Opens a previously stored file for reading. Returns null if not found.
        /// </summary>
        Task<StoredFileResult?> OpenReadAsync(
            string storagePath,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a previously stored file if it exists.
        /// </summary>
        Task DeleteAsync(
            string storagePath,
            CancellationToken cancellationToken = default);
    }
}
