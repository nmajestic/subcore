using HarmonyLib;
using Verse;

namespace BrokenCSharp;

public class ModEntry : Mod
{
    public ModEntry(ModContentPack content) : base(content)
    {
        new Harmony("eval.broken.csharp").PatchAll();
    }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
public class BrokenHitPointsPatch
{
    // Broken: non-static method, missing ref on __result, and intentional compile error
    public void Postfix(int __result)
    {
        __result = UndefinedHelper.Clamp(__result, 1);
    }
}
