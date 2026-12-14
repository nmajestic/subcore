using System;
using Verse;

namespace SubcoreLaunchProbe
{
    // Log lines the launcher waits for. Keep these strings stable: the
    // launcher matches them literally.
    internal static class Markers
    {
        public const string DefsLoaded = "[SubcoreLaunchProbe] defs-loaded";
        public const string MapReady = "[SubcoreLaunchProbe] map-ready";
        public const string Quitting = "[SubcoreLaunchProbe] quitting";

        // Set by the launcher. When "1", the probe quits the game as soon as
        // the first map is live, through the game's own shutdown path.
        public const string QuitEnv = "SUBCORE_LAUNCHPROBE_QUIT";
    }

    // Runs once after all defs are loaded and the main menu is about to show.
    [StaticConstructorOnStartup]
    internal static class DefsLoaded
    {
        static DefsLoaded()
        {
            Log.Message(Markers.DefsLoaded);
        }
    }

    // The game creates one instance per map. MapComponentUpdate runs every
    // frame while the map is shown, paused or not, so the first call means the
    // map has finished generating and is on screen.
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
