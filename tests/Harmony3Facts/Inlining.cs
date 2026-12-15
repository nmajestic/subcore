using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NUnit.Framework;

namespace Subcore.Harmony3Facts;

// AggressiveOptimization skips tiering so each caller is compiled once, fully optimized, on its first call.
// RimWorld 1.7 installs patched bodies itself (method-body hosting), which this standalone test cannot reproduce.
static class InlineTargets
{
    public static int Tiny(int x) => x + 1;

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static int CallerCompiledBeforePatch(int x) => Tiny(x) * 10;

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static int CallerCompiledAfterPatch(int x) => Tiny(x) * 10;
}

[TestFixture, NonParallelizable]
public class Inlining
{
    static void Add100(ref int __result) => __result += 100;

    [Test]
    public void Detour_does_not_reach_copies_inlined_before_the_patch()
    {
        if (typeof(Inlining).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true)
            Assert.Ignore("Debug builds disable JIT optimization, so nothing is inlined. Run with -c Release.");

        Assert.That(InlineTargets.CallerCompiledBeforePatch(1), Is.EqualTo(20));

        var harmony = new Harmony("subcore.facts.inlining");
        var tiny = AccessTools.Method(typeof(InlineTargets), nameof(InlineTargets.Tiny));
        try
        {
            harmony.Patch(tiny, postfix: new HarmonyMethod(typeof(Inlining), nameof(Add100)));

            Assert.That(tiny.Invoke(null, [1]), Is.EqualTo(102), "A real call sees the patch");
            var before = InlineTargets.CallerCompiledBeforePatch(1);
            var after = InlineTargets.CallerCompiledAfterPatch(1);
            TestContext.Out.WriteLine($"caller compiled before patch: {before}, after patch: {after}");

            Assert.That(before, Is.EqualTo(20), "The copy inlined before patching keeps the original code");
            Assert.That(after, Is.EqualTo(1020), "A caller compiled after patching calls the patched method");
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }
}
