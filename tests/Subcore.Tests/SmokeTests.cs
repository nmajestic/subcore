using System.Xml.Linq;
using NUnit.Framework;

namespace Subcore.Tests;

// Runs only on request, on a machine with RimWorld 1.7 installed. CI never runs it:
//   SUBCORE_GAME_DIR=/path/to/RimWorld dotnet test tests/Subcore.Tests --filter TestCategory=Smoke
// A skeleton for now. It grows into "build a fixture, launch the game, read the log" as the
// commands it needs land.
[Explicit("Needs a RimWorld install")]
[Category("Smoke")]
public class SmokeTests
{
    [Test]
    public void Installed_game_matches_the_version_the_fixtures_compile_against()
    {
        var game = Environment.GetEnvironmentVariable("SUBCORE_GAME_DIR");
        Assert.That(game, Is.Not.Null.And.Not.Empty, "Set SUBCORE_GAME_DIR to the RimWorld install folder.");

        var csproj = Path.Combine(Repo.Fixtures, "CSharp", "Source", "CSharpFixture", "CSharpFixture.csproj");
        var pinned = XDocument.Load(csproj).Descendants("PackageReference").Single().Attribute("Version")!.Value;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Path.Combine(game!, "Assembly-CSharp.dll"), Does.Exist);
            // Version.txt reads like "1.7.5028 rev893".
            Assert.That(File.ReadAllText(Path.Combine(game!, "Version.txt")).Split(' ')[0], Is.EqualTo(pinned));
        }
    }
}
