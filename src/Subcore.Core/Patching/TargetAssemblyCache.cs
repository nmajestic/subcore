using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

internal sealed class TargetAssemblyCache : IDisposable
{
    private readonly Dictionary<string, (PEFile Pe, DecompilerTypeSystem Ts, DecompileResolver Resolver)> _loaded =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly AssemblyRedirects _redirects;
    private readonly IReadOnlyList<string> _searchDirs;

    public TargetAssemblyCache(AssemblyRedirects redirects, IReadOnlyList<string> searchDirs)
    {
        _redirects = redirects;
        _searchDirs = searchDirs;
    }

    public (PEFile Pe, DecompilerTypeSystem Ts)? GetOrOpen(string? assemblyPath)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            return null;

        var full = Path.GetFullPath(assemblyPath);
        if (_loaded.TryGetValue(full, out var existing))
            return (existing.Pe, existing.Ts);

        var pe = PeFiles.Open(full);
        DecompileResolver? resolver = null;
        try
        {
            resolver = new DecompileResolver(full, _redirects, _searchDirs);
            var ts = new DecompilerTypeSystem(pe, resolver);
            _loaded[full] = (pe, ts, resolver);
            return (pe, ts);
        }
        catch
        {
            resolver?.Dispose();
            pe.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var entry in _loaded.Values)
        {
            entry.Pe.Dispose();
            entry.Resolver.Dispose();
        }

        _loaded.Clear();
    }
}
