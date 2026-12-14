using System.Diagnostics;

namespace Subcore.Core.Mods;

/// <param name="Rebuild">Whether the mod has to be built first.</param>
/// <param name="Changes">The changed files, relative to the mod root. Empty for the first run.</param>
public sealed record WatchBatch(bool Rebuild, IReadOnlyList<string> Changes);

/// <summary>Deploys a mod again whenever its files change.</summary>
/// <remarks>
/// File events only say that something happened. What changed comes from comparing snapshots of the
/// repo, so events that are missed, merged or out of order do no harm.
/// </remarks>
/// <param name="root">The folder that holds <c>About/About.xml</c>.</param>
/// <param name="redeploy">
/// Builds if asked to and deploys. Returns whether everything worked. It should open the mod again
/// each time, because <c>LoadFolders.xml</c> and <c>subcore.json</c> can change too.
/// </param>
/// <param name="quiet">How long the repo must be quiet before a deploy starts. The default is 300 ms.</param>
/// <param name="builds">False when <paramref name="redeploy"/> never builds, so every changed DLL is someone else's and counts.</param>
public sealed class ModWatcher(string root, Func<WatchBatch, bool> redeploy, TimeSpan? quiet = null, bool builds = true)
{
    // Linux error codes, which .NET passes on as the HResult.
    private const int TooManyInstances = 24, TooManyWatches = 28;

    private readonly string _root = Path.GetFullPath(root);
    private readonly TimeSpan _quiet = quiet ?? TimeSpan.FromMilliseconds(300);
    private readonly AutoResetEvent _changed = new(false);
    private readonly List<FileSystemWatcher> _watchers = [];
    private volatile bool _restart;
    private volatile Exception? _error;

    /// <summary>
    /// Builds and deploys once, then again after every change, until <paramref name="cancel"/> fires.
    /// Never runs two deploys at once. An exception from the deploy ends the watch.
    /// </summary>
    public void Run(CancellationToken cancel)
    {
        try
        {
            // Watching starts before the first deploy, so no change can fall in between.
            StartWatching();
            var current = RepoSnapshot.Take(_root);
            var batch = new WatchBatch(Rebuild: true, []);
            while (!cancel.IsCancellationRequested)
            {
                var ok = redeploy(batch);

                // Comparing with the state from before the deploy finds changes made during it. The
                // DLLs are the exception: the build wrote them. If someone else did at the same time,
                // they came from the same sources, or the sources changed and start a build anyway.
                var deployed = batch.Rebuild && builds ? current.WithAssembliesOf(RepoSnapshot.Take(_root)) : current;
                (ChangeKind Kind, IReadOnlyList<string> Paths) changes;
                do
                {
                    if (!WaitForChanges(cancel))
                        return;
                    current = RepoSnapshot.Take(_root);
                    changes = deployed.ChangesTo(current);
                }
                while (changes.Kind == ChangeKind.None);

                // After a failed build the DLLs are stale, so any change has to build again.
                batch = new WatchBatch(changes.Kind == ChangeKind.Rebuild || (batch.Rebuild && !ok), changes.Paths);
            }
        }
        finally
        {
            StopWatching();
        }
    }

    /// <summary>Waits until something changed and the repo is quiet again. Returns false when cancelled.</summary>
    private bool WaitForChanges(CancellationToken cancel)
    {
        WaitHandle[] handles = [cancel.WaitHandle, _changed];
        WaitHandle.WaitAny(handles);

        // Something that never stops writing must not hold up deploys forever.
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < 10 * _quiet && WaitHandle.WaitAny(handles, _quiet) == 1)
        {
        }

        if (cancel.IsCancellationRequested)
            return false;
        if (_error is { } error)
            throw WatchFailed(error);
        if (_restart)
        {
            _restart = false;
            StartWatching();
        }

        return true;
    }

    /// <summary>
    /// Watches the root, and each folder in it separately. Linux needs one watch per folder, and this
    /// keeps <c>.git</c> and other big folders out.
    /// </summary>
    private void StartWatching()
    {
        StopWatching();
        if (!Directory.Exists(_root))
            throw new SubcoreException($"{_root} does not exist.");

        Watch(_root, recursive: false);
        foreach (var folder in Directory.GetDirectories(_root).Where(dir => !RepoSnapshot.IsSkipped(Path.GetFileName(dir))))
        {
            try
            {
                Watch(folder, recursive: true);
            }
            catch (Exception e) when (e is ArgumentException or FileNotFoundException or DirectoryNotFoundException)
            {
                // Deleted in the meantime. The root's watcher noticed and starts over.
            }
        }

        if (_error is { } error)
            throw WatchFailed(error);
    }

    private void Watch(string folder, bool recursive)
    {
        var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = recursive };
        _watchers.Add(watcher);
        watcher.Changed += (_, _) => _changed.Set();
        watcher.Created += OnMoved;
        watcher.Deleted += OnMoved;
        watcher.Renamed += OnMoved;
        watcher.Error += (_, e) =>
        {
            // Too many events at once. Folders created meanwhile may not be watched, so start over.
            if (e.GetException() is InternalBufferOverflowException)
                _restart = true;
            else
                _error = e.GetException();
            _changed.Set();
        };

        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch (IOException e) when (e.HResult == TooManyInstances)
        {
            throw WatchFailed(e);
        }

        void OnMoved(object sender, FileSystemEventArgs e)
        {
            // It may be one of the folders that have their own watcher.
            if (!recursive)
                _restart = true;
            _changed.Set();
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
    }

    private SubcoreException WatchFailed(Exception error)
    {
        var setting = error.HResult switch
        {
            TooManyWatches => "fs.inotify.max_user_watches",
            TooManyInstances => "fs.inotify.max_user_instances",
            _ => null,
        };
        return new SubcoreException(setting is null
            ? $"Cannot watch {_root}: {error.Message}"
            : $"Cannot watch {_root}: a system limit on watching files is reached. Raise {setting} with sysctl.");
    }
}
