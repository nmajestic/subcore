using HarmonyLib;
using NUnit.Framework;

namespace Subcore.Harmony3Facts;

// Fact: Harmony 3 type-checks injected parameters such as __instance and __result
// when the patch is applied, and rejects definite mismatches. Harmony 2 accepted them
// and failed (or corrupted memory) only when the patched method ran.
[TestFixture, NonParallelizable]
public class Injections
{
    Harmony harmony = null!;

    [SetUp] public void SetUp() => harmony = new Harmony("subcore.facts.injections");
    [TearDown] public void TearDown() => harmony.UnpatchAll(harmony.Id);

    static void WrongInstance(Building __instance) { }
    static void WrongResult(ref string __result) { }
    static void WiderResult(object __result) { }
    static void WiderInstance(object __instance) { }
    static void RefOriginalMethod(ref System.Reflection.MethodBase __originalMethod) { }

    [HarmonyUncheckedReferenceBinding]
    static void UncheckedWrongInstance(Building __instance) { }

    static readonly System.Reflection.MethodInfo Heal = AccessTools.Method(typeof(Pawn), nameof(Pawn.Heal));

    void Prefix(string name) => harmony.Patch(Heal, prefix: new HarmonyMethod(typeof(Injections), name));
    void Postfix(string name) => harmony.Patch(Heal, postfix: new HarmonyMethod(typeof(Injections), name));

    // A rejected patch leaves an empty registry entry behind: GetPatchInfo is not null and
    // GetAllPatchedMethods still lists the method. A conflict detector must skip entries
    // that have no patches instead of reporting them.
    static void AssertNothingInstalled()
    {
        var info = Harmony.GetPatchInfo(Heal);
        Assert.That(info, Is.Not.Null, "An empty entry stays behind");
        Assert.That(info!.Owners, Is.Empty, "A rejected patch must not be registered");
        Assert.That(Harmony.GetAllPatchedMethods(), Does.Contain(Heal), "and the method is still listed");
        Assert.That(new Pawn().Heal(1), Is.EqualTo(101), "and the method must behave as before");
    }

    [Test]
    public void Unrelated_instance_type_is_rejected_at_patch_time()
    {
        var error = Assert.Catch(() => Prefix(nameof(WrongInstance)))!;
        TestContext.Out.WriteLine(error);
        AssertNothingInstalled();
    }

    [Test]
    public void Wrong_result_type_is_rejected_at_patch_time()
    {
        var error = Assert.Catch(() => Postfix(nameof(WrongResult)))!;
        TestContext.Out.WriteLine(error);
        AssertNothingInstalled();
    }

    [Test]
    public void Ref_on_a_value_only_injection_is_rejected() =>
        Assert.Catch(() => Prefix(nameof(RefOriginalMethod)));

    [Test]
    public void Wider_types_are_accepted()
    {
        Assert.DoesNotThrow(() => Prefix(nameof(WiderInstance)));
        Assert.DoesNotThrow(() => Postfix(nameof(WiderResult)));
        Assert.That(new Pawn().Heal(1), Is.EqualTo(101));
    }

    [Test]
    public void Unchecked_reference_binding_opts_out_per_patch_method()
    {
        Assert.DoesNotThrow(() => Prefix(nameof(UncheckedWrongInstance)));
        var patch = Harmony.GetPatchInfo(Heal)!.Prefixes.Single();
        Assert.That(patch.uncheckedReferenceBinding, Is.True, "The opt-out is visible to a conflict detector");
    }
}
