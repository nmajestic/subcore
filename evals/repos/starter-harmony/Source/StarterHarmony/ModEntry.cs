using HarmonyLib;
using Verse;

namespace StarterHarmony;

public class ModEntry : Mod
{
    public ModEntry(ModContentPack content) : base(content)
    {
        new Harmony("eval.starter.harmony").PatchAll(typeof(ModEntry).Assembly);
    }
}
