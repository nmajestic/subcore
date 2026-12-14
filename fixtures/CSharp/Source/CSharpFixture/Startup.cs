using Verse;

namespace CSharpFixture;

[StaticConstructorOnStartup]
public static class Startup
{
    static Startup()
    {
        Log.Message("[CSharpFixture] loaded");
    }
}
