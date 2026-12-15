using System.Runtime.CompilerServices;

namespace Subcore.Harmony3Facts;

// Targets are NoInlining so the JIT cannot inline away a patch (inlining is tested in Inlining.cs).

public class Pawn
{
    public int Health = 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Heal(int amount) => Health += amount;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Describe() => "pawn " + Health;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Doubled() => Health * 2;

    public int Mood { [MethodImpl(MethodImplOptions.NoInlining)] get; set; } = 50;
}

public class Building
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Heal(int amount) => amount;
}

public static class Rules
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Allowed(string value) => value.Length > 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Check(string value, int mode) => Allowed(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ReadMood(Pawn pawn) => pawn.Mood + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Twice(int x) => x * 2;
}
