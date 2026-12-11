namespace GodForge.Infrastructure.Analysis;

/// <summary>
/// The outcome of Godot project root discovery.
/// </summary>
/// <param name="ProjectRootPath">
/// The repository-relative directory that contains <c>project.godot</c>, or
/// <c>null</c> when no project manifest was found.
/// </param>
/// <param name="ProjectFilePath">Repository-relative path of the <c>project.godot</c> manifest.</param>
/// <param name="ProjectName">The <c>config/name</c> value declared in the manifest.</param>
/// <param name="GodotVersion">The <c>config/features</c> version declared in the manifest.</param>
/// <param name="MainScene">The <c>run/main_scene</c> value declared in the manifest.</param>
/// <param name="AutoloadNames">
/// The autoload singleton names declared in the manifest. A Godot autoload is
/// globally reachable by name, so the resolver needs them to reason about
/// singleton receivers.
/// </param>
/// <param name="CandidateRoots">
/// Every directory that contains a <c>project.godot</c>, in deterministic order.
/// When more than one candidate exists the project root is ambiguous and the
/// caller must offer a selection workflow.
/// </param>
/// <param name="IsAmbiguous">True when more than one Godot project exists in the repository.</param>
public sealed record GodotProjectRootResult(
    string? ProjectRootPath,
    string? ProjectFilePath,
    string? ProjectName,
    string? GodotVersion,
    string? MainScene,
    IReadOnlyList<string> AutoloadNames,
    IReadOnlyList<string> CandidateRoots,
    bool IsAmbiguous,
    string? ProjectIcon = null,
    IReadOnlyList<GodotAutoloadEntry>? AutoloadEntries = null)
{
    /// <summary>True when exactly one Godot project was found.</summary>
    public bool HasProject => ProjectRootPath is not null;

    /// <summary>The empty result used when the repository contains no Godot project.</summary>
    public static GodotProjectRootResult None { get; } = new(
        null, null, null, null, null, [], [], false, null, []);
}
