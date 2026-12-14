using System.Collections.Generic;
using RimWorld;
using Verse;

namespace StorytellerFixture;

public sealed class StorytellerCompProperties_FixturePacing : StorytellerCompProperties
{
    public float intervalDays = 10f;

    public StorytellerCompProperties_FixturePacing()
    {
        compClass = typeof(StorytellerComp_FixturePacing);
    }
}

public sealed class StorytellerComp_FixturePacing : StorytellerComp
{
    private StorytellerCompProperties_FixturePacing Props => (StorytellerCompProperties_FixturePacing)props;

    public static int FixtureVersion() => 1;

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        if (!Rand.MTBEventOccurs(Props.intervalDays, 60000f, 1000f))
            yield break;

        var def = IncidentDefOf.VisitorGroup;
        var parms = GenerateParms(def.category, target);
        if (def.Worker.CanFireNow(parms))
            yield return new FiringIncident(def, this, parms);
    }
}
