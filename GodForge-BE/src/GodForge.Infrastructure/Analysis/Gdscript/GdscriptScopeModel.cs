namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// The lexical scope that contains a source location.
/// </summary>
/// <param name="ScopePath">
/// The scope chain of the location, encoded as a path. Every component is a
/// declaration name or a synthetic block marker, so the chain of a location is
/// unambiguous and can be compared component by component.
/// </param>
/// <param name="SymbolId">
/// The identity of the declaration that lexically encloses the location, when
/// there is one. A location inside a nested block still reports the enclosing
/// function or method.
/// </param>
public readonly record struct GdScopeLocation(string ScopePath, string? SymbolId);

/// <summary>
/// Helpers for the structured scope paths used by the GDScript analysis.
/// </summary>
/// <remarks>
/// <para>
/// A scope path is a chain of components separated by <c>.</c> (declaration
/// scopes) or <c>/</c> (block scopes). Because a GDScript identifier can never
/// contain either character, splitting on both yields an exact component list.
/// </para>
/// <para>
/// <b>Why this matters.</b> Scope ancestry must never be decided with a string
/// prefix test. <c>Player.take_damage</c> is a string prefix of
/// <c>Player.take_damage_two</c>, but the two scopes are siblings, not
/// ancestors. Comparing the component lists element by element makes
/// <c>take_damage</c> an ancestor of <c>take_damage_two</c> only when the
/// shared components are genuinely equal, which is exactly the lexical rule.
/// </para>
/// </remarks>
public static class GdScopePath
{
    /// <summary>The path of the file scope. It has no components.</summary>
    public const string FileScope = "";

    /// <summary>
    /// Splits a scope path into its ordered components.
    /// </summary>
    /// <param name="scopePath">The scope path.</param>
    /// <returns>The components, outermost first.</returns>
    public static string[] Split(string? scopePath)
        => string.IsNullOrEmpty(scopePath)
            ? []
            : scopePath.Split('.', '/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The number of components of a scope path. The file scope has depth zero.
    /// </summary>
    public static int Depth(string? scopePath)
        => Split(scopePath).Length;

    /// <summary>
    /// True when <paramref name="ancestor"/> is the same scope as, or an
    /// enclosing scope of, <paramref name="descendant"/>.
    /// </summary>
    /// <remarks>
    /// The comparison is component-wise. A scope is an ancestor only when every
    /// component it shares with the descendant is equal, which is the lexical
    /// visibility rule.
    /// </remarks>
    public static bool IsAncestorOrSelf(string? ancestor, string? descendant)
    {
        var ancestorParts = Split(ancestor);
        var descendantParts = Split(descendant);
        if (ancestorParts.Length > descendantParts.Length) return false;

        for (var i = 0; i < ancestorParts.Length; i++)
        {
            if (!string.Equals(ancestorParts[i], descendantParts[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>
    /// True when the two scope paths describe the same scope.
    /// </summary>
    public static bool AreSame(string? left, string? right)
    {
        var leftParts = Split(left);
        var rightParts = Split(right);
        if (leftParts.Length != rightParts.Length) return false;

        for (var i = 0; i < leftParts.Length; i++)
        {
            if (!string.Equals(leftParts[i], rightParts[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
