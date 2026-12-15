using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core.Mods;

/// <summary>
/// Puts a mod's files in the game's mods folder as one complete copy. The old copy is swapped
/// out, never written to, because a running game may have its DLLs loaded.
/// </summary>
public static class ModInstaller
{
    /// <summary>Marks the folders Subcore made, which it may replace without asking.</summary>
    private const string MarkerName = ".subcore-deploy.json";

    // Holds the copies that are on their way in or out, one level further down than the game
    // looks for mods. So the game never sees a half-copied mod, or the same mod twice. If it
    // starts during a deploy, it only logs two warnings about this folder.
    private const string WorkName = ".subcore-deploy";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private sealed record Marker(string? PackageId, string Source, DateTimeOffset Time);

    /// <summary>Returns the installed folder.</summary>
    /// <param name="takeover">Whether to replace copies of the mod that Subcore did not make.</param>
    public static string Install(ModRepo mod, IEnumerable<PlayerFile> files, string modsDir, bool takeover)
    {
        using var handle = Open(modsDir);
        return Replace(mod, files, modsDir, takeover, "Pass --takeover to delete it and deploy.");
    }

    /// <summary>
    /// Installs the mod unless the installed copy already has the same files. Never replaces a copy
    /// that Subcore did not make. Returns whether it installed anything.
    /// </summary>
    public static bool Update(ModRepo mod, IReadOnlyList<PlayerFile> files, string modsDir)
    {
        // Compared under the lock, so a game that another run starts right after its own update
        // does not have the folder swapped out from under it.
        using var handle = Open(modsDir);
        if (IsCurrent(mod, files, modsDir))
            return false;

        Replace(mod, files, modsDir, takeover: false, "Delete it or move it out of the mods folder, then try again.");
        return true;
    }

    /// <summary>Locks the mods folder and repairs what a run that died left there.</summary>
    private static SafeFileHandle Open(string modsDir)
    {
        // The game only creates its Mods folder when it needs it.
        Directory.CreateDirectory(modsDir);

        // One deploy at a time per mods folder. Whoever has the lock knows that a work folder
        // was left by a run that died, because a run that is alive would still have the lock.
        // A lock on the folder itself leaves no lock file behind.
        var handle = FileLock.WaitForFolder(modsDir);
        try
        {
            CleanUp(modsDir);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static bool IsCurrent(ModRepo mod, IReadOnlyList<PlayerFile> files, string modsDir)
    {
        var target = Path.Combine(modsDir, mod.FolderName);
        if (ReadMarker(target) is not { } marker || !IsMod(marker.PackageId, mod) || Duplicates(mod, modsDir).Count > 0)
            return false;

        var installed = Directory.GetFiles(target, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(target, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => path != MarkerName);
        return installed.ToHashSet().SetEquals(files.Select(file => file.Path))
            && files.All(file => File.ReadAllBytes(file.FullPath).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(target, file.Path))));
    }

    /// <param name="advice">What to do about a folder that is in the way.</param>
    private static string Replace(ModRepo mod, IEnumerable<PlayerFile> files, string modsDir, bool takeover, string advice)
    {
        var target = Path.Combine(modsDir, mod.FolderName);
        var duplicates = Duplicates(mod, modsDir);
        if (Exists(target))
            RequireReplaceable(target, mod, takeover, advice);
        foreach (var duplicate in duplicates)
            RequireReplaceable(duplicate, mod, takeover, advice);

        var work = Path.Combine(modsDir, WorkName);
        try
        {
            var copy = Path.Combine(work, "new");
            Copy(mod, files, copy);

            if (Exists(target))
                Directory.Move(target, Path.Combine(OldFolder(modsDir), mod.FolderName));
            Directory.Move(copy, target);

            // Not into the old folder: these must not come back if the run dies here.
            var removed = Directory.CreateDirectory(Path.Combine(work, "removed")).FullName;
            foreach (var duplicate in duplicates)
                Directory.Move(duplicate, Path.Combine(removed, Path.GetFileName(duplicate)));
            return target;
        }
        finally
        {
            CleanUp(modsDir);
        }
    }

    /// <summary>Copies of the mod under other folder names. The game would see the mod twice.</summary>
    private static List<string> Duplicates(ModRepo mod, string modsDir)
    {
        var target = Path.Combine(modsDir, mod.FolderName);
        return Directory.GetDirectories(modsDir)
            .Where(folder => folder != target && PackageId(folder) is { } id && IsMod(id, mod))
            .ToList();
    }

    private static void Copy(ModRepo mod, IEnumerable<PlayerFile> files, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in files)
        {
            var to = Path.Combine(folder, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file.FullPath, to);
        }

        var marker = new Marker(mod.PackageId, mod.Root, DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(folder, MarkerName), JsonSerializer.Serialize(marker, Json));
    }

