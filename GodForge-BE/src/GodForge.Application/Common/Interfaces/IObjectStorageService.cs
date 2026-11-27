namespace GodForge.Application.Common.Interfaces;

public sealed record StoredObjectResult(string ObjectKey, string Sha256Hash, long SizeBytes);

public sealed record SignedDownloadResult(string DownloadUrl, DateTimeOffset ExpiresAt, bool IsExternalSignedUrl);

public interface IObjectStorageService
{
    Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default);
    Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default);
    SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null);
}
