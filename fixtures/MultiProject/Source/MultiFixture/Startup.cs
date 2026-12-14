using MultiFixture.Api;
using MultiFixture.Core;
using Verse;

namespace MultiFixture;

[StaticConstructorOnStartup]
public static class Startup
{
    static Startup()
    {
        IGreeter greeter = new Greeter();
        Log.Message("[MultiFixture] " + greeter.Greet("RimWorld"));
    }
}
