using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Repositories;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.HostedGit;

public sealed class ForgejoHostedGitService(HttpClient httpClient, IOptions<ForgejoSettings> settings) : IHostedGitService
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxBlobBytes = 512 * 1024;
    private readonly ForgejoSettings _settings = settings.Value;
    public bool IsConfigured => _settings.Enabled && _settings.HasSafeEndpoints && !string.IsNullOrWhiteSpace(_settings.ApiToken);

    public async Task<long> EnsureWebhookAsync(string providerId, long? managedHookId, CancellationToken cancellationToken)
    {
        if (!_settings.HasSafeWebhook || _settings.WebhookSecret.Length < 32) throw new HostedGitException("FORGEJO_WEBHOOK_NOT_CONFIGURED");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var candidates = new List<long>();
        for (var page = 1; page <= 20; page++)
        {
            using var hooks = await SendAsync(HttpMethod.Get, $"{route}/hooks?page={page}&limit=100", null, cancellationToken);
            foreach (var hook in hooks.RootElement.EnumerateArray())
                if (hook.GetProperty("id").GetInt64() == managedHookId ||
                    hook.GetProperty("type").GetString() == "forgejo" && hook.GetProperty("config").GetProperty("url").GetString() == _settings.WebhookUrl)
                    candidates.Add(hook.GetProperty("id").GetInt64());
            if (hooks.RootElement.GetArrayLength() < 100) break;
            if (page == 20) throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");
        }
        var body = new
        {
            type = "forgejo",
            active = true,
            events = new[]
            {
                "push",
                "create",
                "delete",
                "repository",
                "pull_request",
                "pull_request_review_approved",
                "pull_request_review_rejected",
                "pull_request_review_comment"
            },
            config = new { url = _settings.WebhookUrl, content_type = "json", secret = _settings.WebhookSecret, http_method = "POST" }
        };
        var id = candidates.FirstOrDefault();
        // Always patch the secret so rotations and uncertain create outcomes converge.
        using var written = await SendAsync(id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            id == 0 ? $"{route}/hooks" : $"{route}/hooks/{id}", body, cancellationToken);
        id = written.RootElement.GetProperty("id").GetInt64();
        using var verified = await SendAsync(HttpMethod.Get, $"{route}/hooks/{id}", null, cancellationToken);
        var value = verified.RootElement;
        if (!value.GetProperty("active").GetBoolean() || value.GetProperty("type").GetString() != "forgejo" ||
            value.GetProperty("config").GetProperty("url").GetString() != _settings.WebhookUrl ||
            value.GetProperty("config").GetProperty("content_type").GetString() != "json" ||
            !value.GetProperty("events").EnumerateArray().Any(e => e.GetString() == "push"))
            throw new HostedGitException("FORGEJO_WEBHOOK_UNCONFIRMED", true);
        foreach (var duplicate in candidates.Where(existing => existing != id))
        { using var removed = await SendAsync(HttpMethod.Delete, $"{route}/hooks/{duplicate}", null, cancellationToken); }
        return id;
    }

    public async Task<ForgejoUserDto> VerifyIdentityAsync(string personalToken, CancellationToken cancellationToken)
    {
        if (personalToken.Length is < 20 or > 1000 || personalToken.Any(char.IsWhiteSpace))
            throw new HostedGitException("FORGEJO_IDENTITY_INVALID");
        using var identity = await SendAsync(HttpMethod.Get, "api/v1/user", null, cancellationToken, personalToken);
        using var service = await SendAsync(HttpMethod.Get, "api/v1/user", null, cancellationToken);
        if (identity.RootElement.GetProperty("is_admin").GetBoolean() || identity.RootElement.GetProperty("id").GetInt64() == service.RootElement.GetProperty("id").GetInt64())
            throw new HostedGitException("FORGEJO_IDENTITY_INVALID");
        return new(identity.RootElement.GetProperty("id").GetInt64(), identity.RootElement.GetProperty("login").GetString()!);
    }

    public async Task<IReadOnlyList<ForgejoCollaboratorDto>> CollaboratorsAsync(string providerId, CancellationToken cancellationToken)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var result = new List<ForgejoCollaboratorDto>();
        for (var page = 1; page <= 100; page++)
        {
            using var doc = await SendAsync(HttpMethod.Get, $"{route}/collaborators?page={page}&limit=100", null, cancellationToken);
            foreach (var user in doc.RootElement.EnumerateArray())
            {
                var login = user.GetProperty("login").GetString()!;
                using var permission = await SendAsync(HttpMethod.Get, $"{route}/collaborators/{E(login)}/permission", null, cancellationToken);
                var effective = permission.RootElement.GetProperty("permission").GetString();
                if (effective is not ("read" or "write" or "admin")) throw new HostedGitException("FORGEJO_RESPONSE_INVALID");
                result.Add(new(user.GetProperty("id").GetInt64(), login, effective));
            }
            if (doc.RootElement.GetArrayLength() < 100) return result;
        }
        throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");
    }

    public async Task SetCollaboratorAsync(string providerId, long userId, string login, string? permission, CancellationToken cancellationToken)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        if (permission is not null)
        {
            // A renamed or recycled login is never sufficient evidence for a grant.
            using var user = await SendAsync(HttpMethod.Get, $"api/v1/users/{E(login)}", null, cancellationToken);
            if (user.RootElement.GetProperty("id").GetInt64() != userId) throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");
        }
        using var result = await SendAsync(permission is null ? HttpMethod.Delete : HttpMethod.Put,
            $"{route}/collaborators/{E(login)}", permission is null ? null : new { permission }, cancellationToken);
    }

    public async Task<HostedRepositoryProvisionResult> ProvisionAsync(HostedRepositoryProvisionRequest request, CancellationToken cancellationToken = default)
    {
        if (!request.IsPrivate || request.ProvisionIdentity is not { Length: 32 } || !RepositoryInput.ValidBranch(request.DefaultBranch))
            throw new HostedGitException("REPOSITORY_PROVISION_FAILED");
        using var user = await SendAsync(HttpMethod.Get, "api/v1/user", null, cancellationToken);
        if (user.RootElement.GetProperty("is_admin").GetBoolean()) throw new HostedGitException("FORGEJO_SERVICE_ACCOUNT_INVALID");
        var owner = user.RootElement.GetProperty("login").GetString()!;
        var route = $"api/v1/repos/{E(owner)}/{E(request.Name)}";
        var marker = $"GodForge managed repository: {request.ProvisionIdentity}";
        JsonDocument? result = await SendOptionalAsync(route, cancellationToken);
        if (result is null)
        {
            try
            {
                result = await SendAsync(HttpMethod.Post, "api/v1/user/repos", new
                {
                    name = request.Name,
                    description = marker,
                    @private = true,
                    default_branch = request.DefaultBranch,
                    auto_init = true
                }, cancellationToken);
            }
            catch (HostedGitException exception) when (exception.Code == "REPOSITORY_ALREADY_CONNECTED")
            {
                result = await SendAsync(HttpMethod.Get, route, null, cancellationToken);
            }
        }
        using (result)
        {
            var repo = result.RootElement;
            if (repo.GetProperty("description").GetString() != marker || !repo.GetProperty("private").GetBoolean() ||
                repo.GetProperty("owner").GetProperty("id").GetInt64() != user.RootElement.GetProperty("id").GetInt64())
                throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");
            var id = repo.GetProperty("id").GetInt64();
            if (id <= 0) throw new HostedGitException("FORGEJO_RESPONSE_INVALID");
            var web = new Uri(new Uri(_settings.PublicUrl.TrimEnd('/') + "/"), $"{E(owner)}/{E(request.Name)}").AbsoluteUri;
            return new(id.ToString(CultureInfo.InvariantCulture), web + ".git", web, request.DefaultBranch);
        }
    }

    public async Task<HostedRepositoryProvisionResult?> FindOwnedRepositoryAsync(string provisionIdentity, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || provisionIdentity is not { Length: 32 })
            return null;

        using var user = await SendAsync(HttpMethod.Get, "api/v1/user", null, cancellationToken);
        if (user.RootElement.GetProperty("is_admin").GetBoolean())
            throw new HostedGitException("FORGEJO_SERVICE_ACCOUNT_INVALID");

        var ownerId = user.RootElement.GetProperty("id").GetInt64();
        var owner = user.RootElement.GetProperty("login").GetString()!;
        var marker = $"GodForge managed repository: {provisionIdentity}";

        for (var page = 1; page <= 20; page++)
        {
            using var doc = await SendAsync(HttpMethod.Get, $"api/v1/user/repos?page={page}&limit=100", null, cancellationToken);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var repo in doc.RootElement.EnumerateArray())
            {
                var description = repo.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;
                var isPrivate = repo.TryGetProperty("private", out var privProp) && privProp.GetBoolean();
                var repoOwnerId = repo.TryGetProperty("owner", out var ownerProp) && ownerProp.TryGetProperty("id", out var ownerIdProp)
                    ? ownerIdProp.GetInt64()
                    : 0;
                if (!isPrivate || repoOwnerId != ownerId || !string.Equals(description, marker, StringComparison.Ordinal))
                    continue;

                var id = repo.GetProperty("id").GetInt64();
                var repoName = repo.GetProperty("name").GetString()!;
                var defaultBranch = repo.TryGetProperty("default_branch", out var br) && !string.IsNullOrWhiteSpace(br.GetString())
                    ? br.GetString()!
                    : "main";
                var web = new Uri(new Uri(_settings.PublicUrl.TrimEnd('/') + "/"), $"{E(owner)}/{E(repoName)}").AbsoluteUri;
                return new HostedRepositoryProvisionResult(id.ToString(CultureInfo.InvariantCulture), web + ".git", web, defaultBranch);
            }

            if (doc.RootElement.GetArrayLength() < 100)
                return null;
        }

        return null;
    }

    public string? BuildSshCloneUrl(string cloneUrl)
    {
        if (_settings.SshPort <= 0 || !Uri.TryCreate(cloneUrl, UriKind.Absolute, out var uri))
            return null;

        var host = !string.IsNullOrWhiteSpace(_settings.SshHost) ? _settings.SshHost.Trim() : uri.Host;
        var path = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return $"ssh://git@{host}:{_settings.SshPort}/{path}";
    }

    public async Task<IReadOnlyList<RepositoryBranchDto>> BranchesAsync(string providerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var (route, defaultBranch) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/branches?page={page}&limit={pageSize}", null, cancellationToken);
        if (doc.RootElement.ValueKind == JsonValueKind.Null) return [];
        return doc.RootElement.EnumerateArray().Select(b => new RepositoryBranchDto(
            b.GetProperty("name").GetString()!, b.GetProperty("commit").GetProperty("id").GetString()!,
            b.GetProperty("name").GetString() == defaultBranch, b.TryGetProperty("protected", out var p) && p.GetBoolean())).ToArray();
    }

    public async Task<IReadOnlyList<RepositoryCommitDto>> CommitsAsync(string providerId, string branch, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (!RepositoryInput.ValidBranch(branch)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/commits?sha={E(branch)}&page={page}&limit={pageSize}", null, cancellationToken);
        if (doc.RootElement.ValueKind == JsonValueKind.Null) return [];
        return doc.RootElement.EnumerateArray().Select(c =>
        {
            var sha = c.GetProperty("sha").GetString()!;
            var commit = c.GetProperty("commit");
            var author = commit.GetProperty("author");
            long? providerAuthorId = null;
            string? providerAuthorLogin = null;
            if (c.TryGetProperty("author", out var providerAuthor) && providerAuthor.ValueKind == JsonValueKind.Object)
            {
                if (providerAuthor.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt64(out var parsedId) && parsedId > 0)
                    providerAuthorId = parsedId;
                if (providerAuthor.TryGetProperty("login", out var loginProp) && loginProp.ValueKind == JsonValueKind.String)
                    providerAuthorLogin = loginProp.GetString();
            }
            return new RepositoryCommitDto(sha, sha[..Math.Min(8, sha.Length)], commit.GetProperty("message").GetString()!,
                author.GetProperty("name").GetString()!, author.GetProperty("date").GetDateTimeOffset(),
                c.GetProperty("parents").EnumerateArray().Select(p => p.GetProperty("sha").GetString()!).ToArray(),
                commit.GetProperty("tree").GetProperty("sha").GetString()!, author.GetProperty("email").GetString()!,
                providerAuthorId, providerAuthorLogin);
        }).ToArray();
    }

    public async Task<RepositoryTreeDto> TreeAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken)
    {
        ValidateTreeInput(commitSha, path, true);
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var treeSha = commitSha;
        if (path.Length > 0)
        {
            foreach (var segment in path.Split('/'))
            {
                using var parent = await ReadTreeAsync(route, treeSha, cancellationToken);
                var entry = parent.RootElement.GetProperty("tree").EnumerateArray().FirstOrDefault(e => e.GetProperty("path").GetString() == segment);
                if (entry.ValueKind == JsonValueKind.Undefined || entry.GetProperty("type").GetString() != "tree")
                    throw new HostedGitException("REPOSITORY_PATH_INVALID");
                treeSha = entry.GetProperty("sha").GetString()!;
            }
        }
        using var doc = await ReadTreeAsync(route, treeSha, cancellationToken);
        return new(commitSha, doc.RootElement.GetProperty("tree").EnumerateArray().Select(e =>
        {
            var name = e.GetProperty("path").GetString()!;
            var mode = e.GetProperty("mode").GetString();
            var type = mode is "120000" or "160000" ? "unsupported" : e.GetProperty("type").GetString()!;
            return new RepositoryTreeEntryDto(name, path.Length == 0 ? name : path + "/" + name, type,
                e.TryGetProperty("size", out var size) ? size.GetInt64() : 0, e.GetProperty("sha").GetString()!);
        }).ToArray());
    }

    public async Task<RepositoryBlobDto> BlobAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken)
    {
        ValidateTreeInput(commitSha, path, false);
        var slash = path.LastIndexOf('/');
        var tree = await TreeAsync(providerId, commitSha, slash < 0 ? "" : path[..slash], cancellationToken);
        var entry = tree.Entries.FirstOrDefault(e => e.Path == path);
        if (entry is null || entry.Type != "blob") throw new HostedGitException("REPOSITORY_PATH_INVALID");
        if (entry.Size > MaxBlobBytes) throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/git/blobs/{E(entry.Sha)}", null, cancellationToken);
        var root = doc.RootElement;
        if (root.GetProperty("size").GetInt64() > MaxBlobBytes || root.GetProperty("encoding").GetString() != "base64")
            throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(root.GetProperty("content").GetString()!); }
        catch (FormatException) { throw new HostedGitException("FORGEJO_RESPONSE_INVALID"); }
        if (bytes.Length > MaxBlobBytes) throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");
        if (bytes.Any(b => b == 0 || b < 9 || b is > 13 and < 32)) throw new HostedGitException("REPOSITORY_BINARY_FILE");
        try { return new(commitSha, path, new UTF8Encoding(false, true).GetString(bytes), bytes.Length); }
        catch (DecoderFallbackException) { throw new HostedGitException("REPOSITORY_BINARY_FILE"); }
    }

    public async Task<RepositoryRawBlobDto> RawBlobAsync(string providerId, string commitSha, string path, int maxBytes, CancellationToken cancellationToken)
    {
        ValidateTreeInput(commitSha, path, false);
        var cap = Math.Clamp(maxBytes, 1024, 25 * 1024 * 1024);
        var slash = path.LastIndexOf('/');
        var tree = await TreeAsync(providerId, commitSha, slash < 0 ? "" : path[..slash], cancellationToken);
        var entry = tree.Entries.FirstOrDefault(e => e.Path == path);
        if (entry is null || entry.Type != "blob") throw new HostedGitException("REPOSITORY_PATH_INVALID");
        if (entry.Size > cap) throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var encodedPath = string.Join('/', path.Split('/').Select(E));
        var bytes = await SendRawBytesAsync($"{route}/raw/{encodedPath}?ref={E(commitSha)}", cap, cancellationToken);
        return new RepositoryRawBlobDto(commitSha, path, entry.Sha, bytes.Length, bytes);
    }

    private async Task<byte[]> SendRawBytesAsync(string route, int maxBytes, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new HostedGitException("FORGEJO_NOT_CONFIGURED");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
        using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(_settings.BaseUrl.TrimEnd('/') + "/"), route));
        message.Headers.Authorization = new AuthenticationHeaderValue("token", _settings.ApiToken);
        try
        {
            using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new HostedGitException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "REPOSITORY_PROVIDER_NOT_FOUND",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "REPOSITORY_PERMISSION_DENIED",
                    _ => "FORGEJO_UNAVAILABLE"
                }, (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests);

            if (response.Content.Headers.ContentLength > maxBytes)
                throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    throw new HostedGitException("REPOSITORY_BLOB_TOO_LARGE");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new HostedGitException("FORGEJO_UNAVAILABLE", true); }
        catch (HttpRequestException) { throw new HostedGitException("FORGEJO_UNAVAILABLE", true); }
    }

    private async Task<JsonDocument> ReadTreeAsync(string route, string sha, CancellationToken cancellationToken)
    {
        var doc = await SendAsync(HttpMethod.Get, $"{route}/git/trees/{E(sha)}?recursive=false&per_page=1001", null, cancellationToken);
        if (doc.RootElement.GetProperty("tree").GetArrayLength() > 1000 || doc.RootElement.TryGetProperty("truncated", out var t) && t.GetBoolean())
        {
            doc.Dispose();
            throw new HostedGitException("REPOSITORY_TREE_TOO_LARGE");
        }
        return doc;
    }

    public async Task<(string OwnerName, string RepositoryName)> ResolveIdentityAsync(string providerId, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var segments = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // route is api/v1/repos/{owner}/{name}
        return (segments[^2], segments[^1]);
    }

    private async Task<(string Route, string DefaultBranch)> ResolveAsync(string providerId, CancellationToken cancellationToken)
    {
        if (!long.TryParse(providerId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new HostedGitException("REPOSITORY_NOT_CONNECTED");
        using var doc = await SendAsync(HttpMethod.Get, $"api/v1/repositories/{id}", null, cancellationToken);
        var root = doc.RootElement;
        if (root.GetProperty("id").GetInt64() != id) throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");
        return ($"api/v1/repos/{E(root.GetProperty("owner").GetProperty("login").GetString()!)}/{E(root.GetProperty("name").GetString()!)}",
            root.GetProperty("default_branch").GetString()!);
    }

    private static void ValidateTreeInput(string sha, string path, bool allowEmpty)
    {
        if (!RepositoryInput.ValidSha(sha)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        if (!RepositoryInput.ValidPath(path, allowEmpty)) throw new HostedGitException("REPOSITORY_PATH_INVALID");
    }

    private async Task<JsonDocument?> SendOptionalAsync(string route, CancellationToken cancellationToken)
    {
        try { return await SendAsync(HttpMethod.Get, route, null, cancellationToken); }
        catch (HostedGitException e) when (e.Code == "REPOSITORY_PROVIDER_NOT_FOUND") { return null; }
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string route, object? body, CancellationToken cancellationToken, string? personalToken = null)
    {
        if (!IsConfigured) throw new HostedGitException("FORGEJO_NOT_CONFIGURED");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
        using var message = new HttpRequestMessage(method, new Uri(new Uri(_settings.BaseUrl.TrimEnd('/') + "/"), route));
        message.Headers.Authorization = new AuthenticationHeaderValue("token", personalToken ?? _settings.ApiToken);
        if (body is not null) message.Content = JsonContent.Create(body);
        try
        {
            using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (method == HttpMethod.Get && route.Contains("/commits?", StringComparison.Ordinal) && response.StatusCode == HttpStatusCode.Conflict)
                return JsonDocument.Parse("[]");
            if (response.StatusCode == HttpStatusCode.NoContent) return JsonDocument.Parse("{}");
            if (!response.IsSuccessStatusCode)
            {
                if (route.Contains("/pulls/", StringComparison.Ordinal) && route.EndsWith("/merge", StringComparison.Ordinal))
                {
                    var errSnippet = string.Empty;
                    try
                    {
                        var raw = await response.Content.ReadAsStringAsync(timeout.Token);
                        errSnippet = raw.Length > 512 ? raw[..512] : raw;
                    }
                    catch
                    {
                        // Ignore unreadable error body; fail closed below.
                    }

                    if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed ||
                        errSnippet.Contains("head out of date", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new HostedGitException("PULL_REQUEST_HEAD_MISMATCH");
                    }

                    if (response.StatusCode == HttpStatusCode.MethodNotAllowed)
                    {
                        if (errSnippet.Contains("try again later", StringComparison.OrdinalIgnoreCase))
                            throw new HostedGitException("PULL_REQUEST_MERGEABILITY_CHECKING", true);

                        throw new HostedGitException("PULL_REQUEST_MERGE_BLOCKED");
                    }
                }
                throw new HostedGitException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "REPOSITORY_PROVIDER_NOT_FOUND",
                    HttpStatusCode.Conflict => "REPOSITORY_ALREADY_CONNECTED",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "REPOSITORY_PERMISSION_DENIED",
                    _ => "FORGEJO_UNAVAILABLE"
                }, (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests);
            }
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");
                buffer.Write(chunk, 0, read);
            }
            if (buffer.Length == 0) return JsonDocument.Parse("{}");
            return JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new HostedGitException("FORGEJO_UNAVAILABLE", true); }
        catch (HttpRequestException) { throw new HostedGitException("FORGEJO_UNAVAILABLE", true); }
        catch (JsonException) { throw new HostedGitException("FORGEJO_RESPONSE_INVALID"); }
    }

    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<bool> ProtectionAsync(string providerId, string branch, bool? enabled, CancellationToken cancellationToken)
    {
        if (!RepositoryInput.ValidBranch(branch)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var rule = $"{route}/branch_protections/{E(branch)}";
        using var current = await SendOptionalAsync(rule, cancellationToken);
        if (enabled is null)
        {
            if (current is null) return false;
            // Verify branch protection genuinely restricts direct pushes (enable_push == false) rather than an empty permissive rule.
            return !current.RootElement.TryGetProperty("enable_push", out var ep) || !ep.GetBoolean();
        }
        if (enabled.Value)
        {
            using var write = await SendAsync(current is null ? HttpMethod.Post : HttpMethod.Patch,
                current is null ? $"{route}/branch_protections" : rule,
                new
                {
                    rule_name = branch,
                    enable_push = false,
                    enable_push_whitelist = false,
                    enable_force_push = false,
                    block_on_rejected_reviews = true,
                    dismiss_stale_approvals = true,
                    apply_to_admins = false
                }, cancellationToken);
        }
        else if (current is not null) { using var deleted = await SendAsync(HttpMethod.Delete, rule, null, cancellationToken); }
        using var verified = await SendOptionalAsync(rule, cancellationToken);
        if ((verified is not null) != enabled.Value) throw new HostedGitException("FORGEJO_RECONCILIATION_INCOMPLETE", true);
        if (verified is not null && verified.RootElement.TryGetProperty("enable_push", out var verifyPush) && verifyPush.GetBoolean())
            throw new HostedGitException("FORGEJO_RECONCILIATION_INCOMPLETE");
        return enabled.Value;
    }

    public async Task<ProviderBranchProtectionStatus> SyncBranchProtectionPolicyAsync(
        string providerId,
        string branch,
        ProviderBranchProtectionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        if (!RepositoryInput.ValidBranch(branch)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var rule = $"{route}/branch_protections/{E(branch)}";

        string? serviceLogin = null;
        if (policy.RestrictMergeToServiceAccount)
        {
            using var me = await SendAsync(HttpMethod.Get, "api/v1/user", null, cancellationToken);
            serviceLogin = me.RootElement.TryGetProperty("login", out var l) && l.ValueKind == JsonValueKind.String
                ? l.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(serviceLogin))
            {
                // Fail closed: never disable or skip merge whitelist protection when service account cannot be identified.
                return new ProviderBranchProtectionStatus(
                    Verified: false,
                    DirectPushBlocked: false,
                    ForcePushBlocked: false,
                    RequiredApprovals: 0,
                    DismissStaleApprovals: false,
                    BlockOnRejectedReviews: false,
                    MergeWhitelistEnforced: false,
                    Detail: "Required Forgejo service account login could not be identified; failing closed.",
                    MergeWhitelistUsernames: [],
                    ApplyToAdmins: false,
                    AdminExceptionNote: "Verification aborted before rule synchronization because service account identity could not be confirmed.");
            }
        }

        using var current = await SendOptionalAsync(rule, cancellationToken);
        var requiredApprovals = Math.Clamp(policy.RequiredApprovals, 0, 10);
        var enforceMergeWhitelist = policy.RestrictMergeToServiceAccount;

        using var write = await SendAsync(
            current is null ? HttpMethod.Post : HttpMethod.Patch,
            current is null ? $"{route}/branch_protections" : rule,
            new
            {
                rule_name = branch,
                enable_push = !policy.BlockDirectPush,
                enable_push_whitelist = false,
                enable_force_push = false,
                required_approvals = requiredApprovals,
                dismiss_stale_approvals = policy.DismissStaleApprovals,
                block_on_rejected_reviews = policy.BlockOnRejectedReviews,
                enable_merge_whitelist = enforceMergeWhitelist,
                merge_whitelist_usernames = enforceMergeWhitelist ? new[] { serviceLogin! } : Array.Empty<string>(),
                merge_whitelist_teams = Array.Empty<string>(),
                apply_to_admins = false
            },
            cancellationToken);

        // Read back authoritative rule from Forgejo and strictly verify every field and membership before claiming protection.
        // Missing response fields are NEVER treated as confirmed protection.
        using var verifiedDoc = await SendOptionalAsync(rule, cancellationToken);
        if (verifiedDoc is null)
        {
            return new ProviderBranchProtectionStatus(
                Verified: false, DirectPushBlocked: false, ForcePushBlocked: false, RequiredApprovals: 0,
                DismissStaleApprovals: false, BlockOnRejectedReviews: false, MergeWhitelistEnforced: false,
                Detail: "Branch protection rule was not present on Forgejo read-back.",
                MergeWhitelistUsernames: [], ApplyToAdmins: false);
        }

        static bool TryReadExplicitBool(JsonElement obj, string name, out bool value)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = prop.GetBoolean();
                return true;
            }
            value = false;
            return false;
        }

        static bool TryReadExplicitInt(JsonElement obj, string name, out int value)
        {
            if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
                return true;
            value = -1;
            return false;
        }

        static bool TryReadStringArray(JsonElement obj, string name, out List<string> values)
        {
            values = [];
            if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) return false;
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) values.Add(s);
            }
            return true;
        }

        var root = verifiedDoc.RootElement;
        var hasEnablePush = TryReadExplicitBool(root, "enable_push", out var enablePushVal);
        var hasEnablePushWhitelist = TryReadExplicitBool(root, "enable_push_whitelist", out var enablePushWhitelistVal);
        var pushDeployKeysAllowed = TryReadExplicitBool(root, "push_whitelist_deploy_keys", out var pdkVal) && pdkVal;
        var directPushBlocked = hasEnablePush && !enablePushVal &&
                                (!hasEnablePushWhitelist || !enablePushWhitelistVal) &&
                                !pushDeployKeysAllowed;

        // Forgejo 15 omits `enable_force_push` on read-back when `enable_push == false` (blocking all pushes including force-push).
        // If `enable_force_push` IS present, require it to be explicitly false; if absent, require `directPushBlocked` to be explicitly confirmed.
        var hasEnableForcePush = TryReadExplicitBool(root, "enable_force_push", out var enableForcePushVal);
        var forcePushBlocked = hasEnableForcePush ? !enableForcePushVal : directPushBlocked;

        var hasRequiredApprovals = TryReadExplicitInt(root, "required_approvals", out var actualApprovals);
        var hasDismissStale = TryReadExplicitBool(root, "dismiss_stale_approvals", out var actualDismissStale);
        var hasBlockRejected = TryReadExplicitBool(root, "block_on_rejected_reviews", out var actualBlockRejected);
        var hasEnableMergeWhitelist = TryReadExplicitBool(root, "enable_merge_whitelist", out var actualMergeWhitelistFlag);
        var hasMergeWhitelistUsers = TryReadStringArray(root, "merge_whitelist_usernames", out var actualMergeWhitelistUsers);

        var mergeWhitelistTeamsEmpty = true;
        if (root.TryGetProperty("merge_whitelist_teams", out var teamsProp) && teamsProp.ValueKind != JsonValueKind.Null)
        {
            mergeWhitelistTeamsEmpty = teamsProp.ValueKind == JsonValueKind.Array && teamsProp.GetArrayLength() == 0;
        }

        // Verify actual merge whitelist membership matches ONLY the GodForge service account (not merely the boolean flag).
        var actualMergeWhitelistVerified =
            hasEnableMergeWhitelist &&
            actualMergeWhitelistFlag &&
            hasMergeWhitelistUsers &&
            actualMergeWhitelistUsers.Count == 1 &&
            !string.IsNullOrWhiteSpace(serviceLogin) &&
            string.Equals(actualMergeWhitelistUsers[0], serviceLogin, StringComparison.OrdinalIgnoreCase) &&
            mergeWhitelistTeamsEmpty;

        var hasApplyToAdmins = TryReadExplicitBool(root, "apply_to_admins", out var applyToAdmins);
        var adminExceptionNote = hasApplyToAdmins && applyToAdmins
            ? "Forgejo branch protection applies to repository administrators (apply_to_admins=true)."
            : "Documented administrator exception: Forgejo repository/site administrators are exempt from branch protection (apply_to_admins=false); all non-admin collaborators are restricted to GodForge's merge gateway.";

        var matches =
            (!policy.BlockDirectPush || directPushBlocked) &&
            forcePushBlocked &&
            hasRequiredApprovals && actualApprovals == requiredApprovals &&
            hasDismissStale && actualDismissStale == policy.DismissStaleApprovals &&
            hasBlockRejected && actualBlockRejected == policy.BlockOnRejectedReviews &&
            (!enforceMergeWhitelist || actualMergeWhitelistVerified);

        var mismatchReasons = new List<string>();
        if (policy.BlockDirectPush && !directPushBlocked) mismatchReasons.Add("direct_push_not_confirmed_blocked");
        if (!forcePushBlocked) mismatchReasons.Add("force_push_not_confirmed_blocked");
        if (!hasRequiredApprovals || actualApprovals != requiredApprovals) mismatchReasons.Add($"required_approvals_mismatch(expected={requiredApprovals},actual={(hasRequiredApprovals ? actualApprovals.ToString(CultureInfo.InvariantCulture) : "missing")})");
        if (!hasDismissStale || actualDismissStale != policy.DismissStaleApprovals) mismatchReasons.Add("dismiss_stale_approvals_mismatch");
        if (!hasBlockRejected || actualBlockRejected != policy.BlockOnRejectedReviews) mismatchReasons.Add("block_on_rejected_reviews_mismatch");
        if (enforceMergeWhitelist && !actualMergeWhitelistVerified) mismatchReasons.Add($"merge_whitelist_membership_mismatch(expected=[{serviceLogin}],actual=[{string.Join(",", actualMergeWhitelistUsers)}],teamsEmpty={mergeWhitelistTeamsEmpty})");

        return new ProviderBranchProtectionStatus(
            Verified: matches,
            DirectPushBlocked: directPushBlocked,
            ForcePushBlocked: forcePushBlocked,
            RequiredApprovals: hasRequiredApprovals ? actualApprovals : 0,
            DismissStaleApprovals: hasDismissStale && actualDismissStale,
            BlockOnRejectedReviews: hasBlockRejected && actualBlockRejected,
            MergeWhitelistEnforced: actualMergeWhitelistVerified,
            Detail: matches
                ? $"Forgejo branch protection verified on '{branch}' (directPushBlocked={directPushBlocked}, requiredApprovals={actualApprovals}, dismissStale={actualDismissStale}, mergeWhitelist=[{string.Join(",", actualMergeWhitelistUsers)}], applyToAdmins={applyToAdmins})."
                : $"Forgejo branch protection read-back mismatch on '{branch}': {string.Join("; ", mismatchReasons)}.",
            MergeWhitelistUsernames: actualMergeWhitelistUsers,
            ApplyToAdmins: hasApplyToAdmins && applyToAdmins,
            AdminExceptionNote: adminExceptionNote);
    }

    public async Task<RepositoryBranchDto> CreateBranchAsync(string providerId, string newBranchName, string baseRefOrSha, CancellationToken cancellationToken = default)
    {
        if (!RepositoryInput.ValidBranch(newBranchName)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        if (!RepositoryInput.ValidBranch(baseRefOrSha) && !RepositoryInput.ValidSha(baseRefOrSha))
            throw new HostedGitException("REPOSITORY_REF_INVALID");

        var (route, defaultBranch) = await ResolveAsync(providerId, cancellationToken);
        try
        {
            using var doc = await SendAsync(HttpMethod.Post, $"{route}/branches", new
            {
                new_branch_name = newBranchName.Trim(),
                old_ref_name = baseRefOrSha.Trim()
            }, cancellationToken);

            var root = doc.RootElement;
            var name = root.GetProperty("name").GetString()!;
            var sha = root.GetProperty("commit").GetProperty("id").GetString()!;
            var isProtected = root.TryGetProperty("protected", out var p) && p.GetBoolean();
            return new RepositoryBranchDto(name, sha, string.Equals(name, defaultBranch, StringComparison.Ordinal), isProtected);
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_ALREADY_CONNECTED")
        {
            throw new HostedGitException("BRANCH_ALREADY_EXISTS");
        }
    }

    public async Task DeleteBranchAsync(string providerId, string branchName, CancellationToken cancellationToken = default)
    {
        if (!RepositoryInput.ValidBranch(branchName)) throw new HostedGitException("REPOSITORY_REF_INVALID");
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var _ = await SendAsync(HttpMethod.Delete, $"{route}/branches/{E(branchName.Trim())}", null, cancellationToken);
    }

    public async Task<ProviderCompareResultDto?> CompareRefsAsync(string providerId, string baseRef, string headRef, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendOptionalAsync($"{route}/compare/{E(baseRef)}...{E(headRef)}", cancellationToken);
        if (doc is null) return null;

        var root = doc.RootElement;
        var totalCommits = root.TryGetProperty("total_commits", out var tc) && tc.ValueKind == JsonValueKind.Number ? tc.GetInt32() : 0;
        var files = new List<ProviderPullRequestFileDto>();
        if (root.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in filesEl.EnumerateArray())
            {
                files.Add(ParsePrFile(f));
            }
        }

        // Also query reverse count best-effort for behindBy.
        int behindBy = 0;
        try
        {
            using var rev = await SendOptionalAsync($"{route}/compare/{E(headRef)}...{E(baseRef)}", cancellationToken);
            if (rev is not null && rev.RootElement.TryGetProperty("total_commits", out var bt) && bt.ValueKind == JsonValueKind.Number)
                behindBy = bt.GetInt32();
        }
        catch (HostedGitException) { }

        return new ProviderCompareResultDto(totalCommits, behindBy, totalCommits, files);
    }

    public async Task<string?> GetRawCompareDiffAsync(string providerId, string baseRef, string headRef, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        try
        {
            var bytes = await SendRawBytesAsync($"{route}/compare/{E(baseRef)}...{E(headRef)}.diff", 2 * 1024 * 1024, cancellationToken);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_PROVIDER_NOT_FOUND")
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ProviderPullRequestDto>> ListPullRequestsAsync(string providerId, string state, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var normalizedState = state is "open" or "closed" or "all" ? state : "all";
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/pulls?state={normalizedState}&page={Math.Max(1, page)}&limit={Math.Clamp(pageSize, 1, 50)}", null, cancellationToken);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return doc.RootElement.EnumerateArray().Select(ParsePullRequest).ToArray();
    }

    public async Task<ProviderPullRequestDto?> GetPullRequestAsync(string providerId, long pullRequestNumber, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendOptionalAsync($"{route}/pulls/{pullRequestNumber}", cancellationToken);
        return doc is null ? null : ParsePullRequest(doc.RootElement);
    }

    public async Task<ProviderPullRequestDto> CreatePullRequestAsync(string providerId, ProviderCreatePullRequestRequest request, CancellationToken cancellationToken = default)
    {
        if (!RepositoryInput.ValidBranch(request.HeadBranch) || !RepositoryInput.ValidBranch(request.BaseBranch))
            throw new HostedGitException("REPOSITORY_REF_INVALID");

        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var title = request.IsDraft && !request.Title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase)
            ? "WIP: " + request.Title.Trim()
            : request.Title.Trim();

        using var doc = await SendAsync(HttpMethod.Post, $"{route}/pulls", new
        {
            title,
            body = request.Body ?? string.Empty,
            head = request.HeadBranch.Trim(),
            @base = request.BaseBranch.Trim()
        }, cancellationToken);

        return ParsePullRequest(doc.RootElement);
    }

    public async Task<IReadOnlyList<ProviderPullRequestFileDto>> GetPullRequestFilesAsync(string providerId, long pullRequestNumber, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/pulls/{pullRequestNumber}/files?page={Math.Max(1, page)}&limit={Math.Clamp(pageSize, 1, 100)}", null, cancellationToken);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return doc.RootElement.EnumerateArray().Select(ParsePrFile).ToArray();
    }

    public async Task<IReadOnlyList<RepositoryCommitDto>> GetPullRequestCommitsAsync(string providerId, long pullRequestNumber, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"{route}/pulls/{pullRequestNumber}/commits?page={Math.Max(1, page)}&limit={Math.Clamp(pageSize, 1, 100)}", null, cancellationToken);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return doc.RootElement.EnumerateArray().Select(c =>
        {
            var sha = c.GetProperty("sha").GetString()!;
            var commit = c.GetProperty("commit");
            var author = commit.GetProperty("author");
            long? providerAuthorId = null;
            string? providerAuthorLogin = null;
            if (c.TryGetProperty("author", out var pa) && pa.ValueKind == JsonValueKind.Object)
            {
                if (pa.TryGetProperty("id", out var idp) && idp.TryGetInt64(out var parsedId) && parsedId > 0) providerAuthorId = parsedId;
                if (pa.TryGetProperty("login", out var lp)) providerAuthorLogin = lp.GetString();
            }
            return new RepositoryCommitDto(
                sha,
                sha[..Math.Min(8, sha.Length)],
                commit.GetProperty("message").GetString() ?? string.Empty,
                author.GetProperty("name").GetString() ?? string.Empty,
                author.GetProperty("date").GetDateTimeOffset(),
                c.TryGetProperty("parents", out var pr) && pr.ValueKind == JsonValueKind.Array
                    ? pr.EnumerateArray().Select(p => p.GetProperty("sha").GetString()!).ToArray()
                    : [],
                commit.TryGetProperty("tree", out var tr) && tr.TryGetProperty("sha", out var tsha) ? tsha.GetString() ?? string.Empty : string.Empty,
                author.TryGetProperty("email", out var em) ? em.GetString() ?? string.Empty : string.Empty,
                providerAuthorId,
                providerAuthorLogin);
        }).ToArray();
    }

    public async Task<string> GetPullRequestRawDiffAsync(string providerId, long pullRequestNumber, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var bytes = await SendRawBytesAsync($"{route}/pulls/{pullRequestNumber}.diff", 2 * 1024 * 1024, cancellationToken);
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<long?> SubmitPullRequestReviewAsync(string providerId, long pullRequestNumber, ProviderSubmitReviewRequest request, CancellationToken cancellationToken = default)
    {
        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var eventName = request.EventType.ToUpperInvariant() switch
        {
            "APPROVE" or "APPROVED" => "APPROVED",
            "REQUEST_CHANGES" => "REQUEST_CHANGES",
            _ => "COMMENT"
        };
        using var doc = await SendAsync(HttpMethod.Post, $"{route}/pulls/{pullRequestNumber}/reviews", new
        {
            body = request.Body ?? string.Empty,
            commit_id = request.CommitSha,
            @event = eventName
        }, cancellationToken);

        return doc.RootElement.TryGetProperty("id", out var idProp) && idProp.TryGetInt64(out var id) ? id : null;
    }

    public async Task<ProviderMergePullRequestResult> MergePullRequestAsync(string providerId, long pullRequestNumber, ProviderMergePullRequestRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ExpectedHeadCommitSha) || !RepositoryInput.ValidSha(request.ExpectedHeadCommitSha))
            throw new HostedGitException("PULL_REQUEST_HEAD_SHA_REQUIRED");

        var (route, _) = await ResolveAsync(providerId, cancellationToken);
        var method = request.MergeMethod.Trim().ToLowerInvariant() switch
        {
            "squash" => "squash",
            "rebase" => "rebase",
            "rebase-merge" => "rebase-merge",
            _ => "merge"
        };

        // Bind merge execution to the exact reviewed head commit SHA using Forgejo's native `head_commit_id` conditional merge guard.
        // If Forgejo is still finishing asynchronous post-push mergeability checks ("Please try again later"), retry cleanly with the
        // EXACT same pinned ExpectedHeadCommitSha so any concurrent push still fails closed with PULL_REQUEST_HEAD_MISMATCH.
        var payload = new
        {
            Do = method,
            MergeTitleField = request.MergeTitle,
            MergeMessageField = request.MergeMessage,
            head_commit_id = request.ExpectedHeadCommitSha.Trim().ToLowerInvariant(),
            delete_branch_after_merge = request.DeleteBranchAfterMerge
        };
        const int maxMergeabilityCheckAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var _ = await SendAsync(HttpMethod.Post, $"{route}/pulls/{pullRequestNumber}/merge", payload, cancellationToken);
                break;
            }
            catch (HostedGitException ex) when (ex.Code == "PULL_REQUEST_MERGEABILITY_CHECKING" && attempt < maxMergeabilityCheckAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300 * attempt), cancellationToken);
            }
        }

        // Read back authoritative merged PR state from provider to get exact merge commit SHA.
        var verified = await GetPullRequestAsync(providerId, pullRequestNumber, cancellationToken);
        if (verified is null || !verified.Merged)
            throw new HostedGitException("FORGEJO_RECONCILIATION_INCOMPLETE", true);

        return new ProviderMergePullRequestResult(true, verified.MergeCommitSha, "Merged via Forgejo.");
    }

    private static ProviderPullRequestDto ParsePullRequest(JsonElement pr)
    {
        var number = pr.GetProperty("number").GetInt64();
        var id = pr.TryGetProperty("id", out var idProp) && idProp.TryGetInt64(out var parsedId) ? parsedId : number;
        var title = pr.GetProperty("title").GetString() ?? string.Empty;
        var body = pr.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;
        var merged = pr.TryGetProperty("merged", out var m) && m.ValueKind == JsonValueKind.True;
        var rawState = pr.TryGetProperty("state", out var st) ? st.GetString() ?? "open" : "open";
        var state = merged ? "merged" : rawState.ToLowerInvariant();
        var isDraft = (pr.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True) ||
            title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase);

        var head = pr.GetProperty("head");
        var @base = pr.GetProperty("base");
        var sourceBranch = head.TryGetProperty("ref", out var hr) ? hr.GetString() ?? string.Empty : string.Empty;
        var headSha = head.TryGetProperty("sha", out var hs) ? hs.GetString() ?? string.Empty : string.Empty;
        var targetBranch = @base.TryGetProperty("ref", out var br) ? br.GetString() ?? string.Empty : string.Empty;
        var baseSha = @base.TryGetProperty("sha", out var bs) ? bs.GetString() ?? string.Empty : string.Empty;
        var mergeSha = pr.TryGetProperty("merge_commit_sha", out var ms) && ms.ValueKind == JsonValueKind.String ? ms.GetString() : null;

        long? authorId = null;
        string? authorLogin = null;
        if (pr.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            if (u.TryGetProperty("id", out var uid) && uid.TryGetInt64(out var parsedUid) && parsedUid > 0) authorId = parsedUid;
            if (u.TryGetProperty("login", out var ulog)) authorLogin = ulog.GetString();
        }

        var htmlUrl = pr.TryGetProperty("html_url", out var url) ? url.GetString() : null;
        bool? mergeable = pr.TryGetProperty("mergeable", out var mg) && mg.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? mg.GetBoolean()
            : null;
        DateTimeOffset? updatedAt = pr.TryGetProperty("updated_at", out var ua) && ua.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ua.GetString(), out var parsedUa) ? parsedUa : null;
        DateTimeOffset? mergedAt = pr.TryGetProperty("merged_at", out var ma) && ma.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ma.GetString(), out var parsedMa) ? parsedMa : null;
        DateTimeOffset? closedAt = pr.TryGetProperty("closed_at", out var ca) && ca.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ca.GetString(), out var parsedCa) ? parsedCa : null;

        return new ProviderPullRequestDto(
            number, id, title, body, state, isDraft, merged,
            sourceBranch, targetBranch, headSha, baseSha, mergeSha,
            authorId, authorLogin, htmlUrl, mergeable, updatedAt, mergedAt, closedAt);
    }

    private static ProviderPullRequestFileDto ParsePrFile(JsonElement f)
    {
        var filename = f.TryGetProperty("filename", out var fn) ? fn.GetString() ?? string.Empty : string.Empty;
        var prev = f.TryGetProperty("previous_filename", out var pf) && pf.ValueKind == JsonValueKind.String ? pf.GetString() : null;
        var status = f.TryGetProperty("status", out var st) ? st.GetString() ?? "modified" : "modified";
        var additions = f.TryGetProperty("additions", out var add) && add.ValueKind == JsonValueKind.Number ? add.GetInt32() : 0;
        var deletions = f.TryGetProperty("deletions", out var del) && del.ValueKind == JsonValueKind.Number ? del.GetInt32() : 0;
        var changes = f.TryGetProperty("changes", out var ch) && ch.ValueKind == JsonValueKind.Number ? ch.GetInt32() : additions + deletions;
        return new ProviderPullRequestFileDto(filename, string.IsNullOrWhiteSpace(prev) ? null : prev, status, additions, deletions, changes);
    }
}
