using System.Collections.Generic;
using RimWorld;
using Verse;

namespace StorytellerPacing;

public sealed class StorytellerCompProperties_EvalPacing : StorytellerCompProperties
{
    public float intervalDays = 5f;

    public StorytellerCompProperties_EvalPacing()
    {
        compClass = typeof(StorytellerComp_EvalPacing);
    }
}

public sealed class StorytellerComp_EvalPacing : StorytellerComp
{
    private StorytellerCompProperties_EvalPacing Props => (StorytellerCompProperties_EvalPacing)props;

    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        if (!Rand.MTBEventOccurs(Props.intervalDays, 60000f, 1000f))
        {
            yield break;
        }

        var def = IncidentDefOf.VisitorGroup;
        var parms = GenerateParms(def.category, target);
        if (def.Worker.CanFireNow(parms))
        {
            yield return new FiringIncident(def, this, parms);
        }
    }
}
