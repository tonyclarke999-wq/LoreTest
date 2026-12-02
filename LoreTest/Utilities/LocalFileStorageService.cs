#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace LoreTest.Utilities
{
    public class LocalFileStorageService : IFileStorageService
    {
        private readonly string _rootDirectory;
        private readonly string? _legacyWebRootPath;

        public LocalFileStorageService(string rootDirectory, string? legacyWebRootPath = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("Local storage root directory cannot be empty.", nameof(rootDirectory));

            _rootDirectory = Path.GetFullPath(rootDirectory);
            _legacyWebRootPath = string.IsNullOrWhiteSpace(legacyWebRootPath) ? null : Path.GetFullPath(legacyWebRootPath);
        }

        public async Task<string> SaveAsync(
            string relativePath,
            Stream content,
            string? contentType = null,
            CancellationToken cancellationToken = default)
        {
            string normalized = NormalizeRelativePath(relativePath);
            string fullPath = ResolveSafePath(_rootDirectory, normalized);

            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(fs, cancellationToken);

            return normalized;
        }

        public Task<StoredFileResult?> OpenReadAsync(
            string storagePath,
            CancellationToken cancellationToken = default)
        {
            string? fullPath = TryResolveExistingPath(storagePath);
            if (fullPath == null || !File.Exists(fullPath))
                return Task.FromResult<StoredFileResult?>(null);

            Stream stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            return Task.FromResult<StoredFileResult?>(new StoredFileResult(stream, null));
        }

        public Task DeleteAsync(
            string storagePath,
            CancellationToken cancellationToken = default)
        {
            string? fullPath = TryResolveExistingPath(storagePath);
            if (fullPath != null && File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            return Task.CompletedTask;
        }

        private string? TryResolveExistingPath(string storagePath)
        {
            if (string.IsNullOrWhiteSpace(storagePath))
                return null;

            string normalized = NormalizeRelativePath(storagePath);

            // Check primary storage root first
            string primaryPath = ResolveSafePath(_rootDirectory, normalized);
            if (File.Exists(primaryPath))
                return primaryPath;

            // Backward compatibility: legacy rows stored "uploads/bugs/1/file.png" relative to wwwroot
            if (!string.IsNullOrEmpty(_legacyWebRootPath))
            {
                string legacyPath = ResolveSafePath(_legacyWebRootPath, normalized);
                if (File.Exists(legacyPath))
                    return legacyPath;
            }

            return primaryPath;
        }

        private static string NormalizeRelativePath(string path)
        {
            string normalized = path.Replace('\\', '/').Trim().TrimStart('/');
            if (string.IsNullOrWhiteSpace(normalized))
                throw new ArgumentException("Storage path cannot be empty.", nameof(path));
            return normalized;
        }

        private static string ResolveSafePath(string rootDirectory, string normalizedRelativePath)
        {
            string combined = Path.GetFullPath(Path.Combine(rootDirectory, normalizedRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            string rootWithSeparator = rootDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? rootDirectory
                : rootDirectory + Path.DirectorySeparatorChar;

            if (!combined.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Invalid storage path: path traversal is not permitted.");

            return combined;
        }
    }
}
