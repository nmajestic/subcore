using System.Reflection.Emit;
using HarmonyLib;
using NUnit.Framework;

namespace Subcore.Harmony3Facts;

// Facts for the transpiler helper:
// - CodeMatch.GetsProperty / SetsProperty are new in Harmony 3 and match accessor calls.
// - A branch to a label that no instruction carries is rejected at patch time.
// - CodeMatcher itself has no API changes between 2.4.3 and 3.0 (checked in the source diff).
[TestFixture, NonParallelizable]
public class Transpilers
{
    Harmony harmony = null!;

    [SetUp] public void SetUp() => harmony = new Harmony("subcore.facts.transpilers");
    [TearDown] public void TearDown() => harmony.UnpatchAll(harmony.Id);

    static int FixedMood(Pawn pawn) => 10;

    static IEnumerable<CodeInstruction> ReplaceMoodGetter(IEnumerable<CodeInstruction> instructions) =>
        new CodeMatcher(instructions)
            .MatchStartForward(CodeMatch.GetsProperty(() => default(Pawn)!.Mood))
            .ThrowIfInvalid("get_Mood call not found")
            .SetInstruction(CodeInstruction.Call(() => FixedMood(default!)))
            .InstructionEnumeration();

    static IEnumerable<CodeInstruction> BranchToUnplacedLabel(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var nowhere = generator.DefineLabel();
        yield return new CodeInstruction(OpCodes.Br, nowhere);
        foreach (var instruction in instructions)
            yield return instruction;
    }

    [Test]
    public void GetsProperty_matches_the_getter_call()
    {
        harmony.Patch(AccessTools.Method(typeof(Rules), nameof(Rules.ReadMood)),
            transpiler: new HarmonyMethod(typeof(Transpilers), nameof(ReplaceMoodGetter)));
        Assert.That(Rules.ReadMood(new Pawn()), Is.EqualTo(11));
    }

    [Test]
    public void Branch_to_a_label_that_is_never_placed_is_rejected()
    {
        var target = AccessTools.Method(typeof(Rules), nameof(Rules.Twice));
        var error = Assert.Catch(() => harmony.Patch(target, transpiler: new HarmonyMethod(typeof(Transpilers), nameof(BranchToUnplacedLabel))))!;
        TestContext.Out.WriteLine(error);
        Assert.That(Harmony.GetPatchInfo(target), Is.Null);
        Assert.That(Rules.Twice(3), Is.EqualTo(6));
    }
}
