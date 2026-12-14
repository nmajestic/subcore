using System.Collections.Generic;
using System.Linq;
using Verse;

namespace PerfAntipattern;

public sealed class CompProperties_AreaScanner : CompProperties
{
    public float radius = 6f;

    public CompProperties_AreaScanner()
    {
        compClass = typeof(Comp_AreaScanner);
    }
}

public sealed class Comp_AreaScanner : ThingComp
{
    private CompProperties_AreaScanner Props => (CompProperties_AreaScanner)props;

    public int LastNearbyCount { get; private set; }

    public override void CompTick()
    {
        base.CompTick();
        if (!parent.Spawned || parent.Map == null)
        {
            return;
        }

        // Antipattern: allocates a new List and runs LINQ over all map things every single tick.
        List<Thing> nearby = parent.Map.listerThings.AllThings
            .Where(t => t.Position.InHorDistOf(parent.Position, Props.radius))
            .ToList();
        LastNearbyCount = nearby.Count;
    }
}
