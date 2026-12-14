using UnityEngine;
using Verse;

namespace Subcore.Link;

// The game runs this on the main thread near the end of startup, once all defs are loaded.
[StaticConstructorOnStartup]
internal static class Startup
{
    static Startup()
    {
        if (Environment.GetEnvironmentVariable(LinkMarkers.EnvironmentVariable) != LinkMarkers.Enabled)
            return;

        Log.Message(LinkMarkers.DefsLoaded);
        Log.Message(LinkMarkers.ActiveMods + string.Join(",", ModsConfig.ActiveModsInLoadOrder.Select(mod => mod.PackageId.ToLowerInvariant())));

        // Startup still has work queued at this point. This runs after it.
        LongEventHandler.ExecuteWhenFinished(() => Log.Message(LinkMarkers.MenuReady));

        var watcher = new GameObject("Subcore Link");
        UnityEngine.Object.DontDestroyOnLoad(watcher);
        watcher.AddComponent<MapWatcher>();
    }
}
