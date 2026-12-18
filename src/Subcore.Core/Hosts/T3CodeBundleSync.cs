using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

public sealed record T3BundleSyncResult(bool Changed, string BundlePath, IReadOnlyList<string> SyncedTargets);

public sealed record T3BundleCheckResult(bool Installed, bool UpToDate, string? Version, IReadOnlyList<string> Issues);

public sealed record T3BundleUninstallResult(bool RemovedAny, IReadOnlyList<string> RemovedPaths);

public static class T3CodeBundleSync
{
    public const string BeginMarker = ManagedBlockFile.BeginMarker;
    public const string EndMarker = ManagedBlockFile.EndMarker;

    internal static (bool Antigravity, bool Claude, bool Codex) DetectEffectiveProviders(
        HostEnvironment host,
        string t3BaseDir,
        string? t3SettingsPath,
        IReadOnlyList<DetectedHost> detected)
    {
        var (antigravity, claude, codex) = DetectActiveT3Providers(host, t3BaseDir, t3SettingsPath);
        antigravity |= detected.Any(h => h.Found && h.Kind is HostKind.AntigravityApp or HostKind.AntigravityCli);
        claude |= detected.Any(h => h.Found && h.Kind is HostKind.ClaudeCode or HostKind.ClaudeDesktop);
        codex |= detected.Any(h => h.Found && h.Kind == HostKind.CodexCli);
        return (antigravity, claude, codex);
    }

