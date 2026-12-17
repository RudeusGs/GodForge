using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.HostedGit;

public sealed class ForgejoIdentityProvisioner(
    HttpClient httpClient,
    IOptions<ForgejoIdentityProvisioningSettings> settings) : IForgejoIdentityProvisioner
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private readonly ForgejoIdentityProvisioningSettings _settings = settings.Value;

    public bool IsConfigured =>
        _settings.Enabled &&
        _settings.HasSafeEndpoints &&
        !string.IsNullOrWhiteSpace(_settings.AdminApiToken);

    public string? PublicUrl =>
        IsConfigured ? _settings.PublicUrl.TrimEnd('/') : null;

    public async Task<ForgejoUserDto> EnsureUserAsync(
        ForgejoIdentityProvisionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");
        if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProvisionMarker))
            throw new HostedGitException("FORGEJO_IDENTITY_INVALID");

        var baseLogin = BuildBaseLogin(request.DisplayName, request.UserId);
        var emailDomain = string.IsNullOrWhiteSpace(_settings.ManagedEmailDomain)
            ? "users.godforge.local"
            : _settings.ManagedEmailDomain.Trim();
        var fullName = SanitizeFullName(request.DisplayName);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = attempt == 0 ? baseLogin : $"{baseLogin}-{attempt + 1}";

            // 1. Check if candidate already exists; only adopt if ownership marker matches AND non-admin.
            using var existing = await SendOptionalAsync($"api/v1/users/{E(candidate)}", cancellationToken);
            if (existing is not null)
            {
                if (IsOwnedNonAdminUser(existing.RootElement, request.ProvisionMarker, out var owned))
                    return owned;

                // Existing account belongs to someone else — never adopt merely by username/email match.
                continue;
            }

            // 2. Create managed non-admin Forgejo user.
            var managedEmail = $"{candidate}@{emailDomain}";
            var createBody = new
            {
                username = candidate,
                email = managedEmail,
                full_name = fullName,
                password = GenerateRandomPassword(),
                must_change_password = false,
                send_notify = false,
                visibility = "limited",
                source_id = 0,
                restricted = false
            };

            try
            {
                using var created = await SendAsync(HttpMethod.Post, "api/v1/admin/users", createBody, cancellationToken);
                var createdId = created.RootElement.GetProperty("id").GetInt64();
                if (createdId <= 0)
                    throw new HostedGitException("FORGEJO_RESPONSE_INVALID");
            }
            catch (HostedGitException ex) when (ex.Code is "FORGEJO_IDENTITY_CONFLICT" or "REPOSITORY_ALREADY_CONNECTED")
            {
                // Concurrent creation or race: verify whether it carries our marker; otherwise try next suffix.
                using var raced = await SendOptionalAsync($"api/v1/users/{E(candidate)}", cancellationToken);
                if (raced is not null && IsOwnedNonAdminUser(raced.RootElement, request.ProvisionMarker, out var ownedRace))
                    return ownedRace;
                continue;
            }

            // 3. Stamp deterministic ownership marker and enforce non-admin, restricted self-repo policy.
            using var patched = await SendAsync(
                HttpMethod.Patch,
                $"api/v1/admin/users/{E(candidate)}",
                new
                {
                    login_name = candidate,
                    source_id = 0,
                    active = true,
                    admin = false,
                    allow_create_organization = false,
                    allow_git_hook = false,
                    allow_import_local = false,
                    description = request.ProvisionMarker,
                    full_name = fullName,
                    hide_email = true,
                    max_repo_creation = 0,
                    must_change_password = false,
                    restricted = false,
                    visibility = "limited"
                },
                cancellationToken);

            // 4. Read back and verify non-admin + ownership marker before returning Ready.
            using var verified = await SendAsync(HttpMethod.Get, $"api/v1/users/{E(candidate)}", null, cancellationToken);
            if (!IsOwnedNonAdminUser(verified.RootElement, request.ProvisionMarker, out var verifiedUser))
                throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");

            return verifiedUser;
        }

        throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");
    }

    public async Task SetUserActiveAsync(
        string login,
        long providerUserId,
        bool active,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        await VerifyNonAdminIdentityAsync(login, providerUserId, cancellationToken);
        using var _ = await SendAsync(
            HttpMethod.Patch,
            $"api/v1/admin/users/{E(login)}",
            new
            {
                login_name = login,
                source_id = 0,
                active,
                admin = false
            },
            cancellationToken);
    }

    public async Task<IReadOnlyList<GitSshKeyDto>> ListSshKeysAsync(
        string login,
        long providerUserId,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        await VerifyNonAdminIdentityAsync(login, providerUserId, cancellationToken);
        using var doc = await SendAsync(HttpMethod.Get, $"api/v1/users/{E(login)}/keys?limit=100", null, cancellationToken);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        return doc.RootElement.EnumerateArray().Select(ParseSshKey).ToArray();
    }

    public async Task<GitSshKeyDto> AddSshKeyAsync(
        string login,
        long providerUserId,
        string title,
        string publicKey,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        await VerifyNonAdminIdentityAsync(login, providerUserId, cancellationToken);
        try
        {
            using var doc = await SendAsync(
                HttpMethod.Post,
                $"api/v1/admin/users/{E(login)}/keys",
                new { title, key = publicKey, read_only = false },
                cancellationToken);
            return ParseSshKey(doc.RootElement);
        }
        catch (HostedGitException ex) when (ex.Code == "FORGEJO_IDENTITY_CONFLICT")
        {
            throw new HostedGitException("GIT_SSH_KEY_DUPLICATE");
        }
        catch (HostedGitException ex) when (ex.Code == "FORGEJO_VALIDATION_FAILED")
        {
            throw new HostedGitException("GIT_SSH_KEY_INVALID");
        }
    }

    public async Task DeleteSshKeyAsync(
        string login,
        long providerUserId,
        long keyId,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        await VerifyNonAdminIdentityAsync(login, providerUserId, cancellationToken);
        try
        {
            using var _ = await SendAsync(
                HttpMethod.Delete,
                $"api/v1/admin/users/{E(login)}/keys/{keyId}",
                null,
                cancellationToken);
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_PROVIDER_NOT_FOUND")
        {
            throw new HostedGitException("GIT_SSH_KEY_NOT_FOUND");
        }
    }

    public async Task<GitCredentialsDto> RotateGitPasswordAsync(
        string login,
        long providerUserId,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        await VerifyNonAdminIdentityAsync(login, providerUserId, cancellationToken);
        var password = GenerateRandomPassword();
        using var _ = await SendAsync(
            HttpMethod.Patch,
            $"api/v1/admin/users/{E(login)}",
            new
            {
                login_name = login,
                source_id = 0,
                active = true,
                admin = false,
                password,
                must_change_password = false
            },
            cancellationToken);

        return new GitCredentialsDto(login, password);
    }

    private async Task VerifyNonAdminIdentityAsync(string login, long providerUserId, CancellationToken cancellationToken)
    {
        using var user = await SendAsync(HttpMethod.Get, $"api/v1/users/{E(login)}", null, cancellationToken);
        var root = user.RootElement;
        if (root.GetProperty("id").GetInt64() != providerUserId ||
            (root.TryGetProperty("is_admin", out var adminProp) && adminProp.GetBoolean()))
        {
            throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");
        }
    }

    private static bool IsOwnedNonAdminUser(JsonElement root, string marker, out ForgejoUserDto user)
    {
        user = default!;
        var isAdmin = root.TryGetProperty("is_admin", out var adminProp) && adminProp.GetBoolean();
        if (isAdmin)
            return false;

        var description = root.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;
        if (!string.Equals(description?.Trim(), marker, StringComparison.Ordinal))
            return false;

        var id = root.GetProperty("id").GetInt64();
        var login = root.GetProperty("login").GetString();
        if (id <= 0 || string.IsNullOrWhiteSpace(login))
            return false;

        user = new ForgejoUserDto(id, login);
        return true;
    }

    private static GitSshKeyDto ParseSshKey(JsonElement el)
    {
        var id = el.GetProperty("id").GetInt64();
        var title = el.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        var fingerprint = el.TryGetProperty("fingerprint", out var f) ? f.GetString() ?? "" : "";
        var keyType = el.TryGetProperty("key_type", out var kt) ? kt.GetString() ?? "user" : "user";
        var created = el.TryGetProperty("created_at", out var c) && c.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(c.GetString(), out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;
        return new GitSshKeyDto(id, title, fingerprint, keyType, created);
    }

    public static string BuildBaseLogin(string displayName, Guid userId)
    {
        var normalized = NormalizeAsciiSlug(displayName);
        var shortId = userId.ToString("N")[..8];
        if (string.IsNullOrEmpty(normalized))
            return $"gf-u-{userId.ToString("N")[..12]}";
        var prefix = normalized.Length > 16 ? normalized[..16].TrimEnd('-') : normalized;
        if (string.IsNullOrEmpty(prefix))
            return $"gf-u-{userId.ToString("N")[..12]}";
        return $"gf-{prefix}-{shortId}";
    }

    private static string NormalizeAsciiSlug(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var decomposed = input.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastHyphen = true;
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(ch);
            if ((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9'))
            {
                sb.Append(lower);
                lastHyphen = false;
            }
            else if (!lastHyphen)
            {
                sb.Append('-');
                lastHyphen = true;
            }
        }
        return sb.ToString().Trim('-');
    }

    private static string SanitizeFullName(string displayName)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "GodForge User";
        return trimmed.Length <= 80 ? trimmed : trimmed[..80];
    }

    private static string GenerateRandomPassword()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return $"Gf!9aZ{Convert.ToHexString(bytes)}";
    }

    private async Task<JsonDocument?> SendOptionalAsync(string route, CancellationToken cancellationToken)
    {
        try { return await SendAsync(HttpMethod.Get, route, null, cancellationToken); }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_PROVIDER_NOT_FOUND") { return null; }
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new HostedGitException("GIT_IDENTITY_PROVISIONING_DISABLED");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
        using var message = new HttpRequestMessage(method, new Uri(new Uri(_settings.BaseUrl.TrimEnd('/') + "/"), route));
        message.Headers.Authorization = new AuthenticationHeaderValue("token", _settings.AdminApiToken);
        if (body is not null)
            message.Content = JsonContent.Create(body);

        try
        {
            using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NoContent)
                return JsonDocument.Parse("{}");

            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new HostedGitException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "REPOSITORY_PROVIDER_NOT_FOUND",
                    HttpStatusCode.Conflict => "FORGEJO_IDENTITY_CONFLICT",
                    HttpStatusCode.UnprocessableEntity => "FORGEJO_VALIDATION_FAILED",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "FORGEJO_PROVISIONER_UNAUTHORIZED",
                    _ => "FORGEJO_UNAVAILABLE"
                }, status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests);
            }

            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                    throw new HostedGitException("FORGEJO_RESPONSE_TOO_LARGE");
                buffer.Write(chunk, 0, read);
            }
            return JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HostedGitException("FORGEJO_UNAVAILABLE", true);
        }
        catch (HttpRequestException)
        {
            throw new HostedGitException("FORGEJO_UNAVAILABLE", true);
        }
        catch (JsonException)
        {
            throw new HostedGitException("FORGEJO_RESPONSE_INVALID");
        }
    }

    private static string E(string value) => Uri.EscapeDataString(value);
}
