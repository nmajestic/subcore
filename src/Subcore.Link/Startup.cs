using UnityEngine;
using Verse;

namespace Subcore.Link;

[StaticConstructorOnStartup]
internal static class Startup
{
    static Startup()
    {
        var logMarkersEnabled = Environment.GetEnvironmentVariable(LinkMarkers.EnvironmentVariable) == LinkMarkers.Enabled;
        var socketEnabled = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LinkMarkers.SocketEnvironmentVariable));
        if (!logMarkersEnabled && !socketEnabled)
            return;

        var activeMods = ModsConfig.ActiveModsInLoadOrder.Select(mod => mod.PackageId.ToLowerInvariant()).ToArray();

        Log.Message(LinkMarkers.DefsLoaded);
        Log.Message(LinkMarkers.ActiveMods + string.Join(",", activeMods));
        LinkSocketServer.TryBroadcastEvent(LinkEvents.DefsLoaded, new { activeMods });

        // Startup still has work queued at this point. This runs after it.
        LongEventHandler.ExecuteWhenFinished(() =>
        {
            Log.Message(LinkMarkers.MenuReady);
            LinkSocketServer.MarkStartupComplete();
            LinkSocketServer.TryBroadcastEvent(LinkEvents.MenuReady, new { programState = Current.ProgramState.ToString() });
        });

        var watcher = new GameObject("Subcore Link");
        UnityEngine.Object.DontDestroyOnLoad(watcher);
        watcher.AddComponent<MapWatcher>();
    }
}
