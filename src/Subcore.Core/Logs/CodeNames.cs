using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Subcore.Core.Logs;

/// <summary>The assemblies, types and namespaces of mods, read from their DLLs without loading them.</summary>
internal sealed class CodeNames
{
    public const string GameAssembly = "Assembly-CSharp";

    private static readonly Dictionary<string, LogFrameKind> Roots = new[]
    {
        (LogFrameKind.Game, "Verse RimWorld LudeonTK KTrie DelaunatorSharp Gilzoide Ionic"),
        (LogFrameKind.Harmony, "HarmonyLib HarmonyMod 0Harmony MonoMod"),
        (LogFrameKind.Engine, "Waylith RimWorldWaylith Brutal Unity UnityEngine UnityStubs UnityStandardAssets TMPro "
            + "Steamworks System Microsoft Mono Internal Interop ILStubClass DynamicClass netstandard mscorlib"),
    }.SelectMany(group => group.Item2.Split(' ').Select(root => (root, group.Item1))).ToDictionary(StringComparer.Ordinal);

    public NameMap Assemblies { get; } = new(StringComparer.OrdinalIgnoreCase);

    public NameMap Types { get; } = new(StringComparer.Ordinal);

    public NameMap Namespaces { get; } = new(StringComparer.Ordinal);

    /// <summary>Assemblies that mods need, to find who asked for a missing one.</summary>
    public NameMap References { get; } = new(StringComparer.OrdinalIgnoreCase);

    public CodeNames(IEnumerable<LogMod> mods)
    {
        foreach (var mod in mods)
        {
            foreach (var file in ModContent.Files(mod.Root, "*.dll", "Assemblies"))
                Read(file, mod.PackageId);
        }
    }

    /// <summary>What a full type name or an assembly name belongs to, going by its first part.</summary>
    public static LogFrameKind KindOf(string name)
    {
        var dot = name.IndexOf('.');
        if (Roots.TryGetValue(dot < 0 ? name : name[..dot], out var kind))
            return kind;
        // Only the game has many types without a namespace.
        return dot < 0 ? LogFrameKind.Game : LogFrameKind.Mod;
    }

    /// <summary>Whether a name belongs to Harmony, the engine or .NET, whoever ships it.</summary>
    public static bool IsShared(string name) => KindOf(name) is LogFrameKind.Harmony or LogFrameKind.Engine;

    private void Read(string file, string mod)
    {
        // Mods also ship copies of Harmony and of .NET libraries.
        var name = Path.GetFileNameWithoutExtension(file);
        if (name == GameAssembly || IsShared(name))
            return;
        try
        {
            using var pe = new PEReader(File.OpenRead(file));
            if (!pe.HasMetadata)
                return;
            var metadata = pe.GetMetadataReader();
            Assemblies.Add(name, mod);
            if (metadata.IsAssembly)
                Assemblies.Add(metadata.GetString(metadata.GetAssemblyDefinition().Name), mod);
            foreach (var handle in metadata.AssemblyReferences)
                References.Add(metadata.GetString(metadata.GetAssemblyReference(handle).Name), mod);
            foreach (var handle in metadata.TypeDefinitions)
            {
                var type = metadata.GetTypeDefinition(handle);
                var typeName = metadata.GetString(type.Name);
                if (!type.GetDeclaringType().IsNil || typeName.StartsWith('<'))
                    continue;
                var space = metadata.GetString(type.Namespace);
                if (IsShared(space))
                    continue;
                Types.Add(space == "" ? typeName : $"{space}.{typeName}", mod);
                if (space != "" && KindOf(space + ".") == LogFrameKind.Mod)
                    Namespaces.Add(space, mod);
            }
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // The game could not load it either, so nothing in the log comes from it.
        }
    }
}
