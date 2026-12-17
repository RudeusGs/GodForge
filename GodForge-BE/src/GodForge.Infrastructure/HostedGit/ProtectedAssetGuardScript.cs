using System.Text;
using GodForge.Application.Features.AssetVault;

namespace GodForge.Infrastructure.HostedGit;

/// <summary>
/// Generates the server-side Git guard that rejects pushes containing raw protected
/// asset bytes.
///
/// WHY A CUSTOM HOOK INSTEAD OF FORGEJO'S <c>protected_file_patterns</c>:
/// <list type="bullet">
///   <item><c>protected_file_patterns</c> only validates the pushed branch TIP tree.
///   A commit that adds a protected blob and a later commit in the same push deletes it
///   is accepted, and the blob becomes reachable in the repository history.</item>
///   <item><c>protected_file_patterns</c> is scoped to protected branches only, so a
///   push that creates a new branch carrying the blob is accepted.</item>
///   <item><c>protected_file_patterns</c> is not extensible with repository-specific
///   policy (per-path patterns, per-asset overrides, manifest consistency checks).</item>
/// </list>
///
/// Forgejo's generated <c>pre-receive</c> hook executes every executable file found in
/// <c>hooks/pre-receive.d/</c>. That directory is the documented server-side extension
/// point and it lets the guard inspect the FULL pushed object range
/// (<c>git rev-list --objects $old..$new</c>), which covers intermediate commits and
/// newly created branches.
///
/// The guard is deliberately a pure shell script with no network access and no
/// repository-provided code execution: it only reads Git plumbing output and pattern
/// lists that GodForge generated server-side.
/// </summary>
public static class ProtectedAssetGuardScript
{
    public const string HookFileName = "godforge-protected-assets.sh";
    public const string HookDirectory = "pre-receive.d";

    /// <summary>Bounded work limit: a single push may not inspect more objects than this.</summary>
    public const int MaxInspectedObjects = 20000;

