using NUnit.Framework;
using Subcore.Core.Logs;

namespace Subcore.Tests;

public class LogReaderTests
{
    private const string Xml = "subcore.fixture.xmlonly";
    private const string Harmony = "subcore.fixture.harmony";

    private static readonly string Sample = Path.Combine(Repo.Root, "tests/Subcore.Tests/Samples/player-log.txt");

    private static readonly ModIndex Mods = new(
    [
        new LogMod(Xml, "Subcore Fixture: XML Only", Path.Combine(Repo.Fixtures, "XmlOnly")),
        new LogMod(Harmony, "Subcore Fixture: Harmony", Path.Combine(Repo.Fixtures, "Harmony")),
    ]);

    private string _dir = "";

    [SetUp]
    public void SetUp() => _dir = Directory.CreateTempSubdirectory("subcore-test-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    [Test]
    public void A_log_is_split_into_entries_that_name_the_responsible_mod()
    {
        var log = new LogReader(Sample, Mods);
        var entries = log.Read(flush: true).Where(entry => !entry.IsEngine).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(log.Started, Is.EqualTo(new DateTimeOffset(2030, 1, 2, 10, 0, 0, TimeSpan.FromHours(-8))));
            Assert.That(log.Pid, Is.EqualTo(4242));
            Assert.That(log.ClosedCleanly);
            Assert.That(entries.Select(entry => (entry.Line, entry.Severity)), Is.EqualTo(new[]
            {
                (7, LogSeverity.Info),
                (9, LogSeverity.Error),
                (11, LogSeverity.Warning),
                (17, LogSeverity.Error),
                (25, LogSeverity.Error),
                (26, LogSeverity.Info),
            }));
        });

        var (missingTexture, warning, exception, reset) = (entries[1], entries[2], entries[3], entries[4]);
        Assert.Multiple(() =>
        {
            Assert.That(missingTexture.Mods, Is.EqualTo(new[] { Xml }));

            Assert.That(warning.Message, Is.EqualTo(
                "first line\n\n  third line, read from ~/notes.txt\n    - POSTFIX only looks like a patch line"));
            Assert.That(warning.Mods, Is.EqualTo(new[] { Harmony }));

            Assert.That(exception.Time, Is.EqualTo(new DateTimeOffset(2030, 1, 2, 10, 0, 4, TimeSpan.FromHours(-8))));
            Assert.That(exception.Message, Does.EndWith("\n ---> System.InvalidOperationException: inner"));
            Assert.That(exception.Frames.Select(frame => (frame.Kind, frame.Mod)), Is.EqualTo(new (LogFrameKind, string?)[]
            {
                (LogFrameKind.Game, Harmony),
                (LogFrameKind.Engine, null),
                (LogFrameKind.Harmony, Harmony),
                (LogFrameKind.Game, null),
            }));
            Assert.That(exception.Mods, Is.EqualTo(new[] { Harmony }));

            Assert.That(reset.IsRootCause);
            Assert.That(reset.Mods, Is.Empty);
        });
    }

    [Test]
    public void A_growing_log_is_continued_and_a_new_run_starts_over()
    {
        var path = Path.Combine(_dir, "Player.log");
        var text = File.ReadAllText(Sample);
        var log = new LogReader(path, Mods);
        var expected = new LogReader(Sample, Mods).Read(flush: true).Select(entry => (entry.Line, entry.Message)).ToList();

        Assert.That(log.Read(), Is.Empty, "the game has not made its log yet");

        // In pieces that end in the middle of lines and entries.
        var entries = new List<LogEntry>();
        for (var at = 0; at < text.Length; at += 37)
        {
            File.AppendAllText(path, text.Substring(at, Math.Min(37, text.Length - at)));
            entries.AddRange(log.Read());
        }

        Assert.That(entries.Select(entry => (entry.Line, entry.Message)), Is.EqualTo(expected));

        // As long as the old log, so only its start time tells them apart.
        File.WriteAllText(path, text.Replace("2030-01-02", "2030-01-03").Replace("Log closed.", "Not closed."));
        Assert.That(log.Read().Count(), Is.EqualTo(expected.Count - 1), "the last entry may not be finished");
        Assert.That(log.Started?.Day, Is.EqualTo(3));
        Assert.That(log.ClosedCleanly, Is.False);
        Assert.That(log.Read(flush: true).Single().Message, Is.EqualTo("Not closed."));
    }
}
