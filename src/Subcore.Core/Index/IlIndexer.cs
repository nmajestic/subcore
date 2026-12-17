using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using System.Text.Json;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

public sealed record SkippedAssembly(
    string Assembly,
    string? Path,
    string Reason)
{
    public string FormatWarning() =>
        string.IsNullOrEmpty(Path)
            ? $"Skipped assembly '{Assembly}': {Reason}"
            : $"Skipped assembly '{Assembly}' ({Path}): {Reason}";
}

public sealed record IndexAssemblyResult(
    string AssemblyName,
    int TypeCount,
    int MemberCount,
    int EdgeCount,
    int AttributeCount,
    double Seconds,
    IReadOnlyList<SkippedAssembly> SkippedAssemblies);

internal sealed class IndexAssemblyResolver : IAssemblyResolver, IDisposable
{
    private readonly AssemblyRedirects _redirects;
    private readonly List<string> _searchDirs;
    private readonly UniversalAssemblyResolver _fallback;
    private readonly ConcurrentDictionary<string, MetadataFile?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PEFile> _ownedFiles = [];
    private readonly Lock _ownedLock = new();
    private readonly List<SkippedAssembly> _skipped = [];
    private readonly HashSet<(string Assembly, string Path, string Reason)> _skippedKeys = [];
    private readonly Lock _skippedLock = new();

    public IndexAssemblyResolver(
        string mainAssemblyPath,
        AssemblyRedirects? redirects,
        IEnumerable<string>? additionalSearchDirs)
    {
        _redirects = redirects ?? AssemblyRedirects.Empty;
        _searchDirs = [];

        var mainDir = Path.GetDirectoryName(Path.GetFullPath(mainAssemblyPath));
        if (!string.IsNullOrEmpty(mainDir) && Directory.Exists(mainDir))
            _searchDirs.Add(mainDir);

        if (additionalSearchDirs is not null)
        {
            foreach (var dir in additionalSearchDirs)
            {
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    var full = Path.GetFullPath(dir);
                    if (!_searchDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                        _searchDirs.Add(full);
                }
            }
        }

        _fallback = new UniversalAssemblyResolver(mainAssemblyPath, throwOnError: false, targetFramework: null);
    }

    public MetadataFile? Resolve(IAssemblyReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        var targetName = _redirects.ResolveName(reference.Name);
        if (string.IsNullOrEmpty(targetName))
            return null;

        return _cache.GetOrAdd(targetName, name => LoadAssembly(name, reference));
    }

