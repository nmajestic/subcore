using HarmonyLib;
using Verse;

namespace LegacyMod;

public class ModEntry : Mod
{
    public ModEntry(ModContentPack content) : base(content)
    {
        var harmony = new Harmony("eval.legacy.mod");
        harmony.PatchAll();
    }
}
