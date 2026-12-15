using System.Text.Json;

namespace Subcore.Core.Index;

public sealed class AssemblyRedirects
{
    private const string RuntimeConfigFileName = "RimWorld.runtimeconfig.json";
    private const string RedirectsPropertyName = "WaylithClr.AssemblyNameRedirects";

    private readonly Dictionary<string, string?> _exactRules;
    private readonly IReadOnlyList<(string Prefix, string? Target)> _wildcardRules;

    private AssemblyRedirects(
        Dictionary<string, string?> exactRules,
        IReadOnlyList<(string Prefix, string? Target)> wildcardRules)
    {
        _exactRules = exactRules;
        _wildcardRules = wildcardRules;
    }

    public static AssemblyRedirects Empty { get; } = new(
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
        []);

    public static AssemblyRedirects LoadFromGameDir(string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir))
            return Empty;

        var configPath = Path.Combine(gameDir, RuntimeConfigFileName);
        if (!File.Exists(configPath))
            return Empty;

        using var stream = File.OpenRead(configPath);
        using var doc = JsonDocument.Parse(stream);

        if (!doc.RootElement.TryGetProperty("runtimeOptions", out var runtimeOptions) ||
            !runtimeOptions.TryGetProperty("configProperties", out var configProps) ||
            !configProps.TryGetProperty(RedirectsPropertyName, out var redirectsElement) ||
            redirectsElement.ValueKind != JsonValueKind.String)
        {
            return Empty;
        }

        return Parse(redirectsElement.GetString());
    }

    public static AssemblyRedirects Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Empty;

        var exact = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var wildcards = new List<(string Prefix, string? Target)>();

        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eqIdx = entry.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            var pattern = entry[..eqIdx].Trim();
            var targetRaw = entry[(eqIdx + 1)..].Trim();
            var target = targetRaw.Length == 0 ? null : targetRaw;

            if (pattern.EndsWith('*'))
            {
                var prefix = pattern[..^1];
                wildcards.Add((prefix, target));
            }
            else
            {
                exact[pattern] = target;
            }
        }

        wildcards.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));

        return new AssemblyRedirects(exact, wildcards);
    }

    /// <summary>
    /// Attempts to redirect <paramref name="assemblyName"/>.
    /// Exact matches take precedence over wildcard <c>*</c> suffix matches (longest prefix wins).
    /// Returns <c>true</c> if a rule matched (with <paramref name="targetAssemblyName"/> set to <c>null</c>
    /// when explicitly suppressed), or <c>false</c> with <paramref name="targetAssemblyName"/> equal to
    /// <paramref name="assemblyName"/> when no rule matched.
    /// </summary>
    public bool TryRedirect(string assemblyName, out string? targetAssemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName))
        {
            targetAssemblyName = assemblyName;
            return false;
        }

        if (_exactRules.TryGetValue(assemblyName, out var exactTarget))
        {
            targetAssemblyName = exactTarget;
            return true;
        }

        foreach (var (prefix, target) in _wildcardRules)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                targetAssemblyName = target;
                return true;
            }
        }

        targetAssemblyName = assemblyName;
        return false;
    }

    public string? ResolveName(string assemblyName)
    {
        TryRedirect(assemblyName, out var target);
        return target;
    }
}