    /// <summary>
    /// Produces the guard script for a repository.
    /// </summary>
    /// <param name="protectedPatterns">Newline-separated path patterns of protected assets.</param>
    /// <param name="protectedExtensions">Newline-separated protected file extensions (without a leading dot is tolerated).</param>
    /// <param name="excludedPatterns">Newline-separated path patterns explicitly never protected.</param>
    /// <param name="manifestPath">Repository-relative path of the asset manifest, or empty when absent.</param>
    public static string Build(
        IReadOnlyList<string> protectedPatterns,
        IReadOnlyList<string> protectedExtensions,
        IReadOnlyList<string> excludedPatterns,
        string manifestPath)
    {
        var patterns = ProtectedPathMatcher.NormalizePatterns(string.Join("\n", protectedPatterns));
        var extensions = ProtectedPathMatcher.NormalizeExtensions(string.Join("\n", protectedExtensions));
        var excluded = ProtectedPathMatcher.NormalizePatterns(string.Join("\n", excludedPatterns));

        var builder = new StringBuilder();
        builder.AppendLine("#!/usr/bin/env bash");
        builder.AppendLine("# GodForge protected-asset server-side guard.");
        builder.AppendLine("# Managed by GodForge. Do not edit: this file is regenerated from the repository asset policy.");
        builder.AppendLine("# Rejects pushes that introduce raw protected asset bytes into Git objects.");
        builder.AppendLine("set -u");
        builder.AppendLine();
        builder.AppendLine($"GF_MAX_OBJECTS={MaxInspectedObjects}");
        builder.AppendLine("GF_PATTERNS_FILE=\"$(mktemp)\"");
        builder.AppendLine("GF_EXCLUDED_FILE=\"$(mktemp)\"");
        builder.AppendLine("GF_EXTENSIONS_FILE=\"$(mktemp)\"");
        builder.AppendLine("GF_TMP_DIR=\"$(mktemp -d)\"");
        builder.AppendLine("cleanup() { rm -f \"$GF_PATTERNS_FILE\" \"$GF_EXCLUDED_FILE\" \"$GF_EXTENSIONS_FILE\"; rm -rf \"$GF_TMP_DIR\"; }");
        builder.AppendLine("trap cleanup EXIT");
        builder.AppendLine();
        WritePatternFile(builder, "GF_PATTERNS_FILE", patterns);
        WritePatternFile(builder, "GF_EXCLUDED_FILE", excluded);
        WritePatternFile(builder, "GF_EXTENSIONS_FILE", extensions.Select(e => e.TrimStart('.')).ToList());
        builder.AppendLine();

        // --- shell helpers -------------------------------------------------------
        builder.AppendLine("# Matches a repository-relative path against a newline-separated pattern file.");
        builder.AppendLine("# Pattern syntax: '*' (no '/'), '**' (any depth), '?' (one char), '{a,b}' alternatives.");
        builder.AppendLine("gf_match_segment() {");
        builder.AppendLine("  local segment=\"$1\" pattern=\"$2\"");
        builder.AppendLine("  local si=0 pi=0 star=-1 match=0 len=${#segment} plen=${#pattern}");
        builder.AppendLine("  while [ $si -lt $len ]; do");
        builder.AppendLine("    if [ $pi -lt $plen ]; then");
        builder.AppendLine("      local pc=\"${pattern:$pi:1}\"");
        builder.AppendLine("      if [ \"$pc\" = \"?\" ] || [ \"$pc\" = \"${segment:$si:1}\" ]; then");
        builder.AppendLine("        si=$((si+1)); pi=$((pi+1)); continue");
        builder.AppendLine("      fi");
        builder.AppendLine("      if [ \"$pc\" = \"*\" ]; then star=$pi; match=$si; pi=$((pi+1)); continue; fi");
        builder.AppendLine("    fi");
        builder.AppendLine("    if [ $star -ge 0 ]; then pi=$((star+1)); match=$((match+1)); si=$match; continue; fi");
        builder.AppendLine("    return 1");
        builder.AppendLine("  done");
        builder.AppendLine("  while [ $pi -lt $plen ]; do");
        builder.AppendLine("    if [ \"${pattern:$pi:1}\" != \"*\" ]; then return 1; fi");
        builder.AppendLine("    pi=$((pi+1))");
        builder.AppendLine("  done");
        builder.AppendLine("  return 0");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("gf_match_segments() {");
        builder.AppendLine("  # $1 = path, $2 = pattern (both slash separated).");
        builder.AppendLine("  # Splits both on '/' and matches segment-wise, where a '**' segment");
        builder.AppendLine("  # consumes zero or more path segments.");
        builder.AppendLine("  local _path=\"$1\" _pattern=\"$2\"");
        builder.AppendLine("  IFS='/' read -r -a GF_PATH_SEGMENTS <<< \"$_path\"");
        builder.AppendLine("  IFS='/' read -r -a GF_PATTERN_SEGMENTS <<< \"$_pattern\"");
        builder.AppendLine("  gf_match_segments_core 0 0");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("gf_match_segments_core() {");
        builder.AppendLine("  # $1 = pattern segment index, $2 = path segment index.");
        builder.AppendLine("  local pi=\"$1\" si=\"$2\"");
        builder.AppendLine("  local plen=${#GF_PATTERN_SEGMENTS[@]} slen=${#GF_PATH_SEGMENTS[@]}");
        builder.AppendLine("  while [ \"$pi\" -lt \"$plen\" ]; do");
        builder.AppendLine("    if [ \"${GF_PATTERN_SEGMENTS[$pi]}\" = '**' ]; then");
        builder.AppendLine("      if [ \"$pi\" -eq $((plen - 1)) ]; then return 0; fi");
        builder.AppendLine("      local k=\"$si\"");
        builder.AppendLine("      while [ \"$k\" -le \"$slen\" ]; do");
        builder.AppendLine("        gf_match_segments_core $((pi + 1)) \"$k\" && return 0");
        builder.AppendLine("        k=$((k + 1))");
        builder.AppendLine("      done");
        builder.AppendLine("      return 1");
        builder.AppendLine("    fi");
        builder.AppendLine("    if [ \"$si\" -ge \"$slen\" ]; then return 1; fi");
        builder.AppendLine("    gf_match_segment \"${GF_PATH_SEGMENTS[$si]}\" \"${GF_PATTERN_SEGMENTS[$pi]}\" || return 1");
        builder.AppendLine("    pi=$((pi + 1)); si=$((si + 1))");
        builder.AppendLine("  done");
        builder.AppendLine("  [ \"$si\" -eq \"$slen\" ]");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("# Expands {a,b} alternatives; nested braces are not expanded.");
        builder.AppendLine("gf_expand_braces() {");
        builder.AppendLine("  local pattern=\"$1\"");
        builder.AppendLine("  case \"$pattern\" in");
        builder.AppendLine("    *'{'*'}'*) ;;");
        builder.AppendLine("    *) printf '%s\\n' \"$pattern\"; return 0 ;;");
        builder.AppendLine("  esac");
        builder.AppendLine("  local prefix=\"${pattern%%\\{*}\"");
        builder.AppendLine("  local rest=\"${pattern#*\\{}\"");
        builder.AppendLine("  local suffix=\"${rest#*\\}}\"");
        builder.AppendLine("  local body=\"${rest%%\\}*}\"");
        builder.AppendLine("  local IFS=','");
        builder.AppendLine("  local -a alts");
        builder.AppendLine("  read -r -a alts <<< \"$body\"");
        builder.AppendLine("  unset IFS");
        builder.AppendLine("  for a in \"${alts[@]}\"; do");
        builder.AppendLine("    gf_expand_braces \"${prefix}${a}${suffix}\"");
        builder.AppendLine("  done");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("# Returns 0 when the path matches ANY pattern in the file.");
        builder.AppendLine("gf_matches_file() {");
        builder.AppendLine("  local path=\"$1\" file=\"$2\" pattern");
        builder.AppendLine("  [ -s \"$file\" ] || return 1");
        builder.AppendLine("  while IFS= read -r pattern; do");
        builder.AppendLine("    [ -n \"$pattern\" ] || continue");
        builder.AppendLine("    while IFS= read -r expanded; do");
        builder.AppendLine("      [ -n \"$expanded\" ] || continue");
        builder.AppendLine("      case \"$expanded\" in");
        builder.AppendLine("        */) gf_match_segments \"$path\" \"${expanded}**\" && return 0 ;;");
        builder.AppendLine("        *'/'*) gf_match_segments \"$path\" \"$expanded\" && return 0 ;;");
        builder.AppendLine("        *) gf_match_segment \"${path##*/}\" \"$expanded\" && return 0 ;;");
        builder.AppendLine("      esac");
        builder.AppendLine("    done < <(gf_expand_braces \"$pattern\")");
        builder.AppendLine("  done < \"$file\"");
        builder.AppendLine("  return 1");
        builder.AppendLine("}");
        builder.AppendLine();
        builder.AppendLine("gf_is_protected() {");
        builder.AppendLine("  local path=\"$1\"");
        builder.AppendLine("  # Explicit exclusion always wins.");
        builder.AppendLine("  if gf_matches_file \"$path\" \"$GF_EXCLUDED_FILE\"; then return 1; fi");
        builder.AppendLine("  if gf_matches_file \"$path\" \"$GF_PATTERNS_FILE\"; then return 0; fi");
        builder.AppendLine("  local name=\"${path##*/}\" ext=\"\"");
        builder.AppendLine("  case \"$name\" in");
        builder.AppendLine("    *.*) ext=\"${name##*.}\" ;;");
        builder.AppendLine("  esac");
        builder.AppendLine("  [ -n \"$ext\" ] || return 1");
        builder.AppendLine("  local candidate");
        builder.AppendLine("  while IFS= read -r candidate; do");
        builder.AppendLine("    [ -n \"$candidate\" ] || continue");
        builder.AppendLine("    if [ \"$(printf '%s' \"$candidate\" | tr '[:upper:]' '[:lower:]')\" = \"$(printf '%s' \"$ext\" | tr '[:upper:]' '[:lower:]')\" ]; then");
        builder.AppendLine("      return 0");
        builder.AppendLine("    fi");
        builder.AppendLine("  done < \"$GF_EXTENSIONS_FILE\"");
        builder.AppendLine("  return 1");
        builder.AppendLine("}");
        builder.AppendLine();

        // --- manifest validation --------------------------------------------------
        if (!string.IsNullOrWhiteSpace(manifestPath))
        {
            builder.AppendLine("# --- Manifest consistency ------------------------------------------------");
            builder.AppendLine($"GF_MANIFEST_PATH=\"{EscapeShell(manifestPath)}\"");
            builder.AppendLine("gf_check_manifest() {");
            builder.AppendLine("  local newrev=\"$1\"");
            builder.AppendLine("  local blob");
            builder.AppendLine("  blob=\"$(git rev-parse \"$newrev:$GF_MANIFEST_PATH\" 2>/dev/null)\" || return 0");
            builder.AppendLine("  [ -n \"$blob\" ] || return 0");
            builder.AppendLine("  local size");
            builder.AppendLine("  size=\"$(git cat-file -s \"$blob\" 2>/dev/null || echo 0)\"");
            builder.AppendLine("  case \"$size\" in");
            builder.AppendLine("    ''|*[!0-9]*) return 0 ;;");
            builder.AppendLine("  esac");
            builder.AppendLine("  if [ \"$size\" -gt 1048576 ]; then");
            builder.AppendLine("    echo \"GodForge: asset manifest is larger than 1 MiB; refusing to validate it.\"");
            builder.AppendLine("    return 1");
            builder.AppendLine("  fi");
            builder.AppendLine("  local content=\"$GF_TMP_DIR/manifest.json\"");
            builder.AppendLine("  if ! git cat-file blob \"$blob\" > \"$content\" 2>/dev/null; then return 0; fi");
            builder.AppendLine("  # The manifest must be a JSON object with a schemaVersion and an assets array.");
            builder.AppendLine("  if ! grep -q '\"schemaVersion\"' \"$content\"; then");
            builder.AppendLine("    echo \"GodForge: asset manifest is missing schemaVersion.\"");
            builder.AppendLine("    return 1");
            builder.AppendLine("  fi");
            builder.AppendLine("  if ! grep -q '\"assets\"' \"$content\"; then");
            builder.AppendLine("    echo \"GodForge: asset manifest is missing the assets array.\"");
            builder.AppendLine("    return 1");
            builder.AppendLine("  fi");
            builder.AppendLine("  # Every manifest entry must point at a path that is NOT a raw protected blob in Git.");
            builder.AppendLine("  # The paths are extracted into a temporary file first: reading them");
            builder.AppendLine("  # directly from a `while read` loop would consume the hook's own");
            builder.AppendLine("  # `old new ref` standard input and silently skip the remaining refs.");
            builder.AppendLine("  local extracted=\"$GF_TMP_DIR/manifest-paths.txt\"");
            builder.AppendLine("  sed -n 's/.*\"path\"[[:space:]]*:[[:space:]]*\"\\([^\"]*\\)\".*/\\1/p' \"$content\" > \"$extracted\"");
            builder.AppendLine("  local path");
            builder.AppendLine("  # `read` returns non-zero at EOF, so a final line without a trailing");
            builder.AppendLine("  # newline would be skipped. The `|| [ -n \"$path\" ]` guard keeps it.");
            builder.AppendLine("  while IFS= read -r path <&3 || [ -n \"$path\" ]; do");
            builder.AppendLine("    [ -n \"$path\" ] || continue");
            builder.AppendLine("    if gf_is_protected \"$path\"; then");
            builder.AppendLine("      echo \"GodForge: asset manifest references '$path' which is a protected path; the reference file must not be committed.\"");
            builder.AppendLine("      return 1");
            builder.AppendLine("    fi");
            builder.AppendLine("  done 3< \"$extracted\"");
            builder.AppendLine("  return 0");
            builder.AppendLine("}");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("gf_check_manifest() { return 0; }");
            builder.AppendLine();
        }

        // --- main -----------------------------------------------------------------
        builder.AppendLine("gf_rejected=0");
        builder.AppendLine("while read -r old new ref; do");
        builder.AppendLine("  [ -n \"${ref:-}\" ] || continue");
        builder.AppendLine("  case \"$ref\" in");
        builder.AppendLine("    refs/heads/*|refs/tags/*) ;;");
        builder.AppendLine("    *) continue ;;");
        builder.AppendLine("  esac");
        builder.AppendLine("  if [ \"$new\" = \"0000000000000000000000000000000000000000\" ]; then");
        builder.AppendLine("    continue");
        builder.AppendLine("  fi");
        builder.AppendLine("  if [ \"$old\" = \"0000000000000000000000000000000000000000\" ]; then");
        builder.AppendLine("    # New ref: inspect the objects that are not already reachable from any ref.");
        builder.AppendLine("    objects=\"$(git rev-list --objects \"$new\" --not --all 2>/dev/null | head -n \"$((GF_MAX_OBJECTS + 1))\")\"");
        builder.AppendLine("    changed_paths=\"$(git -c core.quotePath=false log --format= --name-only --diff-filter=ACMRT -m --no-renames \"$new\" --not --all 2>/dev/null | head -n \"$((GF_MAX_OBJECTS + 1))\")\"");
        builder.AppendLine("  else");
        builder.AppendLine("    objects=\"$(git rev-list --objects \"$old..$new\" 2>/dev/null | head -n \"$((GF_MAX_OBJECTS + 1))\")\"");
        builder.AppendLine("    changed_paths=\"$(git -c core.quotePath=false log --format= --name-only --diff-filter=ACMRT -m --no-renames \"$old..$new\" 2>/dev/null | head -n \"$((GF_MAX_OBJECTS + 1))\")\"");
        builder.AppendLine("  fi");
        builder.AppendLine("  if [ -z \"$objects\" ] && [ -z \"$changed_paths\" ]; then");
        builder.AppendLine("    gf_check_manifest \"$new\" || gf_rejected=1");
        builder.AppendLine("    continue");
        builder.AppendLine("  fi");
        builder.AppendLine("  if [ -n \"$objects\" ]; then");
        builder.AppendLine("    count=\"$(printf '%s\\n' \"$objects\" | wc -l | tr -d ' ')\"");
        builder.AppendLine("    if [ \"$count\" -gt \"$GF_MAX_OBJECTS\" ]; then");
        builder.AppendLine("      echo \"GodForge: push exceeds the protected-asset validation limit ($GF_MAX_OBJECTS objects).\"");
        builder.AppendLine("      echo \"GodForge: split the push into smaller commits and retry.\"");
        builder.AppendLine("      gf_rejected=1");
        builder.AppendLine("      continue");
        builder.AppendLine("    fi");
        // `git rev-list --objects` lists TREE objects as well as blobs, and a tree
        // entry carries the directory path ("assets") rather than a file path.
        // Matching a pattern such as "assets/**" against the tree would report the
        // directory instead of the offending file, so only BLOB objects are
        // evaluated against the protected-path policy.
        builder.AppendLine("    blob_objects=\"$GF_TMP_DIR/blob-objects.txt\"");
        builder.AppendLine("    printf '%s\\n' \"$objects\" | awk 'NF > 0 { print $1 }' | sort -u \\");
        builder.AppendLine("      | git cat-file --batch-check='%(objectname) %(objecttype)' 2>/dev/null \\");
        builder.AppendLine("      | awk '$2 == \"blob\" { print $1 }' > \"$blob_objects\"");
        builder.AppendLine("    entry=\"\"; sha=\"\"; path=\"\"");
        builder.AppendLine("    while IFS= read -r entry; do");
        builder.AppendLine("      [ -n \"$entry\" ] || continue");
        builder.AppendLine("      sha=\"${entry%% *}\"");
        builder.AppendLine("      path=\"${entry#* }\"");
        builder.AppendLine("      [ -n \"$path\" ] || continue");
        builder.AppendLine("      grep -q -F -x \"$sha\" \"$blob_objects\" || continue");
        builder.AppendLine("      if gf_is_protected \"$path\"; then");
        builder.AppendLine("        echo \"GodForge: push rejected. '$path' is a protected asset and must not be committed to Git.\"");
        builder.AppendLine("        echo \"GodForge: publish it with the GodForge asset CLI ('godforge prepare') so the bytes are stored outside Git.\"");
        builder.AppendLine("        gf_rejected=1");
        builder.AppendLine("        break");
        builder.AppendLine("      fi");
        builder.AppendLine("    done <<< \"$objects\"");
        builder.AppendLine("  fi");
        // Also inspect added/copied/modified/renamed paths in pushed commits so copying
        // or renaming an already-reachable blob (e.g. from an excluded directory into a
        // protected path) cannot bypass `git rev-list --objects` blob deduplication.
        builder.AppendLine("  if [ \"$gf_rejected\" -eq 0 ] && [ -n \"$changed_paths\" ]; then");
        builder.AppendLine("    path_count=\"$(printf '%s\\n' \"$changed_paths\" | wc -l | tr -d ' ')\"");
        builder.AppendLine("    if [ \"$path_count\" -gt \"$GF_MAX_OBJECTS\" ]; then");
        builder.AppendLine("      echo \"GodForge: push exceeds the protected-asset validation limit ($GF_MAX_OBJECTS changed paths).\"");
        builder.AppendLine("      echo \"GodForge: split the push into smaller commits and retry.\"");
        builder.AppendLine("      gf_rejected=1");
        builder.AppendLine("      continue");
        builder.AppendLine("    fi");
        builder.AppendLine("    path=\"\"");
        builder.AppendLine("    while IFS= read -r path; do");
        builder.AppendLine("      [ -n \"$path\" ] || continue");
        builder.AppendLine("      if gf_is_protected \"$path\"; then");
        builder.AppendLine("        echo \"GodForge: push rejected. '$path' is a protected asset and must not be committed to Git.\"");
        builder.AppendLine("        echo \"GodForge: publish it with the GodForge asset CLI ('godforge prepare') so the bytes are stored outside Git.\"");
        builder.AppendLine("        gf_rejected=1");
        builder.AppendLine("        break");
        builder.AppendLine("      fi");
        builder.AppendLine("    done <<< \"$changed_paths\"");
        builder.AppendLine("  fi");
        builder.AppendLine("  gf_check_manifest \"$new\" || gf_rejected=1");
        builder.AppendLine("done");
        builder.AppendLine();
        builder.AppendLine("if [ \"$gf_rejected\" -ne 0 ]; then");
        builder.AppendLine("  echo \"GodForge: the push was declined by the protected-asset policy. No objects were stored.\"");
        builder.AppendLine("  exit 1");
        builder.AppendLine("fi");
        builder.AppendLine("exit 0");
        return builder.ToString();
    }

    private static void WritePatternFile(StringBuilder builder, string variable, IReadOnlyList<string> patterns)
    {
        var delimiter = BuildSafeHeredocDelimiter(patterns);
        builder.AppendLine($"cat > \"${variable}\" <<'{delimiter}'");
        foreach (var pattern in patterns)
            builder.AppendLine(pattern);
        builder.AppendLine(delimiter);
    }

    private static string BuildSafeHeredocDelimiter(IReadOnlyList<string> patterns)
    {
        const string baseDelimiter = "GODFORGE_PATTERNS_EOF";
        var candidate = baseDelimiter;
        var suffix = 0;
        while (patterns.Any(p =>
            p.Contains(candidate, StringComparison.Ordinal) ||
            string.Equals(p.Trim(), candidate, StringComparison.Ordinal)))
        {
            suffix++;
            candidate = $"{baseDelimiter}_{suffix:X4}";
        }
        return candidate;
    }

    /// <summary>
    /// Escapes a value for safe inclusion in a double-quoted shell string. Only characters
    /// that could break out of the quoting are escaped; the manifest path is always
    /// repository-relative and validated before reaching this point.
    /// </summary>
    private static string EscapeShell(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`");
}
