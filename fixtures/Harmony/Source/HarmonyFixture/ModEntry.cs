using HarmonyLib;
using Verse;

namespace HarmonyFixture;

public class ModEntry : Mod
{
    public ModEntry(ModContentPack content) : base(content)
    {
        new Harmony("subcore.fixture.harmony").PatchAll(typeof(ModEntry).Assembly);
        Log.Message("[HarmonyFixture] patched");
    }
}
