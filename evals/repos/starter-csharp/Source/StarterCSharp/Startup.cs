using Verse;

namespace StarterCSharp;

[StaticConstructorOnStartup]
public static class Startup
{
    static Startup()
    {
        Log.Message("[StarterCSharp] loaded");
    }
}
