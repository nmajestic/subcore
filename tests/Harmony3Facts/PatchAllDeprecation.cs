using System.Reflection;
using HarmonyLib;
using NUnit.Framework;

namespace Subcore.Harmony3Facts;

// Fact: every Harmony API that infers the caller's assembly is [Obsolete] in Harmony 3,
// because .NET 10 inlining and tail calls can make the inference pick the wrong assembly.
// Generated code must pass the assembly explicitly.
[TestFixture]
public class PatchAllDeprecation
{
    static IEnumerable<TestCaseData> InferredAssemblyOverloads()
    {
        yield return new TestCaseData(nameof(Harmony.PatchAll), Type.EmptyTypes);
        yield return new TestCaseData(nameof(Harmony.PatchAllUncategorized), Type.EmptyTypes);
        yield return new TestCaseData(nameof(Harmony.PatchCategory), new[] { typeof(string) });
        yield return new TestCaseData(nameof(Harmony.UnpatchCategory), new[] { typeof(string) });
    }

    [TestCaseSource(nameof(InferredAssemblyOverloads))]
    public void Overload_without_assembly_is_obsolete(string name, Type[] parameters)
    {
        var method = typeof(Harmony).GetMethod(name, parameters)!;
        Assert.That(method.GetCustomAttribute<ObsoleteAttribute>(), Is.Not.Null, $"{name}({parameters.Length} args) should be obsolete");
    }

    [Test]
    public void Explicit_assembly_overloads_are_not_obsolete()
    {
        foreach (var (name, parameters) in new[]
        {
            (nameof(Harmony.PatchAll), new[] { typeof(Assembly) }),
            (nameof(Harmony.PatchAllUncategorized), new[] { typeof(Assembly) }),
            (nameof(Harmony.PatchCategory), new[] { typeof(Assembly), typeof(string) }),
            (nameof(Harmony.UnpatchCategory), new[] { typeof(Assembly), typeof(string) }),
        })
            Assert.That(typeof(Harmony).GetMethod(name, parameters)!.GetCustomAttribute<ObsoleteAttribute>(), Is.Null, name);
    }
}
