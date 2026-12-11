namespace GodForge.Application.Common.Interfaces;

public sealed record StoredObjectResult(string ObjectKey, string Sha256Hash, long SizeBytes);

public sealed record SignedDownloadResult(string DownloadUrl, DateTimeOffset ExpiresAt, bool IsExternalSignedUrl);

public interface IObjectStorageService
{
    Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a readable stream for an object without requiring the caller to buffer the entire payload in memory.
    /// </summary>
    async Task<Stream?> GetObjectStreamAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var bytes = await GetObjectBytesAsync(objectKey, cancellationToken);
        return bytes is null ? null : new MemoryStream(bytes, writable: false);
    }

    Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default);
    SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null);
}
