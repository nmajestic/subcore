using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Subcore.Evals;

namespace Subcore.Tests;

[TestFixture]
public class ClampPostfixCheckerTests
{
    [TestCase("static void Postfix(ref int __result) { if (__result < 1) __result = 1; }")]
    [TestCase("static void Postfix(ref int __result) { if (__result >= 1) return; __result = 1; }")]
    [TestCase("static void Postfix(ref int __result) => __result = Mathf.Max(__result, Min);")]
    [TestCase("static void Postfix(ref int __result) => __result = System.Math.Max(1, __result);")]
    [TestCase("static void Postfix(ref int __result) { __result = __result <= 0 ? 1 : __result; }")]
    [TestCase("static void Postfix(ref int __result) { __result = __result switch { < 1 => 1, _ => __result }; }")]
    [TestCase("static void Postfix(ref int __result) { var fixedValue = Math.Max(__result, 1); __result = fixedValue; }")]
    [TestCase("static void Postfix(ref int __result) { __result = AtLeast(__result, 1); }")]
    [TestCase("static void Postfix(ref int __result) { Clamp(ref __result); }")]
    [TestCase("static void Postfix(ref float __result) => __result = Mathf.Max(__result, 1f);")]
    [TestCase("static int Postfix(int __result) => Mathf.Max(__result, 1);")]
    [TestCase("static void Postfix(Thing __instance, ref int __result) { if (!__instance.def.useHitPoints) return; if (__result < 1) __result = 1; }")]
    [TestCase("static void Postfix(Thing __instance, ref int __result) { if (__instance == null || __instance.Destroyed) { return; } __result = Math.Max(__result, 1); }")]
    [TestCase("static void Postfix(Thing __instance, ref int __result) { __result = Mathf.Clamp(__result, 1, __instance.MaxHitPoints); }")]
    [TestCase("static void Postfix(ref int __result) { if (__result < 1) { Log.Message(\"low\"); __result = 1; } }")]
    public void Accepts_postfixes_that_raise_low_results_to_one(string method) =>
        Assert.That(ClampPostfixChecker.Check(Parse(method)).Ok, Is.True, ClampPostfixChecker.Check(Parse(method)).Detail);

    [TestCase("static void Postfix(ref int __result) { if (__result >= 1) __result = 1; }")]
    [TestCase("static void Postfix(ref int __result) => __result = Mathf.Clamp(__result, 0, 1);")]
    [TestCase("static void Postfix(ref int __result) { __result = __result < 1 ? __result : 1; }")]
    [TestCase("static void Postfix(ref int __result) => __result = Mathf.Min(__result, 1);")]
    [TestCase("static void Postfix(ref int __result) { __result = 1; }")]
    [TestCase("static void Postfix(ref int __result) { if (false) __result = Math.Max(__result, 1); }")]
    [TestCase("static void Postfix(ref int __result) { Math.Max(__result, 1); }")]
    [TestCase("static void Postfix(ref int __result) { __result = Math.Max(__result, 1); __result = 0; }")]
    [TestCase("static void Postfix(ref int __result) { if (__result == 0) __result = 1; }")]
    [TestCase("static void Postfix(Thing __instance, ref int __result) { __result = __instance.MaxHitPoints; }")]
    [TestCase("static void Postfix(ref int __result) { while (__result < 1) __result--; }")]
    [TestCase("static void Postfix(ref int __result) { __result = Unknown.Fix(__result); }")]
    [TestCase("static void Postfix(int __result) { __result = Math.Max(__result, 1); }")]
    [TestCase("static int Postfix(int __result) => __result;")]
    [TestCase("static void Postfix(ref float __result) { if (__result <= 0f) __result = 1f; }")]
    public void Rejects_postfixes_that_do_not_clamp(string method) =>
        Assert.That(ClampPostfixChecker.Check(Parse(method)).Ok, Is.False);

    private static MethodDeclarationSyntax Parse(string method)
    {
        var root = CSharpSyntaxTree.ParseText($$"""
            public static class HitPointsPatch
            {
                private const int Min = 1;

                public {{method}}

                private static int AtLeast(int value, int low) => value < low ? low : value;

                private static void Clamp(ref int value)
                {
                    if (value < 1)
                        value = 1;
                }
            }
            """).GetCompilationUnitRoot();
        return root.DescendantNodes().OfType<MethodDeclarationSyntax>().First(m => m.Identifier.ValueText == "Postfix");
    }
}
