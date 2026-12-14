using UnityEngine;
using Verse;

namespace Subcore.Link;

/// <summary>Reports the first map that is being played, and then removes itself.</summary>
/// <remarks>
/// Not a MapComponent: the game adds those to every map and writes them to save files, also when
/// Link is not enabled.
/// </remarks>
internal sealed class MapWatcher : MonoBehaviour
{
    private void Update()
    {
        // The state can already be Playing while the last loading work runs.
        if (Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting || Find.CurrentMap is not { } map)
            return;

        var ticks = Find.TickManager.TicksGame;
        Log.Message($"{LinkMarkers.MapReady} size={map.Size.x}x{map.Size.z} ticks={ticks}");
        LinkSocketServer.TryBroadcastEvent(LinkEvents.MapReady, new
        {
            size = $"{map.Size.x}x{map.Size.z}",
            ticks,
        });
        Destroy(gameObject);
    }
}
