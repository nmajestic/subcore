using NUnit.Framework;
using Subcore.Core.Launch;

namespace Subcore.Tests;

public sealed class WindowsProcessTests
{
    [TestCase("plain", "plain")]
    [TestCase("", "\"\"")]
    [TestCase("two words", "\"two words\"")]
    [TestCase(@"C:\no\spaces\", @"C:\no\spaces\")]
    [TestCase(@"C:\with space\", "\"C:\\with space\\\\\"")]
    [TestCase("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [TestCase(@"a\""b", "\"a\\\\\\\"b\"")]
    public void Quotes_arguments_so_that_they_arrive_unchanged(string arg, string quoted)
    {
        Assert.That(
            WindowsProcess.CommandLine(@"C:\Games\Rim World\game.exe", [arg]),
            Is.EqualTo($"\"C:\\Games\\Rim World\\game.exe\" {quoted}"));
    }

    [Test]
    public void Writes_the_environment_sorted_and_ended_by_an_empty_entry()
    {
        var block = WindowsProcess.EnvironmentBlock(new Dictionary<string, string> { ["b"] = "2", ["A"] = "1 x" });

        Assert.That(block, Is.EqualTo("A=1 x\0b=2\0\0"));
    }
}
