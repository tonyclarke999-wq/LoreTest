#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LoreTest.Utilities
{
    /// <summary>
    /// Zero-dependency Azure Blob Storage client using the Azure Blob REST API (2023-11-03)
    /// with SharedKey HMAC-SHA256 authentication from a standard Storage Account Connection String.
    /// </summary>
    public class AzureBlobStorageService : IFileStorageService
    {
        private const string ApiVersion = "2023-11-03";

        private readonly HttpClient _httpClient;
        private readonly string _accountName;
        private readonly byte[] _accountKeyBytes;
        private readonly string _blobEndpoint;
        private readonly string _containerName;

        public AzureBlobStorageService(HttpClient httpClient, string connectionString, string containerName = "bug-attachments")
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("Azure Blob Storage connection string is required when Storage:Provider is AzureBlob.", nameof(connectionString));

            var parts = ParseConnectionString(connectionString);
            if (!parts.TryGetValue("AccountName", out var accountName) || string.IsNullOrWhiteSpace(accountName))
                throw new ArgumentException("Azure Blob connection string is missing AccountName.", nameof(connectionString));
            if (!parts.TryGetValue("AccountKey", out var accountKey) || string.IsNullOrWhiteSpace(accountKey))
                throw new ArgumentException("Azure Blob connection string is missing AccountKey.", nameof(connectionString));

            _accountName = accountName;
            _accountKeyBytes = Convert.FromBase64String(accountKey);
            _containerName = string.IsNullOrWhiteSpace(containerName) ? "bug-attachments" : containerName.Trim().ToLowerInvariant();

            if (parts.TryGetValue("BlobEndpoint", out var explicitEndpoint) && !string.IsNullOrWhiteSpace(explicitEndpoint))
            {
                _blobEndpoint = explicitEndpoint.TrimEnd('/');
            }
            else
            {
                string protocol = parts.TryGetValue("DefaultEndpointsProtocol", out var proto) && !string.IsNullOrWhiteSpace(proto)
                    ? proto
                    : "https";
                string suffix = parts.TryGetValue("EndpointSuffix", out var epSuffix) && !string.IsNullOrWhiteSpace(epSuffix)
                    ? epSuffix
                    : "core.windows.net";
                _blobEndpoint = $"{protocol}://{_accountName}.blob.{suffix}";
            }
        }

        public async Task<string> SaveAsync(
            string relativePath,
            Stream content,
            string? contentType = null,
            CancellationToken cancellationToken = default)
        {
            string blobName = NormalizeBlobName(relativePath);
            string url = BuildBlobUrl(blobName);

            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            byte[] bytes = buffer.ToArray();

            string resolvedContentType = string.IsNullOrWhiteSpace(contentType)
                ? "application/octet-stream"
                : contentType;

            using var request = new HttpRequestMessage(HttpMethod.Put, url)
            {
                Content = new ByteArrayContent(bytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(resolvedContentType);
            request.Content.Headers.ContentLength = bytes.Length;

            string utcNow = DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture);
            request.Headers.Add("x-ms-date", utcNow);
            request.Headers.Add("x-ms-version", ApiVersion);
            request.Headers.Add("x-ms-blob-type", "BlockBlob");

            SignRequest(request, contentLength: bytes.Length, contentType: resolvedContentType);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new InvalidOperationException($"Failed to upload blob '{blobName}' to Azure Storage. Status: {response.StatusCode}. {errorBody}");
            }

            return blobName;
        }

        public async Task<StoredFileResult?> OpenReadAsync(
            string storagePath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storagePath))
                return null;

            string blobName = NormalizeBlobName(storagePath);
            string url = BuildBlobUrl(blobName);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            string utcNow = DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture);
            request.Headers.Add("x-ms-date", utcNow);
            request.Headers.Add("x-ms-version", ApiVersion);

            SignRequest(request, contentLength: null, contentType: null);

            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                response.Dispose();
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                response.Dispose();
                throw new InvalidOperationException($"Failed to read blob '{blobName}' from Azure Storage. Status: {response.StatusCode}. {errorBody}");
            }

            string? contentType = response.Content.Headers.ContentType?.ToString();
            var ms = new MemoryStream();
            await response.Content.CopyToAsync(ms, cancellationToken);
            response.Dispose();
            ms.Position = 0;

            return new StoredFileResult(ms, contentType);
        }

        public async Task DeleteAsync(
            string storagePath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storagePath))
                return;

            string blobName = NormalizeBlobName(storagePath);
            string url = BuildBlobUrl(blobName);

            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            string utcNow = DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture);
            request.Headers.Add("x-ms-date", utcNow);
            request.Headers.Add("x-ms-version", ApiVersion);

            SignRequest(request, contentLength: null, contentType: null);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            {
                string errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new InvalidOperationException($"Failed to delete blob '{blobName}' from Azure Storage. Status: {response.StatusCode}. {errorBody}");
            }
        }

        private string BuildBlobUrl(string blobName)
        {
            string escapedSegments = string.Join('/', blobName.Split('/').Select(Uri.EscapeDataString));
            return $"{_blobEndpoint}/{Uri.EscapeDataString(_containerName)}/{escapedSegments}";
        }

        private void SignRequest(HttpRequestMessage request, long? contentLength, string? contentType)
        {
            var canonicalizedHeaders = request.Headers
                .Where(h => h.Key.StartsWith("x-ms-", StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => h.Key.ToLowerInvariant(), StringComparer.Ordinal)
                .Select(h => $"{h.Key.ToLowerInvariant()}:{string.Join(",", h.Value).Trim()}");

            string canonicalizedHeadersBlock = string.Join("\n", canonicalizedHeaders);

            var uri = request.RequestUri!;
            string canonicalizedResource = $"/{_accountName}{uri.AbsolutePath}";

            string contentLengthStr = contentLength.HasValue && contentLength.Value > 0
                ? contentLength.Value.ToString(CultureInfo.InvariantCulture)
                : "";

            string stringToSign = string.Join("\n",
                request.Method.Method,
                "", // Content-Encoding
                "", // Content-Language
                contentLengthStr,
                "", // Content-MD5
                contentType ?? "",
                "", // Date (empty because x-ms-date is used)
                "", // If-Modified-Since
                "", // If-Match
                "", // If-None-Match
                "", // If-Unmodified-Since
                "", // Range
                canonicalizedHeadersBlock,
                canonicalizedResource);

            using var hmac = new HMACSHA256(_accountKeyBytes);
            string signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
            request.Headers.Authorization = new AuthenticationHeaderValue("SharedKey", $"{_accountName}:{signature}");
        }

        private static string NormalizeBlobName(string path)
        {
            string normalized = path.Replace('\\', '/').Trim().TrimStart('/');
            if (string.IsNullOrWhiteSpace(normalized) || normalized.Contains("..", StringComparison.Ordinal))
                throw new ArgumentException("Invalid blob path.", nameof(path));
            return normalized;
        }

        private static Dictionary<string, string> ParseConnectionString(string connectionString)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = segment.IndexOf('=');
                if (idx > 0)
                {
                    string key = segment[..idx].Trim();
                    string value = segment[(idx + 1)..].Trim();
                    dict[key] = value;
                }
            }
            return dict;
        }
    }
}
