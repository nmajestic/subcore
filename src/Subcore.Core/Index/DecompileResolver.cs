using System.Collections.Concurrent;
using ICSharpCode.Decompiler.Metadata;

namespace Subcore.Core.Index;

/// <summary>
/// Assembly resolver for <c>ICSharpCode.Decompiler</c> that honors <see cref="AssemblyRedirects"/>,
/// searches primary and additional directories (with case-insensitive fallback on Linux),
/// and never throws on missing optional assemblies.
/// </summary>
public sealed class DecompileResolver : IAssemblyResolver, IDisposable
{
    private readonly UniversalAssemblyResolver _inner;
    private readonly IReadOnlyList<string> _searchDirs;
    private readonly ConcurrentDictionary<string, MetadataFile?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<PEFile> _ownedPeFiles = [];
    private readonly object _resolveLock = new();
    private bool _disposed;

    public DecompileResolver(
        string primaryAssemblyPath,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryAssemblyPath);

        Redirects = redirects ?? AssemblyRedirects.Empty;
        _inner = new UniversalAssemblyResolver(primaryAssemblyPath, throwOnError: false, targetFramework: null);

        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void TryAddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;

            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
            {
                dirs.Add(full);
                _inner.AddSearchDirectory(full);
            }
        }

        TryAddDir(Path.GetDirectoryName(Path.GetFullPath(primaryAssemblyPath)));

        if (additionalSearchDirs is not null)
        {
            foreach (var dir in additionalSearchDirs)
                TryAddDir(dir);
        }

        _searchDirs = dirs;
    }

    public AssemblyRedirects Redirects { get; }

    public MetadataFile? Resolve(IAssemblyReference name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        if (Redirects.TryRedirect(name.Name, out var redirectedName) && redirectedName is null)
            return null;

        var lookupName = redirectedName ?? name.Name;
        if (string.IsNullOrWhiteSpace(lookupName))
            return null;

        if (_cache.TryGetValue(lookupName, out var cached))
            return cached;

        lock (_resolveLock)
        {
            if (_cache.TryGetValue(lookupName, out cached))
                return cached;

            var resolved = ResolveUncached(name, lookupName, isRedirected: redirectedName is not null && !string.Equals(redirectedName, name.Name, StringComparison.Ordinal));
            _cache[lookupName] = resolved;
            return resolved;
        }
    }

    public Task<MetadataFile?> ResolveAsync(IAssemblyReference name) =>
        Task.FromResult(Resolve(name));

    public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mainModule);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);

        var mainDir = Path.GetDirectoryName(mainModule.FileName) ?? string.Empty;
        var candidate = Path.Combine(mainDir, moduleName);
        if (File.Exists(candidate))
        {
            var pe = TryOpenPeFile(candidate);
            if (pe is not null)
                return pe;
        }

        try
        {
            return _inner.ResolveModule(mainModule, moduleName);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) =>
        Task.FromResult(ResolveModule(mainModule, moduleName));

    public IDisposable? BeginSnapshot() => _inner.BeginSnapshot();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        while (_ownedPeFiles.TryTake(out var peFile))
            peFile.Dispose();
    }

    private MetadataFile? ResolveUncached(IAssemblyReference originalRef, string lookupName, bool isRedirected)
    {
        var filePath = FindAssemblyFile(lookupName);
        if (filePath is not null)
        {
            var pe = TryOpenPeFile(filePath);
            if (pe is not null)
                return pe;
        }

        try
        {
            var targetRef = isRedirected
                ? AssemblyNameReference.Parse(lookupName)
                : originalRef;
            return _inner.Resolve(targetRef);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? FindAssemblyFile(string assemblyName)
    {
        var targetFileName = $"{assemblyName}.dll";

        foreach (var dir in _searchDirs)
        {
            var exactPath = Path.Combine(dir, targetFileName);
            if (File.Exists(exactPath))
                return exactPath;

            if (!Directory.Exists(dir))
                continue;

            try
            {
                foreach (var candidate in Directory.EnumerateFiles(dir, "*.dll"))
                {
                    if (string.Equals(Path.GetFileName(candidate), targetFileName, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private PEFile? TryOpenPeFile(string path)
    {
        try
        {
            var peFile = new PEFile(path);
            _ownedPeFiles.Add(peFile);
            return peFile;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
