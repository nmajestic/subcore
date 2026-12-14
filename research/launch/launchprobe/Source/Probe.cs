using System;
using System.Linq;
using Verse;

namespace SubcoreLaunchProbe
{
    // Log lines the launcher waits for. Keep these strings stable: the
    // launcher (research/launch/rwlaunch.py) matches them literally.
    internal static class Markers
    {
        public const string DefsLoaded = "[SubcoreLaunchProbe] defs-loaded";
        // Followed by the active mods' package IDs, lowercased, in load
        // order, comma-separated. The launcher checks its mod list loaded.
        public const string ActiveMods = "[SubcoreLaunchProbe] active-mods=";
        public const string MenuReady = "[SubcoreLaunchProbe] menu-ready";
        public const string MapReady = "[SubcoreLaunchProbe] map-ready";
        public const string Quitting = "[SubcoreLaunchProbe] quitting";

        // Set by the launcher. When "1", the probe quits the game as soon as
        // the first map is live, through the game's own shutdown path.
        public const string QuitEnv = "SUBCORE_LAUNCHPROBE_QUIT";
    }

    // Static constructors marked like this run near the end of startup
    // loading, after all defs are loaded. The startup load still has work
    // queued at that point, so "menu-ready" is logged from a callback that
    // runs once that queued work has finished.
    [StaticConstructorOnStartup]
    internal static class Startup
    {
        static Startup()
        {
            Log.Message(Markers.DefsLoaded);
            Log.Message(Markers.ActiveMods + string.Join(",",
                ModsConfig.ActiveModsInLoadOrder.Select(m => m.PackageId.ToLowerInvariant())));
            LongEventHandler.ExecuteWhenFinished(() => Log.Message(Markers.MenuReady));
        }
    }

    // The game creates one instance per map and calls MapComponentUpdate every
    // frame while the game is running, paused or not. The first call means the
    // map has finished generating and the game is updating it. It does not
    // prove anything was drawn: -Headless reaches it with no graphics device.
    public sealed class ProbeMapComponent : MapComponent
    {
        private bool reported;

        public ProbeMapComponent(Map map) : base(map)
        {
        }

        public override void MapComponentUpdate()
        {
            if (reported)
            {
                return;
            }

            reported = true;
            Log.Message($"{Markers.MapReady} size={map.Size.x}x{map.Size.z} ticks={Find.TickManager.TicksGame}");

            if (Environment.GetEnvironmentVariable(Markers.QuitEnv) == "1")
            {
                Log.Message(Markers.Quitting);
                Root.Shutdown();
            }
        }
    }
}