    public static (bool Antigravity, bool Claude, bool Codex) DetectActiveT3Providers(
        HostEnvironment host,
        string t3BaseDir,
        string? t3SettingsPath)
    {
        var antigravity = Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "antigravity"))
            || Directory.Exists(Path.Combine(host.Home, ".gemini"));
        var claude = Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "claudeAgent"))
            || Directory.Exists(Path.Combine(host.Home, ".claude"));
        var codex = Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "codex"))
            || Directory.Exists(Path.Combine(host.Home, ".codex"));

        if (!string.IsNullOrWhiteSpace(t3SettingsPath))
        {
            foreach (var inst in T3CodeSettings.ReadProviderInstances(t3SettingsPath))
            {
                if (!inst.Enabled)
                    continue;

                switch (Providers.CanonicalProviderKey(inst.Driver))
                {
                    case "antigravity":
                        antigravity = true;
                        break;
                    case "claude":
                        claude = true;
                        break;
                    case "codex":
                        codex = true;
                        break;
                }
            }
        }

        return (antigravity, claude, codex);
    }

    public static T3BundleSyncResult Sync(
        HostEnvironment host,
        string bundleRoot,
        string t3BaseDir,
        bool includeAntigravity,
        bool includeClaude,
        bool includeCodex,
        ModelsConfig? models = null)
    {
        var (syncAntigravity, syncClaude, syncCodex) = ResolveEffectiveProviders(
            host, t3BaseDir, includeAntigravity, includeClaude, includeCodex);

        var changed = false;
        var syncedTargets = new List<string>();

        var standardSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: false);
        var portableSkillsRoot = Path.Combine(host.Home, ".agents", "skills");
        foreach (var (named, layout) in standardSkills)
        {
            var skillDir = Path.Combine(portableSkillsRoot, named);
            if (SyncLayout(skillDir, layout))
                changed = true;
            syncedTargets.Add(skillDir);
        }

        var rulesMd = PluginBundle.RulesAgentsMarkdown(models);

        if (syncAntigravity)
        {
            var agSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: true);
            var agSkillsRoot = Path.Combine(host.Home, ".gemini", "config", "skills");
            foreach (var (named, layout) in agSkills)
            {
                var skillDir = Path.Combine(agSkillsRoot, named);
                if (SyncLayout(skillDir, layout))
                    changed = true;
                syncedTargets.Add(skillDir);
            }

            var geminiAgentsMd = Path.Combine(host.Home, ".gemini", "AGENTS.md");
            if (UpsertManagedBlock(geminiAgentsMd, rulesMd))
                changed = true;
            syncedTargets.Add(geminiAgentsMd);
        }

        if (syncClaude)
        {
            var claudeSkillsRoot = Path.Combine(host.Home, ".claude", "skills");
            foreach (var (named, layout) in standardSkills)
            {
                var skillDir = Path.Combine(claudeSkillsRoot, named);
                if (SyncLayout(skillDir, layout))
                    changed = true;
                syncedTargets.Add(skillDir);
            }

            var claudeAgentsRoot = Path.Combine(host.Home, ".claude", "agents");
            foreach (var (fileName, content) in PluginBundle.T3CodeClaudeAgentFiles(models))
            {
                var agentPath = Path.Combine(claudeAgentsRoot, fileName);
                if (WriteIfChanged(agentPath, content))
                    changed = true;
                syncedTargets.Add(agentPath);
            }
        }

        if (syncCodex)
        {
            var codexAgentsMd = Path.Combine(host.Home, ".codex", "AGENTS.md");
            if (UpsertManagedBlock(codexAgentsMd, rulesMd))
                changed = true;
            syncedTargets.Add(codexAgentsMd);
        }

        var portableBundle = BuildManifestBundle(PluginBundle.T3CodePortableBundle(models), syncedTargets);
        if (SyncLayout(bundleRoot, portableBundle))
            changed = true;

        return new T3BundleSyncResult(changed, bundleRoot, syncedTargets);
    }

    public static T3BundleCheckResult Check(
        HostEnvironment host,
        string bundleRoot,
        string t3BaseDir,
        bool includeAntigravity,
        bool includeClaude,
        bool includeCodex,
        ModelsConfig? models = null)
    {
        var manifestPath = Path.Combine(bundleRoot, "manifest.json");
        if (!Directory.Exists(bundleRoot) || !File.Exists(manifestPath))
        {
            return new T3BundleCheckResult(
                Installed: false,
                UpToDate: false,
                Version: null,
                Issues: [$"Missing T3 Code Subcore bundle manifest at '{manifestPath}'."]);
        }

        var issues = new List<string>();
        string? version = null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(manifestPath, AtomicFile.Utf8NoBom)) is not JsonObject root)
            {
                issues.Add($"Invalid JSON object in '{manifestPath}'.");
            }
            else
            {
                var name = root["name"]?.GetValue<string>();
                if (!string.Equals(name, "subcore", StringComparison.Ordinal))
                    issues.Add($"Unexpected bundle manifest name '{name ?? "(null)"}' in '{manifestPath}'.");

                version = root["version"]?.GetValue<string>();
                if (!string.Equals(version, SubcoreVersion.Current, StringComparison.Ordinal))
                {
                    issues.Add(
                        $"T3 Code Subcore bundle version mismatch: found '{version ?? "(null)"}', expected '{SubcoreVersion.Current}'.");
                }

                var actualFp = root["models_fingerprint"]?.GetValue<string>();
                if (ModelRoutingCompiler.HasManagedOutput(models))
                {
                    var expectedFp = ModelRoutingCompiler.ComputeConfigFingerprint(models);
                    if (!string.Equals(actualFp, expectedFp, StringComparison.Ordinal))
                    {
                        issues.Add(
                            $"T3 Code Subcore bundle model routing mismatch: found '{actualFp ?? "(none)"}', expected '{expectedFp}'.");
                    }
                }
                else if (actualFp is not null)
                {
                    issues.Add("T3 Code Subcore bundle has stale model routing configuration (models routing is currently disabled).");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            issues.Add($"Failed to parse '{manifestPath}': {ex.Message}");
        }

        var expectedBundle = PluginBundle.T3CodePortableBundle(models);
        foreach (var (rel, content) in expectedBundle.Files)
        {
            if (string.Equals(rel, "manifest.json", StringComparison.Ordinal))
                continue;

            var full = Path.Combine(bundleRoot, rel);
            if (!File.Exists(full))
            {
                issues.Add($"Missing bundle file '{full}'.");
            }
            else if (!string.Equals(File.ReadAllText(full, AtomicFile.Utf8NoBom), content, StringComparison.Ordinal))
            {
                issues.Add($"Outdated bundle file '{full}'.");
            }
        }

        var (syncAntigravity, syncClaude, syncCodex) = ResolveEffectiveProviders(
            host, t3BaseDir, includeAntigravity, includeClaude, includeCodex);

        var standardSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: false);
        var portableSkillsRoot = Path.Combine(host.Home, ".agents", "skills");
        CheckSkillLayouts(portableSkillsRoot, standardSkills, "portable", issues);

        var rulesMd = PluginBundle.RulesAgentsMarkdown(models);

        if (syncAntigravity)
        {
            var agSkills = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: true);
            var agSkillsRoot = Path.Combine(host.Home, ".gemini", "config", "skills");
            CheckSkillLayouts(agSkillsRoot, agSkills, "T3 Antigravity", issues);

            var geminiAgentsMd = Path.Combine(host.Home, ".gemini", "AGENTS.md");
            CheckManagedBlock(geminiAgentsMd, rulesMd, "T3 Antigravity", issues);
        }

        if (syncClaude)
        {
            var claudeSkillsRoot = Path.Combine(host.Home, ".claude", "skills");
            CheckSkillLayouts(claudeSkillsRoot, standardSkills, "T3 Claude", issues);

            var claudeAgentsRoot = Path.Combine(host.Home, ".claude", "agents");
            foreach (var (fileName, content) in PluginBundle.T3CodeClaudeAgentFiles(models))
            {
                var agentPath = Path.Combine(claudeAgentsRoot, fileName);
                if (!File.Exists(agentPath))
                    issues.Add($"Missing T3 Claude agent '{agentPath}'.");
                else if (!string.Equals(File.ReadAllText(agentPath, AtomicFile.Utf8NoBom), content, StringComparison.Ordinal))
                    issues.Add($"Outdated T3 Claude agent '{agentPath}'.");
            }
        }

        if (syncCodex)
        {
            var codexAgentsMd = Path.Combine(host.Home, ".codex", "AGENTS.md");
            CheckManagedBlock(codexAgentsMd, rulesMd, "T3 Codex", issues);
        }

        return new T3BundleCheckResult(
            Installed: true,
            UpToDate: issues.Count == 0,
            Version: version,
            Issues: issues);
    }

    public static T3BundleUninstallResult Remove(HostEnvironment host, string bundleRoot)
    {
        var pathComparer = host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var removedPaths = new List<string>();
        var seen = new HashSet<string>(pathComparer);

        void Record(string path)
        {
            if (seen.Add(path))
                removedPaths.Add(path);
        }

        var normalizedBundleRoot = Path.TrimEndingDirectorySeparator(bundleRoot);
        var manifestTargets = IsReparsePoint(normalizedBundleRoot)
            ? []
            : ReadManifestTargets(Path.Combine(normalizedBundleRoot, "manifest.json"));

        if (Directory.Exists(normalizedBundleRoot) || IsReparsePoint(normalizedBundleRoot))
        {
            DeleteDirectoryClearingReadOnly(normalizedBundleRoot);
            Record(normalizedBundleRoot);
        }

        var skillNames = PluginBundle.T3CodeNamedSkillLayouts(isAntigravity: false).Keys;
        string[] skillRoots =
        [
            Path.Combine(host.Home, ".agents", "skills"),
            Path.Combine(host.Home, ".gemini", "config", "skills"),
            Path.Combine(host.Home, ".claude", "skills"),
        ];

        var removedSkillOrAgentDirs = new HashSet<string>(pathComparer);
        foreach (var root in skillRoots)
        {
            foreach (var named in skillNames)
            {
                var skillDir = Path.Combine(root, named);
                if (Directory.Exists(skillDir))
                {
                    DeleteDirectoryClearingReadOnly(skillDir);
                    Record(skillDir);
                    removedSkillOrAgentDirs.Add(root);
                }
            }
        }

        var claudeAgentsRoot = Path.Combine(host.Home, ".claude", "agents");
        foreach (var fileName in PluginBundle.T3CodeClaudeAgentFiles().Keys)
        {
            var agentPath = Path.Combine(claudeAgentsRoot, fileName);
            if (File.Exists(agentPath))
            {
                DeleteFileClearingReadOnly(agentPath);
                Record(agentPath);
                removedSkillOrAgentDirs.Add(claudeAgentsRoot);
            }
        }

        string[] agentsMdPaths =
        [
            Path.Combine(host.Home, ".gemini", "AGENTS.md"),
            Path.Combine(host.Home, ".codex", "AGENTS.md"),
        ];

        foreach (var agentsMdPath in agentsMdPaths)
        {
            if (StripManagedBlock(agentsMdPath))
            {
                Record(agentsMdPath);
                if (!File.Exists(agentsMdPath))
                {
                    var parent = Path.GetDirectoryName(agentsMdPath);
                    if (!string.IsNullOrEmpty(parent))
                        removedSkillOrAgentDirs.Add(parent);
                }
            }
        }

        foreach (var target in manifestTargets)
        {
            if (!IsAllowedManifestTarget(host, bundleRoot, target, out var fullTarget, out var isAgentsMd))
                continue;

            if (isAgentsMd)
            {
                if (StripManagedBlock(fullTarget))
                {
                    Record(fullTarget);
                    if (!File.Exists(fullTarget))
                    {
                        var parent = Path.GetDirectoryName(fullTarget);
                        if (!string.IsNullOrEmpty(parent))
                            removedSkillOrAgentDirs.Add(parent);
                    }
                }
            }
            else if (File.Exists(fullTarget))
            {
                DeleteFileClearingReadOnly(fullTarget);
                Record(fullTarget);
                var parent = Path.GetDirectoryName(fullTarget);
                if (!string.IsNullOrEmpty(parent))
                    removedSkillOrAgentDirs.Add(parent);
            }
            else if (Directory.Exists(fullTarget))
            {
                DeleteDirectoryClearingReadOnly(fullTarget);
                Record(fullTarget);
                var parent = Path.GetDirectoryName(fullTarget);
                if (!string.IsNullOrEmpty(parent))
                    removedSkillOrAgentDirs.Add(parent);
            }
        }

        if (removedPaths.Count > 0)
            PruneEmptyManagedDirectories(host, removedSkillOrAgentDirs);

        return new T3BundleUninstallResult(removedPaths.Count > 0, removedPaths);
    }

    public static bool IsManagedBlockOnly(string path) =>
        ManagedBlockFile.IsOnlyManagedBlock(path);

    private static bool IsAllowedManifestTarget(
        HostEnvironment host,
        string bundleRoot,
        string target,
        out string fullTarget,
        out bool isAgentsMd)
    {
        fullTarget = string.Empty;
        isAgentsMd = false;

        if (string.IsNullOrWhiteSpace(target))
            return false;

        if (!Path.IsPathFullyQualified(target))
            return false;

        try
        {
            fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var normalizedTarget = fullTarget;
        var pathComparison = host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string[] exactAgentsMd =
        [
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".gemini", "AGENTS.md"))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".codex", "AGENTS.md"))),
        ];
        if (exactAgentsMd.Any(p => string.Equals(normalizedTarget, p, pathComparison)))
        {
            isAgentsMd = true;
            return true;
        }

        if (IsReparsePoint(fullTarget))
            return false;

        var fullBundleRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(bundleRoot));
        if (fullTarget.StartsWith(fullBundleRoot + Path.DirectorySeparatorChar, pathComparison))
            return true;

        var leaf = Path.GetFileName(fullTarget);
        if (!leaf.StartsWith("subcore-", pathComparison))
            return false;

        var parentDir = Path.GetDirectoryName(fullTarget);
        if (string.IsNullOrEmpty(parentDir))
            return false;

        var fullParent = Path.TrimEndingDirectorySeparator(parentDir);
        string[] allowedParents =
        [
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".agents", "skills"))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".gemini", "config", "skills"))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".claude", "skills"))),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(host.Home, ".claude", "agents"))),
        ];

        return allowedParents.Any(p => string.Equals(fullParent, p, pathComparison));
    }

    private static void PruneEmptyManagedDirectories(HostEnvironment host, HashSet<string> candidateParents)
    {
        string[] managedTree =
        [
            Path.Combine(host.Home, ".claude", "skills"),
            Path.Combine(host.Home, ".claude", "agents"),
            Path.Combine(host.Home, ".claude"),
            Path.Combine(host.Home, ".codex"),
            Path.Combine(host.Home, ".gemini", "config", "skills"),
            Path.Combine(host.Home, ".gemini", "config"),
            Path.Combine(host.Home, ".gemini"),
            Path.Combine(host.Home, ".agents", "skills"),
            Path.Combine(host.Home, ".agents"),
        ];

        var comparison = host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normalizedCandidates = new HashSet<string>(
            candidateParents.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))),
            host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var dir in managedTree)
        {
            var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            var shouldCheck = normalizedCandidates.Any(c =>
                string.Equals(c, fullDir, comparison) ||
                c.StartsWith(fullDir + Path.DirectorySeparatorChar, comparison));
            if (!shouldCheck || !Directory.Exists(fullDir))
                continue;

            try
            {
                if (!Directory.EnumerateFileSystemEntries(fullDir).Any())
                    Directory.Delete(fullDir, recursive: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static (bool Antigravity, bool Claude, bool Codex) ResolveEffectiveProviders(
        HostEnvironment host,
        string t3BaseDir,
        bool includeAntigravity,
        bool includeClaude,
        bool includeCodex)
    {
        var antigravity = includeAntigravity
            || Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "antigravity"))
            || Directory.Exists(Path.Combine(host.Home, ".gemini"));
        var claude = includeClaude
            || Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "claudeAgent"))
            || Directory.Exists(Path.Combine(host.Home, ".claude"));
        var codex = includeCodex
            || Directory.Exists(Path.Combine(t3BaseDir, "userdata", "providers", "codex"))
            || Directory.Exists(Path.Combine(host.Home, ".codex"));
        return (antigravity, claude, codex);
    }

    private static PluginLayout BuildManifestBundle(PluginLayout baseBundle, IReadOnlyList<string> managedTargets)
    {
        var files = new Dictionary<string, string>(baseBundle.Files, StringComparer.Ordinal);
        var manifestNode = JsonNode.Parse(files["manifest.json"])!.AsObject();
        manifestNode["managed_targets"] = new JsonArray(
            managedTargets.Select(t => JsonValue.Create(t)).ToArray<JsonNode?>());
        files["manifest.json"] = PluginBundle.Serialize(manifestNode);
        return new PluginLayout(files, baseBundle.EmptyDirs);
    }

    private static IReadOnlyList<string> ReadManifestTargets(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            return [];

        try
        {
            if (JsonNode.Parse(File.ReadAllText(manifestPath, AtomicFile.Utf8NoBom)) is not JsonObject root
                || root["managed_targets"] is not JsonArray arr)
                return [];

            var targets = new List<string>(arr.Count);
            foreach (var item in arr)
            {
                var path = item?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(path))
                    targets.Add(path);
            }

            return targets;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void CheckSkillLayouts(
        string root,
        IReadOnlyDictionary<string, PluginLayout> expected,
        string providerLabel,
        List<string> issues)
    {
        foreach (var (named, layout) in expected)
        {
            var dir = Path.Combine(root, named);
            if (!Directory.Exists(dir))
                issues.Add($"Missing {providerLabel} skill directory '{dir}'.");
            else if (!PluginBundle.Matches(dir, layout))
                issues.Add($"Outdated or drifted {providerLabel} skill directory '{dir}'.");
        }
    }

    private static void CheckManagedBlock(string path, string rulesMarkdown, string providerLabel, List<string> issues)
    {
        switch (ManagedBlockFile.Check(path, rulesMarkdown))
        {
            case ManagedBlockStatus.MissingFile:
                issues.Add($"Missing {providerLabel} rules file '{path}'.");
                break;
            case ManagedBlockStatus.Unreadable:
                issues.Add($"Could not read {providerLabel} rules file '{path}'.");
                break;
            case ManagedBlockStatus.Malformed:
                issues.Add($"Malformed Subcore managed block in {providerLabel} rules file '{path}': found '{BeginMarker}' without matching '{EndMarker}'.");
                break;
            case ManagedBlockStatus.MissingBlock:
                issues.Add($"Missing Subcore managed block in {providerLabel} rules file '{path}'.");
                break;
            case ManagedBlockStatus.Outdated:
                issues.Add($"Outdated Subcore managed block in {providerLabel} rules file '{path}'.");
                break;
        }
    }

    internal static bool UpsertManagedBlock(string path, string rulesMarkdown) =>
        ManagedBlockFile.Upsert(path, rulesMarkdown);

    internal static bool StripManagedBlock(string path) =>
        ManagedBlockFile.Strip(path, DeleteFileClearingReadOnly);

    private static bool WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && string.Equals(File.ReadAllText(path, AtomicFile.Utf8NoBom), content, StringComparison.Ordinal))
            return false;

        AtomicFile.WriteText(path, content);
        return true;
    }

    internal static bool SyncLayout(string dir, PluginLayout layout)
    {
        var relComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var expectedFiles = new HashSet<string>(
            layout.Files.Keys.Select(RelativePathHelpers.NormalizeRel),
            relComparer);
        var expectedDirs = new HashSet<string>(relComparer);
        foreach (var emptyDir in layout.EmptyDirs)
            RelativePathHelpers.AddDirAndParents(expectedDirs, RelativePathHelpers.NormalizeRel(emptyDir));
        foreach (var rel in expectedFiles)
        {
            var parent = Path.GetDirectoryName(rel);
            if (!string.IsNullOrEmpty(parent))
                RelativePathHelpers.AddDirAndParents(expectedDirs, parent);
        }

        EnsureNotReparsePointTree(dir, expectedDirs);

        if (PluginBundle.Matches(dir, layout))
            return false;

        Directory.CreateDirectory(dir);

        foreach (var (rel, content) in layout.Files)
            WriteIfChanged(Path.Combine(dir, rel), content);

        foreach (var emptyDir in layout.EmptyDirs)
            Directory.CreateDirectory(Path.Combine(dir, emptyDir));

        var (existingFiles, existingDirs) = WalkWithoutFollowingReparsePoints(dir);
        foreach (var file in existingFiles)
        {
            var rel = RelativePathHelpers.NormalizeRel(Path.GetRelativePath(dir, file));
            if (!expectedFiles.Contains(rel))
                DeleteFileClearingReadOnly(file);
        }

        var allDirs = existingDirs
            .OrderByDescending(d => d.Length)
            .ToList();
        foreach (var subDir in allDirs)
        {
            var rel = RelativePathHelpers.NormalizeRel(Path.GetRelativePath(dir, subDir));
            if (!expectedDirs.Contains(rel))
                DeleteDirectoryClearingReadOnly(subDir);
        }

        return true;
    }

    internal static void EnsureNotReparsePointTree(string dir, IEnumerable<string> expectedDirs)
    {
        var normalizedDir = Path.TrimEndingDirectorySeparator(dir);
        if (IsReparsePoint(normalizedDir))
            throw new SubcoreException($"Refusing to sync managed directory through symlink or reparse point: '{normalizedDir}'.");

        foreach (var relDir in expectedDirs)
        {
            var candidate = Path.TrimEndingDirectorySeparator(Path.Combine(normalizedDir, relDir));
            if (IsReparsePoint(candidate))
                throw new SubcoreException($"Refusing to sync managed directory through symlink or reparse point: '{candidate}'.");
        }
    }

    internal static bool IsReparsePoint(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(path);
        if (string.IsNullOrEmpty(normalized))
            return false;

        try
        {
            var fi = new FileInfo(normalized);
            if (fi.LinkTarget is not null)
                return true;

            var attrs = File.GetAttributes(normalized);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static (List<string> Files, List<string> Directories) WalkWithoutFollowingReparsePoints(string rootDir)
    {
        var files = new List<string>();
        var dirs = new List<string>();
        var normalizedRoot = Path.TrimEndingDirectorySeparator(rootDir);
        if (IsReparsePoint(normalizedRoot) || !Directory.Exists(normalizedRoot))
            return (files, dirs);

        var pending = new Stack<string>();
        pending.Push(normalizedRoot);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
                files.Add(file);

            foreach (var subDir in Directory.EnumerateDirectories(current))
            {
                dirs.Add(subDir);
                if (!IsReparsePoint(subDir))
                    pending.Push(subDir);
            }
        }

        return (files, dirs);
    }

    internal static void DeleteFileClearingReadOnly(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(path);
        var isReparse = IsReparsePoint(normalized);
        if (!isReparse && !File.Exists(normalized))
            return;

        if (!isReparse)
        {
            var attrs = File.GetAttributes(normalized);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(normalized, attrs & ~FileAttributes.ReadOnly);
        }

        File.Delete(normalized);
    }

    internal static void DeleteDirectoryClearingReadOnly(string path)
    {
        var normalized = Path.TrimEndingDirectorySeparator(path);
        var isReparse = IsReparsePoint(normalized);
        if (!isReparse && !Directory.Exists(normalized))
            return;

        if (isReparse)
        {
            try
            {
                var attrs = File.GetAttributes(normalized);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(normalized, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            Directory.Delete(normalized, recursive: false);
            return;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        foreach (var entry in Directory.EnumerateFileSystemEntries(normalized, "*", options))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        var rootAttrs = File.GetAttributes(normalized);
        if ((rootAttrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(normalized, rootAttrs & ~FileAttributes.ReadOnly);

        Directory.Delete(normalized, recursive: true);
    }
}
