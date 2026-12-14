using HarmonyLib;
using NUnit.Framework;

namespace Subcore.Harmony3Facts;

// Fact: the runtime patch registry that a conflict detector reads is
// Harmony.GetAllPatchedMethods() + Harmony.GetPatchInfo(method). It lists the patches of
// every Harmony instance (every mod ID). These tests use one Harmony copy; that the
// registry is shared across copies comes from Harmony's docs, not from a test here.
// Infix patches are registered on the OUTER method in Inner* lists, not on the member
// they target. A detector that only indexes the target member misses them.
[TestFixture, NonParallelizable]
public class PatchListing
{
    const string ModA = "subcore.facts.mod-a";
    const string ModB = "subcore.facts.mod-b";
    Harmony a = null!, b = null!;

    [SetUp]
    public void SetUp() { a = new Harmony(ModA); b = new Harmony(ModB); }

    [TearDown]
    public void TearDown() { a.UnpatchAll(ModA); b.UnpatchAll(ModB); }

    static void PrefixA() { }
    static void PrefixB() { }
    static void PostfixB() { }
    static Exception? FinalizerA(Exception? __exception) => __exception;
    static IEnumerable<CodeInstruction> TranspilerB(IEnumerable<CodeInstruction> instructions) => instructions;

    [Test]
    public void Every_patch_type_is_listed_with_owner_and_ordering()
    {
        var heal = AccessTools.Method(typeof(Pawn), nameof(Pawn.Heal));
        a.Patch(heal,
            prefix: new HarmonyMethod(typeof(PatchListing), nameof(PrefixA)) { priority = Priority.High },
            finalizer: new HarmonyMethod(typeof(PatchListing), nameof(FinalizerA)));
        b.Patch(heal,
            prefix: new HarmonyMethod(typeof(PatchListing), nameof(PrefixB)),
            postfix: new HarmonyMethod(typeof(PatchListing), nameof(PostfixB)) { before = [ModA] },
            transpiler: new HarmonyMethod(typeof(PatchListing), nameof(TranspilerB)));

        Assert.That(Harmony.GetAllPatchedMethods(), Does.Contain(heal));
        Assert.That(a.GetPatchedMethods(), Does.Contain(heal), "Per-instance view");

        var info = Harmony.GetPatchInfo(heal)!;
        Assert.That(info.Owners, Is.EquivalentTo(new[] { ModA, ModB }));

        var prefix = info.Prefixes.Single(p => p.owner == ModA);
        Assert.That((prefix.priority, prefix.PatchMethod.Name), Is.EqualTo((Priority.High, nameof(PrefixA))));

        // index is the order in which patches were added, counted per list.
        Assert.That(info.Prefixes.Select(p => (p.owner, p.index)), Is.EqualTo(new[] { (ModA, 0), (ModB, 1) }));

        var postfix = info.Postfixes.Single();
        Assert.That(postfix.owner, Is.EqualTo(ModB));
        Assert.That(postfix.before, Is.EqualTo(new[] { ModA }));
        Assert.That(postfix.index, Is.EqualTo(0), "First postfix, though the method already had a prefix");

        Assert.That(info.Transpilers.Single().owner, Is.EqualTo(ModB));
        Assert.That(info.Finalizers.Single().owner, Is.EqualTo(ModA));
        Assert.That(info.InnerPrefixes, Is.Empty);
        Assert.That(info.InnerPostfixes, Is.Empty);
        Assert.That(info.InnerFinalizers, Is.Empty);

        Assert.That(new Pawn().Heal(5), Is.EqualTo(105), "Pass-through patches keep behavior");
    }

    [Test]
    public void Unpatching_one_owner_leaves_the_others()
    {
        var heal = AccessTools.Method(typeof(Pawn), nameof(Pawn.Heal));
        a.Patch(heal, prefix: new HarmonyMethod(typeof(PatchListing), nameof(PrefixA)));
        b.Patch(heal, postfix: new HarmonyMethod(typeof(PatchListing), nameof(PostfixB)));

        a.UnpatchAll(ModA);

        Assert.That(Harmony.GetPatchInfo(heal)!.Owners, Is.EquivalentTo(new[] { ModB }));
        Assert.That(Harmony.HasAnyPatches(ModA), Is.False);
        Assert.That(Harmony.HasAnyPatches(ModB), Is.True);
    }

    [HarmonyPatch(typeof(Rules), nameof(Rules.Check))]
    static class CallInfix
    {
        [HarmonyInfix(typeof(Rules), nameof(Rules.Allowed), typeof(string))]
        [HarmonyPrefix]
        static bool Deny(ref bool __result)
        {
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Doubled))]
    static class FieldReadInfix
    {
        [HarmonyInfix(typeof(Pawn), nameof(Pawn.Health), InnerTargetKind.FieldRead)]
        [HarmonyPostfix]
        static void Hide(ref int __result) => __result = 7;
    }

    [Test]
    public void Infix_on_a_call_is_listed_on_the_outer_method()
    {
        a.CreateClassProcessor(typeof(CallInfix)).Patch();

        var outer = AccessTools.Method(typeof(Rules), nameof(Rules.Check));
        var inner = AccessTools.Method(typeof(Rules), nameof(Rules.Allowed));

        Assert.That(Rules.Check("x", 1), Is.False, "The infix is active");
        Assert.That(Rules.Allowed("x"), Is.True, "Other callers of the inner method are untouched");

        Assert.That(Harmony.GetPatchInfo(inner), Is.Null, "Nothing is registered on the inner method");
        var info = Harmony.GetPatchInfo(outer)!;
        Assert.That(info.Prefixes, Is.Empty);
        var infix = info.InnerPrefixes.Single();
        Assert.That(infix.owner, Is.EqualTo(ModA));
        Assert.That(infix.innerMethod?.Method, Is.EqualTo(inner), "Method targets are stored in innerMethod");
        Assert.That(infix.innerTarget, Is.Null);
    }

    // "pawn " + Health takes the field's address (ldflda) to call int.ToString, which is
    // not a FieldRead. Harmony rejects a selector that matches nothing.
    [Test]
    public void FieldRead_does_not_match_an_address_load()
    {
        var error = Assert.Throws<HarmonyException>(() => a.CreateClassProcessor(typeof(FieldReadInDescribe)).Patch())!;
        Assert.That(error.Message, Does.Contain("Found 0 matching operations"));
        Assert.That(Harmony.GetPatchInfo(AccessTools.Method(typeof(Pawn), nameof(Pawn.Describe)))?.Owners ?? [], Is.Empty);
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Describe))]
    static class FieldReadInDescribe
    {
        [HarmonyInfix(typeof(Pawn), nameof(Pawn.Health), InnerTargetKind.FieldRead)]
        [HarmonyPostfix]
        static void Hide(ref int __result) => __result = 7;
    }

    [Test]
    public void Infix_on_a_field_read_uses_innerTarget()
    {
        a.CreateClassProcessor(typeof(FieldReadInfix)).Patch();

        Assert.That(new Pawn().Doubled(), Is.EqualTo(14));

        var info = Harmony.GetPatchInfo(AccessTools.Method(typeof(Pawn), nameof(Pawn.Doubled)))!;
        var infix = info.InnerPostfixes.Single();
        Assert.That(infix.innerMethod, Is.Null, "Non-method targets are stored in innerTarget");
        Assert.That(infix.innerTarget!.Kind, Is.EqualTo(InnerTargetKind.FieldRead));
        Assert.That(infix.innerTarget.Member, Is.EqualTo(AccessTools.Field(typeof(Pawn), nameof(Pawn.Health))));
    }
}
