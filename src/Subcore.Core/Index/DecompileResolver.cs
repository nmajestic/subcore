using System.Collections.Concurrent;
using ICSharpCode.Decompiler.Metadata;

namespace Subcore.Core.Index;

public sealed class DecompileResolver : IAssemblyResolver, IDisposable
{
    private readonly UniversalAssemblyResolver _inner;
    private readonly IReadOnlyList<string> _searchDirs;
    private readonly ConcurrentDictionary<string, MetadataFile?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<PEFile> _ownedPeFiles = [];
    private readonly List<SkippedAssembly> _skipped = [];
    private readonly HashSet<(string Assembly, string Path, string Reason)> _skippedKeys = [];
    private readonly Lock _skippedLock = new();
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
        var seen = new HashSet<string>(StringComparer.FromComparison(PathHelpers.PathComparison));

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

    public IReadOnlyList<SkippedAssembly> GetSkippedAssemblies()
    {
        lock (_skippedLock)
            return [.. _skipped];
    }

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

            var isRedirected = redirectedName is not null &&
                !string.Equals(redirectedName, name.Name, StringComparison.Ordinal);
            var resolved = ResolveUncached(name, lookupName, isRedirected);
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
            var pe = TryOpenPeFile(moduleName, candidate);
            if (pe is not null)
                return pe;
        }

        try
        {
            return _inner.ResolveModule(mainModule, moduleName);
        }
        catch (Exception ex) when (IsExpectedResolutionException(ex))
        {
            RecordSkipped(moduleName, path: null, ex);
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
            var pe = TryOpenPeFile(lookupName, filePath);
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
        catch (Exception ex) when (IsExpectedResolutionException(ex))
        {
            RecordSkipped(lookupName, path: null, ex);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RecordSkipped(assemblyName, dir, ex);
            }
        }

        return null;
    }

    private PEFile? TryOpenPeFile(string assemblyName, string path)
    {
        try
        {
            var peFile = PeFiles.Open(path);
            _ownedPeFiles.Add(peFile);
            return peFile;
        }
        catch (Exception ex) when (IsExpectedPeLoadException(ex))
        {
            RecordSkipped(assemblyName, path, ex);
            return null;
        }
    }

    private void RecordSkipped(string assembly, string? path, Exception ex)
    {
        var reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        var key = (assembly.ToLowerInvariant(), (path ?? string.Empty).ToLowerInvariant(), reason);
        lock (_skippedLock)
        {
            if (_skippedKeys.Add(key))
                _skipped.Add(new SkippedAssembly(assembly, path, reason));
        }
    }

    private static bool IsExpectedPeLoadException(Exception ex) =>
        ex is BadImageFormatException
            or MetadataFileNotSupportedException
            or IOException
            or UnauthorizedAccessException;

    private static bool IsExpectedResolutionException(Exception ex) =>
        ex is ResolutionException
            or BadImageFormatException
            or MetadataFileNotSupportedException
            or IOException
            or UnauthorizedAccessException;
}