    public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference) =>
        Task.FromResult(Resolve(reference));

    public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName)
    {
        try
        {
            return _fallback.ResolveModule(mainModule, moduleName);
        }
        catch (Exception ex) when (IsExpectedResolutionException(ex))
        {
            RecordSkipped(moduleName, path: null, ex);
            return null;
        }
    }

    public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) =>
        Task.FromResult(ResolveModule(mainModule, moduleName));

    public IDisposable BeginSnapshot() => NoOpDisposable.Instance;

    public IReadOnlyList<SkippedAssembly> GetSkippedAssemblies()
    {
        lock (_skippedLock)
            return [.. _skipped];
    }

    private MetadataFile? LoadAssembly(string targetName, IAssemblyReference originalRef)
    {
        var fileName = targetName + ".dll";
        foreach (var dir in _searchDirs)
        {
            var exact = Path.Combine(dir, fileName);
            if (File.Exists(exact))
                return TrackFile(targetName, exact);

            // Case-insensitive filename fallback on Linux.
            string? match = null;
            try
            {
                match = Directory.EnumerateFiles(dir, "*.dll")
                    .FirstOrDefault(p => string.Equals(
                        Path.GetFileName(p),
                        fileName,
                        StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RecordSkipped(targetName, dir, ex);
            }

            if (match is not null)
                return TrackFile(targetName, match);
        }

        try
        {
            var effectiveRef = string.Equals(targetName, originalRef.Name, StringComparison.OrdinalIgnoreCase)
                ? originalRef
                : new RedirectedAssemblyReference(originalRef, targetName);
            return _fallback.Resolve(effectiveRef);
        }
        catch (Exception ex) when (IsExpectedResolutionException(ex))
        {
            RecordSkipped(targetName, path: null, ex);
            return null;
        }
    }

    private PEFile? TrackFile(string assemblyName, string path)
    {
        try
        {
            var pe = PeFiles.Open(path);
            lock (_ownedLock)
                _ownedFiles.Add(pe);
            return pe;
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

    public void Dispose()
    {
        lock (_ownedLock)
        {
            foreach (var pe in _ownedFiles)
                pe.Dispose();
            _ownedFiles.Clear();
        }
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class RedirectedAssemblyReference(IAssemblyReference inner, string name) : IAssemblyReference
    {
        public string Name => name;
        public string FullName => name;
        public Version? Version => inner.Version;
        public string? Culture => inner.Culture;
        public byte[]? PublicKeyToken => inner.PublicKeyToken;
        public bool IsWindowsRuntime => inner.IsWindowsRuntime;
        public bool IsRetargetable => inner.IsRetargetable;
    }
}

public static class IlIndexer
{
    public static IndexAssemblyResult IndexAssembly(
        string assemblyPath,
        SqliteConnection db,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null,
        string? modPackageId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        ArgumentNullException.ThrowIfNull(db);

        var sw = Stopwatch.StartNew();
        var fullPath = Path.GetFullPath(assemblyPath);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fullPath)));

        using var peFile = PeFiles.Open(fullPath);
        using var resolver = new IndexAssemblyResolver(fullPath, redirects, additionalSearchDirs);
        var typeSystem = new DecompilerTypeSystem(peFile, resolver);
        var mainModule = typeSystem.MainModule;
        var metadata = peFile.Metadata;

        var assemblyName = peFile.Name;
        var version = metadata.IsAssembly
            ? metadata.GetAssemblyDefinition().Version.ToString()
            : "0.0.0.0";
        var mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid).ToString("D");

        var assemblyRow = new AssemblyRow(
            assemblyName,
            version,
            mvid,
            sha256,
            fullPath,
            modPackageId,
            DateTimeOffset.UtcNow);

        var types = new List<TypeRow>();
        var typeInterfaces = new List<(string TypeId, string InterfaceId)>();
        var members = new List<MemberRow>();
        var attributes = new List<AttributeRow>();
        var edgeMap = new Dictionary<(string SourceId, string TargetId, string Kind), string?>();

        var userMethods = new List<(IMethod Method, string MemberId)>();
        var allTypeDefs = mainModule.TypeDefinitions.ToList();

        foreach (var attr in mainModule.GetAssemblyAttributes())
        {
            attributes.Add(new AttributeRow(
                assemblyName,
                "assembly",
                SymbolId.ForType(attr.AttributeType),
                FormatAttributeArgumentsJson(attr)));
        }

        foreach (var typeDef in allTypeDefs)
        {
            if (IsCompilerGeneratedType(typeDef))
                continue;

            var typeId = SymbolId.ForEntity(typeDef);
            var baseTypeId = ResolveDirectBaseTypeId(typeDef);
            var genericParamsJson = typeDef.TypeParameters.Count == 0
                ? "[]"
                : JsonSerializer.Serialize(typeDef.TypeParameters.Select(tp => tp.Name));
            var declaringTypeId = typeDef.DeclaringTypeDefinition is not null
                ? SymbolId.ForEntity(typeDef.DeclaringTypeDefinition)
                : null;

            types.Add(new TypeRow(
                typeId,
                assemblyName,
                typeDef.Namespace,
                typeDef.Name,
                typeDef.FullName,
                MapTypeKind(typeDef.Kind),
                MapAccessibility(typeDef.Accessibility),
                typeDef.IsAbstract,
                typeDef.IsSealed,
                typeDef.IsStatic,
                baseTypeId,
                genericParamsJson,
                declaringTypeId,
                MetadataTokens.GetToken(typeDef.MetadataToken),
                null,
                null,
                null));

            foreach (var baseType in typeDef.DirectBaseTypes)
            {
                if (baseType.Kind == TypeKind.Interface)
                {
                    var ifaceId = SymbolId.ForType(baseType.GetDefinition() ?? baseType);
                    typeInterfaces.Add((typeId, ifaceId));
                }
            }

            foreach (var attr in typeDef.GetAttributes())
            {
                attributes.Add(new AttributeRow(
                    typeId,
                    "type",
                    SymbolId.ForType(attr.AttributeType),
                    FormatAttributeArgumentsJson(attr)));
            }

            foreach (var member in EnumerateMembersToIndex(typeDef))
            {
                var memberId = SymbolId.ForEntity(member);
                var isCtor = member is IMethod { IsConstructor: true };
                var returnTypeId = isCtor
                    ? null
                    : SymbolId.ForType(member.ReturnType.GetDefinition() ?? member.ReturnType);
                var returnTypeName = isCtor
                    ? null
                    : SymbolId.ShortTypeName(SymbolId.ForType(member.ReturnType));

                string? ilHash = null;
                if (member is IMethod method)
                {
                    if (method.MetadataToken is { IsNil: false } mh && mh.Kind == HandleKind.MethodDefinition)
                    {
                        ilHash = IlBodyHasher.ComputeHash(peFile, mainModule, (MethodDefinitionHandle)mh, method);
                        userMethods.Add((method, memberId));
                    }
                }

                members.Add(new MemberRow(
                    memberId,
                    typeId,
                    assemblyName,
                    MapMemberKind(member),
                    member.Name,
                    FormatMemberSignature(member),
                    returnTypeId,
                    returnTypeName,
                    MapAccessibility(member.Accessibility),
                    member.IsStatic,
                    member.IsVirtual,
                    member.IsOverride,
                    member.IsAbstract,
                    MetadataTokens.GetToken(member.MetadataToken),
                    ilHash,
                    null,
                    null,
                    null));

                foreach (var attr in member.GetAttributes())
                {
                    attributes.Add(new AttributeRow(
                        memberId,
                        "member",
                        SymbolId.ForType(attr.AttributeType),
                        FormatAttributeArgumentsJson(attr)));
                }

                if (typeDef.Kind != TypeKind.Interface)
                {
                    if (member.IsOverride)
                    {
                        var overridden = InheritanceHelper
                            .GetBaseMembers(member, includeImplementedInterfaces: false)
                            .FirstOrDefault();
                        if (overridden is not null)
                        {
                            AddEdge(edgeMap, memberId, SymbolId.ForEntity(overridden.MemberDefinition), EdgeKinds.Override, null);
                        }
                    }

                    var implementedIfaces = new HashSet<IMember>(member.ExplicitlyImplementedInterfaceMembers);
                    foreach (var baseMember in InheritanceHelper.GetBaseMembers(member, includeImplementedInterfaces: true))
                    {
                        if (baseMember.DeclaringTypeDefinition?.Kind == TypeKind.Interface)
                            implementedIfaces.Add(baseMember);
                    }

                    foreach (var ifaceMember in implementedIfaces)
                    {
                        AddEdge(edgeMap, memberId, SymbolId.ForEntity(ifaceMember.MemberDefinition), EdgeKinds.Implements, null);
                    }
                }

                EmitSignatureTypeRefs(edgeMap, member, memberId, isCtor);
            }
        }

        var compilerGeneratedOwners = ResolveCompilerGeneratedOwners(peFile, mainModule, allTypeDefs);

        foreach (var (method, memberId) in userMethods)
        {
            ExtractMethodBodyEdges(peFile, mainModule, method, memberId, null, edgeMap);
        }

        foreach (var (genMethod, ownerId, viaLabel) in compilerGeneratedOwners)
        {
            ExtractMethodBodyEdges(peFile, mainModule, genMethod, ownerId, viaLabel, edgeMap);
        }

        var edgeList = edgeMap.Select(kvp =>
            new EdgeRow(kvp.Key.SourceId, kvp.Key.TargetId, kvp.Key.Kind, kvp.Value)).ToList();

        SymbolGraphSchema.DeleteAssemblyData(db, assemblyName);
        SymbolGraphSchema.InsertBatch(
            db,
            assemblyRow,
            types,
            typeInterfaces,
            members,
            edgeList,
            attributes);

        sw.Stop();
        return new IndexAssemblyResult(
            assemblyName,
            types.Count,
            members.Count,
            edgeList.Count,
            attributes.Count,
            sw.Elapsed.TotalSeconds,
            resolver.GetSkippedAssemblies());
    }

    private static List<(IMethod Method, string OwnerMethodId, string ViaLabel)> ResolveCompilerGeneratedOwners(
        PEFile peFile,
        MetadataModule mainModule,
        List<ITypeDefinition> allTypeDefs)
    {
        var typeOwners = new Dictionary<ITypeDefinition, IMethod>();
        var methodOwners = new Dictionary<IMethod, IMethod>();
        var allMethods = new List<IMethod>();
        var compilerGenMethods = new List<IMethod>();

        foreach (var typeDef in allTypeDefs)
        {
            var isGenType = IsCompilerGeneratedType(typeDef);
            foreach (var method in EnumerateAllMethodsWithAccessors(typeDef))
            {
                allMethods.Add(method);
                if (isGenType || IsCompilerGeneratedHelperMember(method))
                    compilerGenMethods.Add(method);

                foreach (var attr in method.GetAttributes())
                {
                    var attrFullName = attr.AttributeType.FullName;
                    if (attrFullName is
                        "System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
                        "System.Runtime.CompilerServices.AsyncStateMachineAttribute" or
                        "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")
                    {
                        if (attr.FixedArguments.Length > 0 && attr.FixedArguments[0].Value is IType smType)
                        {
                            var smDef = smType.GetDefinition();
                            if (smDef is not null)
                                typeOwners.TryAdd(smDef, method);
                        }
                    }
                }
            }
        }

        foreach (var caller in allMethods)
        {
            if (caller.MetadataToken is not { IsNil: false } mh || mh.Kind != HandleKind.MethodDefinition)
                continue;

            if (!IlBodyHasher.TryDecodeBody(peFile, (MethodDefinitionHandle)mh, out _, out var instructions, out _))
                continue;

            var genericContext = new GenericContext(caller.DeclaringType?.TypeParameters, caller.TypeParameters);
            foreach (var instr in instructions)
            {
                if (instr.OpCode is not (ILOpCode.Newobj or ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Call or ILOpCode.Callvirt))
                    continue;

                var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                IMethod? target = null;
                try
                {
                    target = mainModule.ResolveEntity(handle, genericContext) as IMethod;
                }
                catch
                {
                    continue;
                }

                if (target?.MemberDefinition is not IMethod targetDef)
                    continue;

                var targetDeclType = targetDef.DeclaringTypeDefinition;
                if (instr.OpCode == ILOpCode.Newobj &&
                    targetDeclType is not null &&
                    IsCompilerGeneratedType(targetDeclType) &&
                    !IsSharedClosureCacheType(targetDeclType))
                {
                    typeOwners.TryAdd(targetDeclType, caller);
                }

                if (IsCompilerGeneratedMethod(targetDef))
                {
                    methodOwners.TryAdd(targetDef, caller);
                }
            }
        }

        var resolved = new List<(IMethod Method, string OwnerMethodId, string ViaLabel)>();
        foreach (var genMethod in compilerGenMethods)
        {
            if (genMethod.MetadataToken is not { IsNil: false } mh || mh.Kind != HandleKind.MethodDefinition)
                continue;

            var owner = ResolveOwnerTransitively(genMethod, typeOwners, methodOwners);
            if (owner is null)
                continue;

            var ownerId = SymbolId.ForEntity(owner.MemberDefinition);
            var viaLabel = genMethod.DeclaringTypeDefinition is not null &&
                           IsCompilerGeneratedType(genMethod.DeclaringTypeDefinition)
                ? $"{genMethod.DeclaringTypeDefinition.Name}.{genMethod.Name}"
                : genMethod.Name;

            resolved.Add((genMethod, ownerId, viaLabel));
        }

        return resolved;
    }

    private static IMethod? ResolveOwnerTransitively(
        IMethod genMethod,
        Dictionary<ITypeDefinition, IMethod> typeOwners,
        Dictionary<IMethod, IMethod> methodOwners)
    {
        var current = genMethod;
        var visited = new HashSet<IMethod> { current };

        for (var hop = 0; hop < 8; hop++)
        {
            IMethod? next = null;
            if (methodOwners.TryGetValue(current, out var directCaller))
            {
                next = directCaller;
            }
            else if (current.DeclaringTypeDefinition is not null &&
                     typeOwners.TryGetValue(current.DeclaringTypeDefinition, out var typeCaller))
            {
                next = typeCaller;
            }
            else
            {
                next = TryResolveByNamePrefix(current);
            }

            if (next is null)
                return null;

            var nextDef = next.MemberDefinition as IMethod ?? next;
            if (!IsCompilerGeneratedMethod(nextDef))
                return nextDef;

            if (!visited.Add(nextDef))
                return null;

            current = nextDef;
        }

        return null;
    }

    private static IMethod? TryResolveByNamePrefix(IMethod genMethod)
    {
        var candidateName = ExtractAngleBracketOwnerName(genMethod.Name)
                            ?? (genMethod.DeclaringTypeDefinition is not null
                                ? ExtractAngleBracketOwnerName(genMethod.DeclaringTypeDefinition.Name)
                                : null);
        if (string.IsNullOrEmpty(candidateName))
            return null;

        var enclosing = genMethod.DeclaringTypeDefinition;
        while (enclosing is not null && IsCompilerGeneratedType(enclosing))
            enclosing = enclosing.DeclaringTypeDefinition;

        if (enclosing is null)
            return null;

        return EnumerateAllMethodsWithAccessors(enclosing).FirstOrDefault(m =>
            !IsCompilerGeneratedMethod(m) &&
            string.Equals(m.Name, candidateName, StringComparison.Ordinal));
    }

    private static IEnumerable<IMember> EnumerateMembersToIndex(ITypeDefinition typeDef)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in typeDef.Members)
        {
            if (member.MetadataToken.IsNil || IsCompilerGeneratedHelperMember(member))
                continue;

            if (seen.Add(SymbolId.ForEntity(member)))
                yield return member;

            if (member is IProperty prop)
            {
                if (prop.CanGet &&
                    prop.Getter is { MetadataToken.IsNil: false } getter &&
                    !IsCompilerGeneratedHelperMember(getter) &&
                    seen.Add(SymbolId.ForEntity(getter)))
                {
                    yield return getter;
                }

                if (prop.CanSet &&
                    prop.Setter is { MetadataToken.IsNil: false } setter &&
                    !IsCompilerGeneratedHelperMember(setter) &&
                    seen.Add(SymbolId.ForEntity(setter)))
                {
                    yield return setter;
                }
            }
            else if (member is IEvent ev)
            {
                if (ev.AddAccessor is { MetadataToken.IsNil: false } addAccessor &&
                    !IsCompilerGeneratedHelperMember(addAccessor) &&
                    seen.Add(SymbolId.ForEntity(addAccessor)))
                {
                    yield return addAccessor;
                }

                if (ev.RemoveAccessor is { MetadataToken.IsNil: false } removeAccessor &&
                    !IsCompilerGeneratedHelperMember(removeAccessor) &&
                    seen.Add(SymbolId.ForEntity(removeAccessor)))
                {
                    yield return removeAccessor;
                }
            }
        }
    }

    private static IEnumerable<IMethod> EnumerateAllMethodsWithAccessors(ITypeDefinition typeDef)
    {
        var seen = new HashSet<IMethod>();
        foreach (var method in typeDef.Methods)
        {
            if (seen.Add(method))
                yield return method;
        }

        foreach (var prop in typeDef.Properties)
        {
            if (prop.CanGet && prop.Getter is { MetadataToken.IsNil: false } getter && seen.Add(getter))
                yield return getter;
            if (prop.CanSet && prop.Setter is { MetadataToken.IsNil: false } setter && seen.Add(setter))
                yield return setter;
        }

        foreach (var ev in typeDef.Events)
        {
            if (ev.AddAccessor is { MetadataToken.IsNil: false } addAccessor && seen.Add(addAccessor))
                yield return addAccessor;
            if (ev.RemoveAccessor is { MetadataToken.IsNil: false } removeAccessor && seen.Add(removeAccessor))
                yield return removeAccessor;
        }
    }

    private static string? ExtractAngleBracketOwnerName(string name)
    {
        var open = name.IndexOf('<');
        var close = open >= 0 ? name.IndexOf('>', open + 1) : -1;
        if (open >= 0 && close > open + 1)
            return name[(open + 1)..close];
        return null;
    }

    private static void ExtractMethodBodyEdges(
        PEFile peFile,
        MetadataModule mainModule,
        IMethod method,
        string sourceId,
        string? via,
        Dictionary<(string SourceId, string TargetId, string Kind), string?> edgeMap)
    {
        if (method.MetadataToken is not { IsNil: false } mh || mh.Kind != HandleKind.MethodDefinition)
            return;

        if (!IlBodyHasher.TryDecodeBody(peFile, (MethodDefinitionHandle)mh, out var body, out var instructions, out _) || body is null)
            return;

        var genericContext = new GenericContext(method.DeclaringType?.TypeParameters, method.TypeParameters);

        if (!body.LocalSignature.IsNil)
        {
            try
            {
                var locals = mainModule.DecodeLocalSignature(body.LocalSignature, genericContext);
                foreach (var localType in locals)
                    EmitTypeRefs(edgeMap, sourceId, localType, via);
            }
            catch
            {
            }
        }

        foreach (var region in body.ExceptionRegions)
        {
            if (region.Kind == ExceptionRegionKind.Catch && !region.CatchType.IsNil)
            {
                try
                {
                    var catchType = mainModule.ResolveType(region.CatchType, genericContext);
                    EmitTypeRefs(edgeMap, sourceId, catchType, via);
                }
                catch
                {
                }
            }
        }

        foreach (var instr in instructions)
        {
            switch (instr.OpCode)
            {
                case ILOpCode.Call:
                case ILOpCode.Newobj:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveEntity(mainModule, handle, genericContext) is IMethod target &&
                            target.MemberDefinition is IMethod targetDef)
                        {
                            if (!IsCompilerGeneratedMethod(targetDef))
                                AddEdge(edgeMap, sourceId, SymbolId.ForEntity(targetDef), EdgeKinds.Call, via);

                            if (instr.OpCode == ILOpCode.Newobj)
                            {
                                EmitTypeRefs(edgeMap, sourceId, target.DeclaringType, via);
                                foreach (var typeArg in target.TypeArguments)
                                    EmitTypeRefs(edgeMap, sourceId, typeArg, via);
                            }
                        }
                        break;
                    }

                case ILOpCode.Callvirt:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveEntity(mainModule, handle, genericContext) is IMethod target &&
                            target.MemberDefinition is IMethod targetDef &&
                            !IsCompilerGeneratedMethod(targetDef))
                        {
                            AddEdge(edgeMap, sourceId, SymbolId.ForEntity(targetDef), EdgeKinds.CallVirt, via);
                        }
                        break;
                    }

                case ILOpCode.Ldftn:
                case ILOpCode.Ldvirtftn:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveEntity(mainModule, handle, genericContext) is IMethod target &&
                            target.MemberDefinition is IMethod targetDef &&
                            !IsCompilerGeneratedMethod(targetDef))
                        {
                            AddEdge(edgeMap, sourceId, SymbolId.ForEntity(targetDef), EdgeKinds.Delegate, via);
                        }
                        break;
                    }

                case ILOpCode.Ldfld:
                case ILOpCode.Ldflda:
                case ILOpCode.Ldsfld:
                case ILOpCode.Ldsflda:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveEntity(mainModule, handle, genericContext) is IField target &&
                            target.MemberDefinition is IField targetDef &&
                            !IsCompilerGeneratedHelperMember(targetDef))
                        {
                            AddEdge(edgeMap, sourceId, SymbolId.ForEntity(targetDef), EdgeKinds.FieldRead, via);
                        }
                        break;
                    }

                case ILOpCode.Stfld:
                case ILOpCode.Stsfld:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveEntity(mainModule, handle, genericContext) is IField target &&
                            target.MemberDefinition is IField targetDef &&
                            !IsCompilerGeneratedHelperMember(targetDef))
                        {
                            AddEdge(edgeMap, sourceId, SymbolId.ForEntity(targetDef), EdgeKinds.FieldWrite, via);
                        }
                        break;
                    }

                case ILOpCode.Castclass:
                case ILOpCode.Isinst:
                case ILOpCode.Newarr:
                case ILOpCode.Box:
                case ILOpCode.Unbox:
                case ILOpCode.Unbox_any:
                case ILOpCode.Initobj:
                case ILOpCode.Constrained:
                case ILOpCode.Sizeof:
                case ILOpCode.Ldobj:
                case ILOpCode.Stobj:
                case ILOpCode.Ldelema:
                case ILOpCode.Ldelem:
                case ILOpCode.Stelem:
                case ILOpCode.Cpobj:
                case ILOpCode.Mkrefany:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (TryResolveType(mainModule, handle, genericContext) is { } targetType)
                            EmitTypeRefs(edgeMap, sourceId, targetType, via);
                        break;
                    }

                case ILOpCode.Ldtoken:
                    {
                        var handle = MetadataTokens.EntityHandle(instr.TokenOperand);
                        if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                        {
                            if (TryResolveType(mainModule, handle, genericContext) is { } targetType)
                                EmitTypeRefs(edgeMap, sourceId, targetType, via);
                        }
                        break;
                    }
            }
        }
    }

    private static void EmitSignatureTypeRefs(
        Dictionary<(string SourceId, string TargetId, string Kind), string?> edgeMap,
        IMember member,
        string memberId,
        bool isCtor)
    {
        if (!isCtor)
            EmitTypeRefs(edgeMap, memberId, member.ReturnType, null);

        if (member is IParameterizedMember parameterized)
        {
            foreach (var param in parameterized.Parameters)
                EmitTypeRefs(edgeMap, memberId, param.Type, null);
        }

        if (member is IMethod method)
        {
            foreach (var tp in method.TypeParameters)
            {
                foreach (var constraint in tp.DirectBaseTypes)
                    EmitTypeRefs(edgeMap, memberId, constraint, null);
            }
        }
    }

    private static void EmitTypeRefs(
        Dictionary<(string SourceId, string TargetId, string Kind), string?> edgeMap,
        string sourceId,
        IType? type,
        string? via)
    {
        if (type is null)
            return;

        switch (type)
        {
            case ArrayType at:
                EmitTypeRefs(edgeMap, sourceId, at.ElementType, via);
                return;

            case PointerType ptr:
                EmitTypeRefs(edgeMap, sourceId, ptr.ElementType, via);
                return;

            case ByReferenceType byRef:
                EmitTypeRefs(edgeMap, sourceId, byRef.ElementType, via);
                return;

            case ParameterizedType pt:
                EmitTypeRefs(edgeMap, sourceId, pt.GenericType, via);
                foreach (var arg in pt.TypeArguments)
                    EmitTypeRefs(edgeMap, sourceId, arg, via);
                return;

            case FunctionPointerType fp:
                EmitTypeRefs(edgeMap, sourceId, fp.ReturnType, via);
                foreach (var paramType in fp.ParameterTypes)
                    EmitTypeRefs(edgeMap, sourceId, paramType, via);
                return;

            default:
                {
                    var def = type.GetDefinition();
                    if (def is not null &&
                        !IsSkippedPrimitiveTypeRef(def) &&
                        !IsCompilerGeneratedType(def))
                    {
                        AddEdge(edgeMap, sourceId, SymbolId.ForEntity(def), EdgeKinds.TypeRef, via);
                    }
                    break;
                }
        }
    }

    private static bool IsSkippedPrimitiveTypeRef(ITypeDefinition def) =>
        def.KnownTypeCode is
            KnownTypeCode.Void or
            KnownTypeCode.Object or
            KnownTypeCode.Boolean or
            KnownTypeCode.Byte or
            KnownTypeCode.SByte or
            KnownTypeCode.Int16 or
            KnownTypeCode.UInt16 or
            KnownTypeCode.Int32 or
            KnownTypeCode.UInt32 or
            KnownTypeCode.Int64 or
            KnownTypeCode.UInt64 or
            KnownTypeCode.IntPtr or
            KnownTypeCode.UIntPtr or
            KnownTypeCode.Single or
            KnownTypeCode.Double or
            KnownTypeCode.Decimal or
            KnownTypeCode.Char or
            KnownTypeCode.String or
            KnownTypeCode.ValueType or
            KnownTypeCode.Enum;

    private static void AddEdge(
        Dictionary<(string SourceId, string TargetId, string Kind), string?> edgeMap,
        string sourceId,
        string targetId,
        string kind,
        string? via)
    {
        var key = (sourceId, targetId, kind);
        if (!edgeMap.TryGetValue(key, out var existingVia))
        {
            edgeMap[key] = via;
        }
        else if (via is null && existingVia is not null)
        {
            // Direct edge takes precedence over compiler-generated attribution.
            edgeMap[key] = null;
        }
    }

    private static IEntity? TryResolveEntity(MetadataModule module, EntityHandle handle, GenericContext context)
    {
        try
        {
            return module.ResolveEntity(handle, context);
        }
        catch
        {
            return null;
        }
    }

    private static IType? TryResolveType(MetadataModule module, EntityHandle handle, GenericContext context)
    {
        try
        {
            return module.ResolveType(handle, context);
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsCompilerGeneratedType(ITypeDefinition type)
    {
        if (type.Name == "<Module>" ||
            type.Name.StartsWith('<') ||
            type.Name.Contains("<>", StringComparison.Ordinal))
        {
            return true;
        }

        if ((type.Name.Contains('<') || type.Name.Contains('>')) && HasCompilerGeneratedAttribute(type))
            return true;

        return type.DeclaringTypeDefinition is not null && IsCompilerGeneratedType(type.DeclaringTypeDefinition);
    }

    internal static bool IsCompilerGeneratedHelperMember(IMember member)
    {
        if (member.DeclaringTypeDefinition is not null && IsCompilerGeneratedType(member.DeclaringTypeDefinition))
            return true;

        return member.Name.Contains('<') || member.Name.Contains('>');
    }

    private static bool IsCompilerGeneratedMethod(IMethod method) =>
        IsCompilerGeneratedHelperMember(method);

    private static bool IsSharedClosureCacheType(ITypeDefinition type) =>
        type.Name.Equals("<>c", StringComparison.Ordinal) ||
        type.Name.StartsWith("<>c__", StringComparison.Ordinal) &&
        !type.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal);

    private static bool HasCompilerGeneratedAttribute(IEntity entity) =>
        entity.GetAttributes().Any(a =>
            a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    private static string? ResolveDirectBaseTypeId(ITypeDefinition typeDef)
    {
        foreach (var baseType in typeDef.DirectBaseTypes)
        {
            if (baseType.Kind != TypeKind.Interface)
            {
                var def = baseType.GetDefinition();
                if (def != typeDef)
                    return SymbolId.ForType(def ?? baseType);
            }
        }
        return null;
    }

    private static string MapTypeKind(TypeKind kind) =>
        kind switch
        {
            TypeKind.Struct => TypeKinds.Struct,
            TypeKind.Interface => TypeKinds.Interface,
            TypeKind.Enum => TypeKinds.Enum,
            TypeKind.Delegate => TypeKinds.Delegate,
            _ => TypeKinds.Class
        };

    private static string MapMemberKind(IMember member) =>
        member switch
        {
            IMethod { IsConstructor: true } => MemberKinds.Constructor,
            IMethod => MemberKinds.Method,
            IField => MemberKinds.Field,
            IProperty => MemberKinds.Property,
            IEvent => MemberKinds.Event,
            _ => MemberKinds.Method
        };

    private static string MapAccessibility(Accessibility accessibility) =>
        accessibility switch
        {
            Accessibility.Public => "public",
            Accessibility.Internal => "internal",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.ProtectedAndInternal => "private protected",
            _ => "private"
        };

    private static string FormatMemberSignature(IMember member)
    {
        switch (member)
        {
            case IMethod method:
                {
                    var name = method.IsConstructor
                        ? (method.IsStatic ? ".cctor" : ".ctor")
                        : method.Name;
                    var typeParams = method.TypeParameters.Count > 0
                        ? $"<{string.Join(", ", method.TypeParameters.Select(tp => tp.Name))}>"
                        : string.Empty;
                    var parameters = string.Join(", ", method.Parameters.Select(p =>
                        SymbolId.ShortTypeName(SymbolId.ForType(p.Type))));
                    return $"{name}{typeParams}({parameters})";
                }

            case IProperty prop:
                {
                    var propType = SymbolId.ShortTypeName(SymbolId.ForType(prop.ReturnType));
                    if (prop.IsIndexer)
                    {
                        var indices = string.Join(", ", prop.Parameters.Select(p =>
                            SymbolId.ShortTypeName(SymbolId.ForType(p.Type))));
                        return $"this[{indices}] : {propType}";
                    }
                    return $"{prop.Name} : {propType}";
                }

            case IField field:
                return $"{field.Name} : {SymbolId.ShortTypeName(SymbolId.ForType(field.ReturnType))}";

            case IEvent ev:
                return $"{ev.Name} : {SymbolId.ShortTypeName(SymbolId.ForType(ev.ReturnType))}";

            default:
                return member.Name;
        }
    }

    private static string FormatAttributeArgumentsJson(IAttribute attr)
    {
        try
        {
            if (attr.FixedArguments.Length == 0 && attr.NamedArguments.Length == 0)
                return "{}";

            var fixedList = attr.FixedArguments.Select(a => ConvertAttributeValue(a.Value)).ToList();
            var namedDict = new Dictionary<string, object?>();
            foreach (var named in attr.NamedArguments)
            {
                if (named.Name is not null)
                    namedDict[named.Name] = ConvertAttributeValue(named.Value);
            }

            return JsonSerializer.Serialize(new { @fixed = fixedList, named = namedDict });
        }
        catch
        {
            return "{}";
        }
    }

    private static object? ConvertAttributeValue(object? value) =>
        value switch
        {
            null => null,
            IType type => SymbolId.ForType(type),
            IReadOnlyList<System.Reflection.Metadata.CustomAttributeTypedArgument<IType>> arr =>
                arr.Select(item => ConvertAttributeValue(item.Value)).ToList(),
            _ when value.GetType().IsEnum => value.ToString(),
            _ => value
        };
}
