using HarmonyLib;
using Verse;

namespace HarmonyFixture;

[HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
public static class GameFinalizeInitPatch
{
    public static void Postfix()
    {
        Log.Message("[HarmonyFixture] Game.FinalizeInit postfix ran");
    }
}
