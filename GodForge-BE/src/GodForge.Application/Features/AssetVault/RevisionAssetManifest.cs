using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.AssetVault;

public sealed record RevisionAssetReference(string Path, Guid AssetId, int VersionNumber);

public static class RevisionAssetManifest
{
    public const int MaxEntries = 1000;

    public static bool IsSafePath(string path)
    {
        if (path.Length is 0 or > 470 || path.Any(char.IsControl) ||
            path.IndexOfAny(['\\', ':', '<', '>', '|', '?', '*', '"']) >= 0) return false;
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length is 0 or > 255 || segment.StartsWith('.') || segment.EndsWith('.') || segment.EndsWith(' ')) return false;
            var basename = segment.Split('.')[0].ToUpperInvariant();
            if (basename is "CON" or "PRN" or "AUX" or "NUL" ||
                basename.Length == 4 && (basename.StartsWith("COM", StringComparison.Ordinal) || basename.StartsWith("LPT", StringComparison.Ordinal)) &&
                char.IsDigit(basename[3])) return false;
        }
        return true;
    }

    /// <summary>
    /// Extracts only the declared relative paths from a manifest, without requiring the
    /// manifest to reference a specific repository and without validating asset identity.
    ///
    /// This is used by the Godot parser, which analyses a checked-out workspace where the
    /// authoritative repository identifier is not available (and where a manifest authored
    /// against a different repository id must still not crash the analysis). The returned
    /// paths are treated as "provided by the protected asset store" so a valid
    /// <c>res://</c> reference is never reported as missing.
    ///
    /// A malformed manifest yields an empty set: the parser must never fail analysis
    /// because of an auxiliary metadata file.
    /// </summary>
    public static IReadOnlySet<string> TryExtractPaths(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("assets", out var assets) ||
                assets.ValueKind != JsonValueKind.Array ||
                assets.GetArrayLength() > MaxEntries)
                return paths;

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                if (!asset.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String) continue;
                if (p.GetString() is not { } path || !IsSafePath(path)) continue;
                paths.Add(path.Replace('\\', '/').TrimStart('/'));
            }
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        return paths;
    }

    public static IReadOnlyList<RevisionAssetReference> Parse(string content, Guid repositoryId)
    {
        using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
            !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 1 ||
            !root.TryGetProperty("repositoryId", out var repository) || repository.ValueKind != JsonValueKind.String || !repository.TryGetGuid(out var id) || id != repositoryId ||
            !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > MaxEntries)
            throw new JsonException();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<RevisionAssetReference>();
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || asset.EnumerateObject().Count() != 3 ||
                !asset.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String || p.GetString() is not { } path ||
                !IsSafePath(path) || !paths.Add(path.Normalize()) ||
                !asset.TryGetProperty("assetId", out var a) || a.ValueKind != JsonValueKind.String || !a.TryGetGuid(out var assetId) || assetId == Guid.Empty ||
                !asset.TryGetProperty("versionNumber", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var version) || version < 1)
                throw new JsonException();
            entries.Add(new(path, assetId, version));
        }
        foreach (var path in paths)
        {
            for (var offset = path.IndexOf('/'); offset >= 0; offset = path.IndexOf('/', offset + 1))
                if (paths.Contains(path[..offset])) throw new JsonException();
        }
        return entries;
    }
}

public interface IRevisionAssetStore
{
    Task<IReadOnlyList<AssetManifestEntryDto>> ResolveAsync(Guid projectId, Guid repositoryId, Guid actorId,
        IReadOnlyList<RevisionAssetReference> references, DateTimeOffset now, CancellationToken ct);
}

public sealed record GetRevisionAssetManifestQuery(Guid ProjectId, Guid ActorId, string CommitSha)
    : IRequest<Result<IReadOnlyList<AssetManifestEntryDto>>>;

public sealed class GetRevisionAssetManifestQueryHandler(
    IAuthorizationService auth, IGitRepositoryRepository repositories, IHostedGitService provider,
    IRevisionAssetStore assets, IClock clock)
    : IRequestHandler<GetRevisionAssetManifestQuery, Result<IReadOnlyList<AssetManifestEntryDto>>>
{
    public async Task<Result<IReadOnlyList<AssetManifestEntryDto>>> Handle(GetRevisionAssetManifestQuery request, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryRead, ct))
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");
        if (request.CommitSha.Length != 40 || !request.CommitSha.All(char.IsAsciiHexDigit))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Select an immutable commit.");
        var repository = await repositories.GetByProjectIdAsync(request.ProjectId, ct);
        if (repository is null || repository.Mode != RepositoryMode.InternalHosted || repository.HostedRepositoryId is not { } providerId ||
            repository.GitRepositoryStatus == GitRepositoryStatus.Disabled)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Managed repository was not found.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var root = await provider.TreeAsync(providerId, request.CommitSha, "", timeout.Token);
            var directory = root.Entries.FirstOrDefault(e => e.Name == ".godforge");
            if (directory is null) return Result<IReadOnlyList<AssetManifestEntryDto>>.Success([]);
            if (directory.Type != "tree") throw new JsonException();
            var tree = await provider.TreeAsync(providerId, request.CommitSha, ".godforge", timeout.Token);
            var entry = tree.Entries.FirstOrDefault(e => e.Name == "assets.json");
            if (entry is null) return Result<IReadOnlyList<AssetManifestEntryDto>>.Success([]);
            if (entry.Type != "blob") throw new JsonException();
            var blob = await provider.BlobAsync(providerId, request.CommitSha, ".godforge/assets.json", timeout.Token);
            var references = RevisionAssetManifest.Parse(blob.Content, repository.Id);
            return Result<IReadOnlyList<AssetManifestEntryDto>>.Success(await assets.ResolveAsync(
                request.ProjectId, repository.Id, request.ActorId, references, clock.UtcNow, ct));
        }
        catch (JsonException)
        {
            return ApplicationError.Validation("ASSET_MANIFEST_INVALID", "This revision contains an invalid asset manifest.");
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_PROVIDER_NOT_FOUND")
        {
            return ApplicationError.NotFound("REPOSITORY_PROVIDER_NOT_FOUND", "Repository or revision was not found.");
        }
        catch (HostedGitException)
        {
            return ApplicationError.Conflict("REPOSITORY_UNAVAILABLE", "The revision manifest could not be loaded.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ApplicationError.Conflict("FORGEJO_UNAVAILABLE", "The repository request timed out.");
        }
    }
}
