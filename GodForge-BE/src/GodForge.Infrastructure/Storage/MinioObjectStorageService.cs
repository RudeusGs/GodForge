using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using GodForge.Application.Common.Interfaces;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Storage;

/// <summary>
/// S3-compatible MinIO object storage adapter using AWS Signature Version 4.
/// Falls back to an isolated local directory when MinIO is disabled in local/unit test modes.
/// </summary>
public sealed class MinioObjectStorageService(
    HttpClient httpClient,
    IOptions<MinioSettings> settings,
    IClock clock,
    ILogger<MinioObjectStorageService> logger) : IObjectStorageService
{
    private readonly MinioSettings _settings = settings.Value;
    private volatile bool _bucketVerified;

    private bool UseMinio =>
        _settings.Enabled &&
        !string.IsNullOrWhiteSpace(_settings.Endpoint) &&
        !string.IsNullOrWhiteSpace(_settings.AccessKey) &&
        !string.IsNullOrWhiteSpace(_settings.SecretKey);

    public async Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        var safeKey = NormalizeKey(objectKey);
        string? tempFilePath = null;
        Stream uploadStream = content;
        long totalBytes = 0;
        string sha256;

        try
        {
            if (content.CanSeek)
            {
                content.Position = 0;
                sha256 = await ComputeStreamSha256Async(content, cancellationToken);
                totalBytes = content.Length;
                content.Position = 0;
            }
            else
            {
                // Spool non-seekable streams to a bounded temp file so large exports never buffer in LOH memory.
                tempFilePath = Path.Combine(Path.GetTempPath(), $"godforge-upload-{Guid.NewGuid():N}.tmp");
                await using (var spool = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        hasher.AppendData(buffer, 0, read);
                        await spool.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        totalBytes += read;
                    }
                    sha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                }

                uploadStream = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            }

            if (UseMinio)
            {
                await EnsureBucketAsync(cancellationToken);
                var endpoint = new Uri(_settings.Endpoint.TrimEnd('/') + "/");
                var path = $"/{_settings.BucketName}/{EncodeKey(safeKey)}";
                var now = clock.UtcNow.UtcDateTime;
                var amzDate = now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
                var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

                using var req = new HttpRequestMessage(HttpMethod.Put, new Uri(endpoint, path.TrimStart('/')));
                req.Content = new StreamContent(uploadStream, 81920);
                req.Content.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var parsedContentType)
                    ? parsedContentType
                    : new MediaTypeHeaderValue("application/octet-stream");
                req.Content.Headers.ContentLength = totalBytes;
                SignRequest(req, "PUT", path, "", endpoint.Authority, sha256, amzDate, dateStamp);

                using var res = await httpClient.SendAsync(req, cancellationToken);
                res.EnsureSuccessStatusCode();
            }
            else
            {
                var localPath = ResolveLocalPath(safeKey);
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                await using var fileOut = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await uploadStream.CopyToAsync(fileOut, 81920, cancellationToken);
            }

            return new StoredObjectResult(safeKey, sha256, totalBytes);
        }
        finally
        {
            if (tempFilePath is not null)
            {
                if (!ReferenceEquals(uploadStream, content))
                    await uploadStream.DisposeAsync();
                try { if (File.Exists(tempFilePath)) File.Delete(tempFilePath); } catch { /* best effort */ }
            }
        }
    }

    public async Task<Stream?> GetObjectStreamAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var safeKey = NormalizeKey(objectKey);
        if (UseMinio)
        {
            var endpoint = new Uri(_settings.Endpoint.TrimEnd('/') + "/");
            var path = $"/{_settings.BucketName}/{EncodeKey(safeKey)}";
            var now = clock.UtcNow.UtcDateTime;
            var amzDate = now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
            var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();

            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, path.TrimStart('/')));
            SignRequest(req, "GET", path, "", endpoint.Authority, emptyHash, amzDate, dateStamp);

            var res = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                res.Dispose();
                return null;
            }
            if (!res.IsSuccessStatusCode)
            {
                res.Dispose();
                res.EnsureSuccessStatusCode();
            }
            var innerStream = await res.Content.ReadAsStreamAsync(cancellationToken);
            return new ResponseOwningStream(innerStream, res);
        }

        var localPath = ResolveLocalPath(safeKey);
        return File.Exists(localPath)
            ? new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
    }

    private static async Task<string> ComputeStreamSha256Async(Stream stream, CancellationToken cancellationToken)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private sealed class ResponseOwningStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            await base.DisposeAsync();
        }
    }

    public async Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var safeKey = NormalizeKey(objectKey);
        if (UseMinio)
        {
            var endpoint = new Uri(_settings.Endpoint.TrimEnd('/') + "/");
            var path = $"/{_settings.BucketName}/{EncodeKey(safeKey)}";
            var now = clock.UtcNow.UtcDateTime;
            var amzDate = now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
            var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();

            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, path.TrimStart('/')));
            SignRequest(req, "GET", path, "", endpoint.Authority, emptyHash, amzDate, dateStamp);

            using var res = await httpClient.SendAsync(req, cancellationToken);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            res.EnsureSuccessStatusCode();
            return await res.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        var localPath = ResolveLocalPath(safeKey);
        return File.Exists(localPath) ? await File.ReadAllBytesAsync(localPath, cancellationToken) : null;
    }

    public async Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var safeKey = NormalizeKey(objectKey);
        if (UseMinio)
        {
            var endpoint = new Uri(_settings.Endpoint.TrimEnd('/') + "/");
            var path = $"/{_settings.BucketName}/{EncodeKey(safeKey)}";
            var now = clock.UtcNow.UtcDateTime;
            var amzDate = now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
            var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();

            using var req = new HttpRequestMessage(HttpMethod.Delete, new Uri(endpoint, path.TrimStart('/')));
            SignRequest(req, "DELETE", path, "", endpoint.Authority, emptyHash, amzDate, dateStamp);

            using var res = await httpClient.SendAsync(req, cancellationToken);
            if (res.StatusCode != System.Net.HttpStatusCode.NotFound) res.EnsureSuccessStatusCode();
            return;
        }

        var localPath = ResolveLocalPath(safeKey);
        if (File.Exists(localPath)) File.Delete(localPath);
    }

    public SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null)
    {
        var safeKey = NormalizeKey(objectKey);
        var ttl = Math.Clamp(ttlSeconds ?? _settings.SignedUrlTtlSeconds, 30, 3600);
        var now = clock.UtcNow;
        var expiresAt = now.AddSeconds(ttl);

        if (!UseMinio)
        {
            return new SignedDownloadResult(fallbackApiUrl, expiresAt, false);
        }

        var publicBase = new Uri((string.IsNullOrWhiteSpace(_settings.PublicEndpoint) ? _settings.Endpoint : _settings.PublicEndpoint).TrimEnd('/') + "/");
        var utc = now.UtcDateTime;
        var amzDate = utc.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var scope = $"{dateStamp}/{_settings.Region}/s3/aws4_request";
        var path = $"/{_settings.BucketName}/{EncodeKey(safeKey)}";
        var credential = Uri.EscapeDataString($"{_settings.AccessKey}/{scope}");
        var canonicalQuery =
            $"X-Amz-Algorithm=AWS4-HMAC-SHA256" +
            $"&X-Amz-Credential={credential}" +
            $"&X-Amz-Date={amzDate}" +
            $"&X-Amz-Expires={ttl}" +
            $"&X-Amz-SignedHeaders=host";

        var canonicalRequest = $"GET\n{path}\n{canonicalQuery}\nhost:{publicBase.Authority}\n\nhost\nUNSIGNED-PAYLOAD";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Sha256Hex(canonicalRequest)}";
        var signingKey = DeriveSigningKey(_settings.SecretKey, dateStamp, _settings.Region, "s3");
        var signature = Convert.ToHexString(HmacSha256(signingKey, stringToSign)).ToLowerInvariant();
        var signedUrl = $"{publicBase.GetLeftPart(UriPartial.Authority)}{path}?{canonicalQuery}&X-Amz-Signature={signature}";

        return new SignedDownloadResult(signedUrl, expiresAt, true);
    }

    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        if (_bucketVerified) return;
        try
        {
            var endpoint = new Uri(_settings.Endpoint.TrimEnd('/') + "/");
            var path = $"/{_settings.BucketName}";
            var now = clock.UtcNow.UtcDateTime;
            var amzDate = now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
            var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();

            using var headReq = new HttpRequestMessage(HttpMethod.Head, new Uri(endpoint, _settings.BucketName));
            SignRequest(headReq, "HEAD", path, "", endpoint.Authority, emptyHash, amzDate, dateStamp);
            using var headRes = await httpClient.SendAsync(headReq, ct);
            if (!headRes.IsSuccessStatusCode)
            {
                using var putReq = new HttpRequestMessage(HttpMethod.Put, new Uri(endpoint, _settings.BucketName));
                SignRequest(putReq, "PUT", path, "", endpoint.Authority, emptyHash, amzDate, dateStamp);
                using var putRes = await httpClient.SendAsync(putReq, ct);
                putRes.EnsureSuccessStatusCode();
            }
            _bucketVerified = true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not verify MinIO bucket {BucketName}", _settings.BucketName);
            throw;
        }
    }

    private void SignRequest(HttpRequestMessage req, string method, string canonicalUri, string canonicalQuery, string host, string payloadHash, string amzDate, string dateStamp)
    {
        var scope = $"{dateStamp}/{_settings.Region}/s3/aws4_request";
        var canonicalHeaders = $"host:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"{method}\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Sha256Hex(canonicalRequest)}";
        var signingKey = DeriveSigningKey(_settings.SecretKey, dateStamp, _settings.Region, "s3");
        var signature = Convert.ToHexString(HmacSha256(signingKey, stringToSign)).ToLowerInvariant();

        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        req.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={_settings.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    private string ResolveLocalPath(string safeKey)
    {
        var root = Path.GetFullPath(string.IsNullOrWhiteSpace(_settings.LocalFallbackRoot) ? ".storage" : _settings.LocalFallbackRoot);
        var full = Path.GetFullPath(Path.Combine(root, safeKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid object storage key.");
        return full;
    }

    private static string NormalizeKey(string key)
    {
        var cleaned = (key ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid storage object key.", nameof(key));
        return cleaned;
    }

    private static string EncodeKey(string key)
        => string.Join("/", key.Split('/').Select(Uri.EscapeDataString));

    private static byte[] DeriveSigningKey(string secret, string dateStamp, string region, string service)
    {
        var kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secret), dateStamp);
        var kRegion = HmacSha256(kDate, region);
        var kService = HmacSha256(kRegion, service);
        return HmacSha256(kService, "aws4_request");
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static string Sha256Hex(string data)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
}