    /// <summary>
    /// Removes the work folder, after this run or after one that died. An old copy that nothing
    /// replaced goes back first: that run stopped between moving it out and moving the new one in.
    /// </summary>
    private static void CleanUp(string modsDir)
    {
        var work = Path.Combine(modsDir, WorkName);
        if (!Directory.Exists(work))
            return;

        foreach (var old in Directory.GetFileSystemEntries(OldFolder(modsDir)))
        {
            var target = Path.Combine(modsDir, Path.GetFileName(old));
            if (!Exists(target))
                Directory.Move(old, target);
        }

        Directory.Delete(work, recursive: true);
    }

    private static string OldFolder(string modsDir) =>
        Directory.CreateDirectory(Path.Combine(modsDir, WorkName, "old")).FullName;

    private static void RequireReplaceable(string folder, ModRepo mod, bool takeover, string advice)
    {
        // Not even with takeover: this would delete source code. A link to a repo is fine,
        // because only the link goes.
        if (!IsLink(folder) && (Contains(folder, mod.Root) || Path.Exists(Path.Combine(folder, ".git"))))
            throw new SubcoreException(
                $"{folder} is a source repo, and deploying {mod.PackageId} would delete it. Move the repo out of the mods folder.");

        if (takeover)
            return;

        var marker = ReadMarker(folder);
        if (marker is null)
            throw new SubcoreException(
                $"{folder} is in the way of {mod.PackageId}, and Subcore did not make it. {advice}");
        if (!IsMod(marker.PackageId, mod))
        {
            var sourceDetail = string.IsNullOrWhiteSpace(marker.Source) ? "" : $" (from {marker.Source})";
            throw new SubcoreException(
                $"{folder} is a deploy of another mod, {marker.PackageId}{sourceDetail}, and in the way of {mod.PackageId} (from {mod.Root}). {advice}");
        }
    }

    /// <summary>Null when Subcore did not make the folder. A link never counts, whatever it points to.</summary>
    private static Marker? ReadMarker(string folder)
    {
        var file = Path.Combine(folder, MarkerName);
        if (IsLink(folder) || !File.Exists(file))
            return null;

        try
        {
            return JsonSerializer.Deserialize<Marker>(File.ReadAllText(file), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Null when the folder is not a mod, or is one whose About.xml cannot be read.</summary>
    private static string? PackageId(string folder)
    {
        try
        {
            return ModRepo.IsRepo(folder)
                ? ModRepo.ReadXml(Path.Combine(folder, "About", "About.xml")).Element("packageId")?.Value.Trim()
                : null;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static bool IsMod(string? packageId, ModRepo mod) =>
        mod.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase);

    // A link whose target is gone does not exist according to .NET, but it still takes the name.
    private static bool Exists(string path) => Path.Exists(path) || IsLink(path);

    private static bool IsLink(string path) => new DirectoryInfo(path).LinkTarget is not null;

    private static bool Contains(string folder, string path) =>
        (RealPath(path) + Path.DirectorySeparatorChar).StartsWith(
            RealPath(folder) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The path with every link in it resolved. .NET only resolves the last part.</summary>
    internal static string RealPath(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent)
            return path;
        var full = Path.Combine(RealPath(parent), Path.GetFileName(path));
        return new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true) is { } target ? RealPath(target.FullName) : full;
    }
}
