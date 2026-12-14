using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Text;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

public sealed record DecompileProgress(
    string AssemblyName,
    int CompletedTypes,
    int TotalTypes,
    int FailedTypes);

public sealed record TypeDecompileResult(
    string TopLevelTypeId,
    string RelativeSourceFile,
    IReadOnlyList<(string TypeId, string SourceFile, int StartLine, int EndLine)> TypeLocations,
    IReadOnlyList<(string MemberId, string SourceFile, int StartLine, int EndLine)> MemberLocations,
    IReadOnlyList<SequencePointRow> SequencePoints,
    string? Error);

public sealed record DecompileSummary(
    int AssembliesProcessed,
    int TotalTypes,
    int DecompiledTypes,
    int FailedTypes,
    int MemberLocations,
    int SequencePoints,
    double Seconds);

/// <summary>
/// Decompiles game assemblies on demand (single type) or in parallel (full assembly/game)
/// into deterministic <c>.cs</c> files, recording type/member line spans and IL sequence points in SQLite.
/// </summary>
public static class GameDecompiler
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static DecompilerSettings CreateSettings() => new(LanguageVersion.Latest)
    {
        ThrowOnAssemblyResolveErrors = false,
        FileScopedNamespaces = true,
        UseExpressionBodyForCalculatedGetterOnlyProperties = false,
        RemoveDeadCode = false,
        ShowXmlDocumentation = false
    };

    /// <summary>
    /// Computes the deterministic POSIX-relative source path for a top-level type:
    /// <c>&lt;SanitizedAssembly&gt;/&lt;NamespacePath&gt;/&lt;SanitizedTypeName&gt;.cs</c>.
    /// </summary>
    public static string RelativeSourcePath(string assemblyName, string? ns, string topLevelTypeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(topLevelTypeName);

        var trimmedAssembly = assemblyName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? assemblyName[..^4]
            : assemblyName;

        var sanitizedAssembly = SanitizePathSegment(trimmedAssembly, "_Unknown");

        var namespacePath = string.IsNullOrWhiteSpace(ns)
            ? "_Global"
            : string.Join('/', ns.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(seg => SanitizePathSegment(seg, "_")));

        var sanitizedType = SanitizePathSegment(topLevelTypeName, "_Type");

        return $"{sanitizedAssembly}/{namespacePath}/{sanitizedType}.cs";
    }

    /// <summary>
    /// Decompiles a single top-level type (or the enclosing top-level type of a nested type ID) on demand,
    /// writes its <c>.cs</c> file under <paramref name="sourceDir"/>, and updates SQLite locations when <paramref name="db"/> is provided.
    /// Returns <c>null</c> if <paramref name="topLevelTypeId"/> is not found in <paramref name="assemblyPath"/>.
    /// </summary>
    public static TypeDecompileResult? DecompileType(
        string assemblyPath,
        string topLevelTypeId,
        string sourceDir,
        SqliteConnection? db = null,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(topLevelTypeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDir);

        using var peFile = new PEFile(assemblyPath);
        using var resolver = new DecompileResolver(assemblyPath, redirects, additionalSearchDirs);
        var settings = CreateSettings();
        var decompiler = new CSharpDecompiler(peFile, resolver, settings);

        var targetType = FindEnclosingTopLevelType(decompiler.TypeSystem.MainModule, topLevelTypeId);
        if (targetType is null)
            return null;

        var resolvedTopId = SymbolId.ForEntity(targetType);
        var assemblyName = string.IsNullOrWhiteSpace(peFile.Name)
            ? Path.GetFileNameWithoutExtension(assemblyPath)
            : peFile.Name;
        var relativePath = RelativeSourcePath(assemblyName, targetType.Namespace, GetMetadataTypeName(targetType));

        TypeDecompileResult result;
        try
        {
            var handle = (TypeDefinitionHandle)targetType.MetadataToken;
            result = DecompileTypeInternal(decompiler, handle, resolvedTopId, relativePath, sourceDir);
        }
        catch (Exception ex)
        {
            return new TypeDecompileResult(resolvedTopId, relativePath, [], [], [], ex.Message);
        }

        if (db is not null && result.Error is null)
            SymbolGraphSchema.UpdateSourceLocations(db, result.TypeLocations, result.MemberLocations, result.SequencePoints);

        return result;
    }

    /// <summary>
    /// Decompiles all eligible top-level types in <paramref name="assemblyPath"/> in parallel using thread-local
    /// <see cref="CSharpDecompiler"/> instances and flushes source locations + sequence points to <paramref name="db"/>.
    /// </summary>
    public static DecompileSummary DecompileAssembly(
        string assemblyPath,
        string sourceDir,
        SqliteConnection? db = null,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null,
        Action<DecompileProgress>? progress = null,
        int? maxDegreeOfParallelism = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDir);

        var sw = Stopwatch.StartNew();

        string assemblyName;
        List<(TypeDefinitionHandle Handle, string TypeId, string RelativePath)> workItems;

        using (var peFile = new PEFile(assemblyPath))
        using (var resolver = new DecompileResolver(assemblyPath, redirects, additionalSearchDirs))
        {
            assemblyName = string.IsNullOrWhiteSpace(peFile.Name)
                ? Path.GetFileNameWithoutExtension(assemblyPath)
                : peFile.Name;

            var typeSystem = new DecompilerTypeSystem(peFile, resolver);
            workItems = [];

            foreach (var typeDef in typeSystem.MainModule.TopLevelTypeDefinitions)
            {
                if (ShouldSkipTopLevelType(typeDef))
                    continue;

                var typeId = SymbolId.ForEntity(typeDef);
                var relativePath = RelativeSourcePath(assemblyName, typeDef.Namespace, GetMetadataTypeName(typeDef));
                workItems.Add(((TypeDefinitionHandle)typeDef.MetadataToken, typeId, relativePath));
            }
        }

        var totalTypes = workItems.Count;
        var decompiledTypes = 0;
        var failedTypes = 0;
        var completedTypes = 0;

        var typeLocations = new ConcurrentBag<(string TypeId, string SourceFile, int StartLine, int EndLine)>();
        var memberLocations = new ConcurrentBag<(string MemberId, string SourceFile, int StartLine, int EndLine)>();
        var sequencePoints = new ConcurrentBag<SequencePointRow>();

        var parallelism = maxDegreeOfParallelism ?? Math.Max(1, Environment.ProcessorCount);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = cancellationToken
        };

        var settings = CreateSettings();

        Parallel.ForEach(
            workItems,
            parallelOptions,
            () =>
            {
                var localPe = new PEFile(assemblyPath);
                var localResolver = new DecompileResolver(assemblyPath, redirects, additionalSearchDirs);
                var localDecompiler = new CSharpDecompiler(localPe, localResolver, settings);
                return new WorkerState(localPe, localResolver, localDecompiler);
            },
            (item, _, state) =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var res = DecompileTypeInternal(
                        state.Decompiler,
                        item.Handle,
                        item.TypeId,
                        item.RelativePath,
                        sourceDir);

                    if (res.Error is not null)
                    {
                        Interlocked.Increment(ref failedTypes);
                    }
                    else
                    {
                        Interlocked.Increment(ref decompiledTypes);

                        foreach (var tl in res.TypeLocations)
                            typeLocations.Add(tl);
                        foreach (var ml in res.MemberLocations)
                            memberLocations.Add(ml);
                        foreach (var sp in res.SequencePoints)
                            sequencePoints.Add(sp);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref failedTypes);
                }

                var completed = Interlocked.Increment(ref completedTypes);
                if (completed % 100 == 0 || completed == totalTypes)
                {
                    progress?.Invoke(new DecompileProgress(
                        assemblyName,
                        completed,
                        totalTypes,
                        Volatile.Read(ref failedTypes)));
                }

                return state;
            },
            state => state.Dispose());

        if (totalTypes == 0)
            progress?.Invoke(new DecompileProgress(assemblyName, 0, 0, 0));

        var dedupedTypes = DeduplicateTypeLocations(typeLocations);
        var dedupedMembers = DeduplicateMemberLocations(memberLocations);
        var dedupedSequencePoints = DeduplicateSequencePoints(sequencePoints);

        if (db is not null && (dedupedTypes.Count > 0 || dedupedMembers.Count > 0 || dedupedSequencePoints.Count > 0))
            SymbolGraphSchema.UpdateSourceLocations(db, dedupedTypes, dedupedMembers, dedupedSequencePoints);

        sw.Stop();
        return new DecompileSummary(
            AssembliesProcessed: 1,
            TotalTypes: totalTypes,
            DecompiledTypes: decompiledTypes,
            FailedTypes: failedTypes,
            MemberLocations: dedupedMembers.Count,
            SequencePoints: dedupedSequencePoints.Count,
            Seconds: sw.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// Decompiles all target game assemblies present in <paramref name="gameDir"/> in parallel
    /// and updates <see cref="BuildCachePaths.SymbolsDb"/>.
    /// </summary>
    public static DecompileSummary DecompileAll(
        string gameDir,
        BuildCachePaths cache,
        AssemblyRedirects? redirects = null,
        Action<DecompileProgress>? progress = null,
        int? maxDegreeOfParallelism = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);
        ArgumentNullException.ThrowIfNull(cache);

        var sw = Stopwatch.StartNew();
        redirects ??= AssemblyRedirects.LoadFromGameDir(gameDir);

        var dbExisted = File.Exists(cache.SymbolsDb);
        using var db = SymbolGraphSchema.Open(cache.SymbolsDb);
        if (!dbExisted)
            SymbolGraphSchema.Initialize(db);

        var assembliesProcessed = 0;
        var totalTypes = 0;
        var decompiledTypes = 0;
        var failedTypes = 0;
        var memberLocations = 0;
        var sequencePoints = 0;

        foreach (var assemblyFileName in BuildCache.TargetGameAssemblies)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var assemblyPath = Path.Combine(gameDir, assemblyFileName);
            if (!File.Exists(assemblyPath))
                continue;

            var summary = DecompileAssembly(
                assemblyPath,
                cache.SourceDir,
                db,
                redirects,
                additionalSearchDirs: null,
                progress,
                maxDegreeOfParallelism,
                cancellationToken);

            assembliesProcessed += summary.AssembliesProcessed;
            totalTypes += summary.TotalTypes;
            decompiledTypes += summary.DecompiledTypes;
            failedTypes += summary.FailedTypes;
            memberLocations += summary.MemberLocations;
            sequencePoints += summary.SequencePoints;
        }

        sw.Stop();
        return new DecompileSummary(
            AssembliesProcessed: assembliesProcessed,
            TotalTypes: totalTypes,
            DecompiledTypes: decompiledTypes,
            FailedTypes: failedTypes,
            MemberLocations: memberLocations,
            SequencePoints: sequencePoints,
            Seconds: sw.Elapsed.TotalSeconds);
    }

    private static TypeDecompileResult DecompileTypeInternal(
        CSharpDecompiler decompiler,
        TypeDefinitionHandle handle,
        string topLevelTypeId,
        string relativePath,
        string sourceDir)
    {
        var syntaxTree = decompiler.DecompileTypes([handle]);

        string code;
        using (var sw = new StringWriter { NewLine = "\n" })
        {
            var tokenWriter = TokenWriter.WrapInWriterThatSetsLocationsInAST(new TextWriterTokenWriter(sw));
            var visitor = new CSharpOutputVisitor(tokenWriter, FormattingOptionsFactory.CreateAllman());
            syntaxTree.AcceptVisitor(visitor);
            code = sw.ToString();
        }

        if (code.Contains('\r', StringComparison.Ordinal))
            code = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        if (!code.EndsWith('\n'))
            code += "\n";

        var rawSequencePoints = decompiler.CreateSequencePoints(syntaxTree);

        var typeLocations = new List<(string TypeId, string SourceFile, int StartLine, int EndLine)>();
        var memberLocations = new List<(string MemberId, string SourceFile, int StartLine, int EndLine)>();

        CollectAstLocations(syntaxTree, relativePath, typeLocations, memberLocations);

        var dedupedTypes = DeduplicateTypeLocations(typeLocations);
        var dedupedMembers = DeduplicateMemberLocations(memberLocations);
        var sequencePointRows = ExtractSequencePoints(rawSequencePoints);

        var fullPath = Path.Combine(sourceDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        WriteFileAtomically(fullPath, code);

        return new TypeDecompileResult(
            topLevelTypeId,
            relativePath,
            dedupedTypes,
            dedupedMembers,
            sequencePointRows,
            Error: null);
    }

    private static void CollectAstLocations(
        SyntaxTree syntaxTree,
        string relativeSourceFile,
        List<(string TypeId, string SourceFile, int StartLine, int EndLine)> typeLocations,
        List<(string MemberId, string SourceFile, int StartLine, int EndLine)> memberLocations)
    {
        foreach (var node in syntaxTree.Descendants)
        {
            switch (node)
            {
                case TypeDeclaration or DelegateDeclaration:
                    {
                        if (node.StartLocation.Line > 0 && node.GetSymbol() is ITypeDefinition typeDef)
                        {
                            var endLine = Math.Max(node.StartLocation.Line, node.EndLocation.Line);
                            typeLocations.Add((SymbolId.ForEntity(typeDef), relativeSourceFile, node.StartLocation.Line, endLine));
                        }
                        break;
                    }

                case MethodDeclaration
                    or ConstructorDeclaration
                    or DestructorDeclaration
                    or OperatorDeclaration
                    or PropertyDeclaration
                    or IndexerDeclaration
                    or CustomEventDeclaration
                    or Accessor
                    or EnumMemberDeclaration:
                    {
                        if (node.StartLocation.Line > 0 && node.GetSymbol() is IMember member)
                        {
                            var endLine = Math.Max(node.StartLocation.Line, node.EndLocation.Line);
                            memberLocations.Add((SymbolId.ForEntity(member), relativeSourceFile, node.StartLocation.Line, endLine));
                        }
                        break;
                    }

                case FieldDeclaration fieldDecl:
                    CollectVariableDeclaration(fieldDecl, fieldDecl.Variables, relativeSourceFile, memberLocations);
                    break;

                case EventDeclaration eventDecl:
                    CollectVariableDeclaration(eventDecl, eventDecl.Variables, relativeSourceFile, memberLocations);
                    break;
            }
        }
    }

    private static void CollectVariableDeclaration(
        EntityDeclaration decl,
        AstNodeCollection<VariableInitializer> variables,
        string relativeSourceFile,
        List<(string MemberId, string SourceFile, int StartLine, int EndLine)> memberLocations)
    {
        if (decl.StartLocation.Line <= 0)
            return;

        var endLine = Math.Max(decl.StartLocation.Line, decl.EndLocation.Line);
        var added = false;

        foreach (var variable in variables)
        {
            if (variable.GetSymbol() is IMember member)
            {
                memberLocations.Add((SymbolId.ForEntity(member), relativeSourceFile, decl.StartLocation.Line, endLine));
                added = true;
            }
        }

        if (!added && decl.GetSymbol() is IMember declMember)
            memberLocations.Add((SymbolId.ForEntity(declMember), relativeSourceFile, decl.StartLocation.Line, endLine));
    }

    private static List<SequencePointRow> ExtractSequencePoints(
        Dictionary<ICSharpCode.Decompiler.IL.ILFunction, List<ICSharpCode.Decompiler.DebugInfo.SequencePoint>> raw)
    {
        var seen = new HashSet<(string MemberId, int IlOffset)>();
        var result = new List<SequencePointRow>();

        foreach (var (ilFunc, spList) in raw)
        {
            var method = ilFunc.Method;
            if (method is null)
                continue;

            if (IsCompilerGeneratedName(method.Name) ||
                (method.DeclaringType is not null && IsCompilerGeneratedName(method.DeclaringType.Name)))
            {
                continue;
            }

            var memberId = SymbolId.ForEntity(method.MemberDefinition);

            foreach (var sp in spList)
            {
                if (sp.IsHidden || sp.StartLine <= 0)
                    continue;

                if (seen.Add((memberId, sp.Offset)))
                {
                    result.Add(new SequencePointRow(
                        memberId,
                        sp.Offset,
                        sp.EndOffset,
                        sp.StartLine,
                        sp.EndLine,
                        sp.StartColumn,
                        sp.EndColumn));
                }
            }
        }

        return result;
    }

    private static List<(string TypeId, string SourceFile, int StartLine, int EndLine)> DeduplicateTypeLocations(
        IEnumerable<(string TypeId, string SourceFile, int StartLine, int EndLine)> source)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string TypeId, string SourceFile, int StartLine, int EndLine)>();

        foreach (var item in source)
        {
            if (seen.Add(item.TypeId))
                result.Add(item);
        }

        return result;
    }

    private static List<(string MemberId, string SourceFile, int StartLine, int EndLine)> DeduplicateMemberLocations(
        IEnumerable<(string MemberId, string SourceFile, int StartLine, int EndLine)> source)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string MemberId, string SourceFile, int StartLine, int EndLine)>();

        foreach (var item in source)
        {
            if (seen.Add(item.MemberId))
                result.Add(item);
        }

        return result;
    }

    private static List<SequencePointRow> DeduplicateSequencePoints(IEnumerable<SequencePointRow> source)
    {
        var seen = new HashSet<(string MemberId, int IlOffset)>();
        var result = new List<SequencePointRow>();

        foreach (var sp in source)
        {
            if (seen.Add((sp.MemberId, sp.IlOffset)))
                result.Add(sp);
        }

        return result;
    }

    private static ITypeDefinition? FindEnclosingTopLevelType(IModule mainModule, string typeId)
    {
        foreach (var topLevel in mainModule.TopLevelTypeDefinitions)
        {
            if (string.Equals(SymbolId.ForEntity(topLevel), typeId, StringComparison.Ordinal))
                return topLevel;
        }

        foreach (var typeDef in mainModule.TypeDefinitions)
        {
            if (string.Equals(SymbolId.ForEntity(typeDef), typeId, StringComparison.Ordinal))
            {
                var current = typeDef;
                while (current.DeclaringTypeDefinition is not null)
                    current = current.DeclaringTypeDefinition;
                return current;
            }
        }

        return null;
    }

    private static bool ShouldSkipTopLevelType(ITypeDefinition typeDef)
    {
        if (typeDef.DeclaringType is not null)
            return true;

        var name = typeDef.Name;
        if (string.Equals(name, "<Module>", StringComparison.Ordinal))
            return true;

        if (name.StartsWith('<') || name.Contains("<>", StringComparison.Ordinal))
            return true;

        if (name.Contains('<', StringComparison.Ordinal) &&
            typeDef.GetAttributes().Any(a =>
                string.Equals(a.AttributeType.FullName, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }

    private static bool IsCompilerGeneratedName(string? name) =>
        !string.IsNullOrEmpty(name) && (name.Contains('<', StringComparison.Ordinal) || name.Contains('>', StringComparison.Ordinal));

    private static string GetMetadataTypeName(ITypeDefinition typeDef) =>
        typeDef.TypeParameterCount > 0 ? $"{typeDef.Name}`{typeDef.TypeParameterCount}" : typeDef.Name;

    private static string SanitizePathSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var isSafe = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-';
            sb.Append(isSafe ? ch : '_');
        }

        var result = sb.ToString();
        return result is "." or ".." ? fallback : result;
    }

    private static void WriteFileAtomically(string fullPath, string content)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(
            dir ?? string.Empty,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            throw;
        }
    }

    private sealed class WorkerState(PEFile peFile, DecompileResolver resolver, CSharpDecompiler decompiler) : IDisposable
    {
        public CSharpDecompiler Decompiler { get; } = decompiler;

        public void Dispose()
        {
            resolver.Dispose();
            peFile.Dispose();
        }
    }
}
