using Hex1b.Widgets;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Cli.Tui;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Hosts;
using Subcore.Core.Launch;
using Subcore.Core.Logs;

namespace Subcore.Tests;

public class SharedHelpersTests
{
    [Test]
    public void EnumFormatting_Snake_matches_public_json_strings_for_every_enum_value()
    {
        AssertAllEnumValues(new Dictionary<RunState, string>
        {
            [RunState.Starting] = "starting",
            [RunState.Running] = "running",
            [RunState.ClosedCleanly] = "closed_cleanly",
            [RunState.Crashed] = "crashed",
            [RunState.Killed] = "killed",
        });

        AssertAllEnumValues(new Dictionary<LogSeverity, string>
        {
            [LogSeverity.Trace] = "trace",
            [LogSeverity.Debug] = "debug",
            [LogSeverity.Info] = "info",
            [LogSeverity.Warning] = "warning",
            [LogSeverity.Error] = "error",
            [LogSeverity.Critical] = "critical",
        });

        AssertAllEnumValues(new Dictionary<StopOutcome, string>
        {
            [StopOutcome.NotRunning] = "not_running",
            [StopOutcome.Normal] = "normal",
            [StopOutcome.Forced] = "forced",
            [StopOutcome.Crashed] = "crashed",
        });

        AssertAllEnumValues(new Dictionary<CheckStatus, string>
        {
            [CheckStatus.Ok] = "ok",
            [CheckStatus.Warn] = "warn",
            [CheckStatus.Fail] = "fail",
            [CheckStatus.NotFound] = "not_found",
        });

        AssertAllEnumValues(new Dictionary<InstallMethod, string>
        {
            [InstallMethod.Unknown] = "unknown",
            [InstallMethod.Official] = "official",
            [InstallMethod.Aur] = "aur",
            [InstallMethod.AppImage] = "appimage",
            [InstallMethod.Tarball] = "tarball",
        });

        AssertAllEnumValues(new Dictionary<UninstallStatus, string>
        {
            [UninstallStatus.Removed] = "removed",
            [UninstallStatus.NotInstalled] = "not_installed",
            [UninstallStatus.Manual] = "manual",
        });

        AssertAllEnumValues(new Dictionary<InstallStatus, string>
        {
            [InstallStatus.Installed] = "installed",
            [InstallStatus.UpToDate] = "up_to_date",
            [InstallStatus.Skipped] = "skipped",
            [InstallStatus.Manual] = "manual",
        });
    }

    [Test]
    public void TextHelpers_TrimOrNull_handles_null_whitespace_and_padded_values()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(TextHelpers.TrimOrNull(null), Is.Null);
            Assert.That(TextHelpers.TrimOrNull(string.Empty), Is.Null);
            Assert.That(TextHelpers.TrimOrNull("   \t\r\n "), Is.Null);
            Assert.That(TextHelpers.TrimOrNull("  ThingDef  "), Is.EqualTo("ThingDef"));
            Assert.That(TextHelpers.TrimOrNull("Core"), Is.EqualTo("Core"));
        }
    }

    [Test]
    public void DefLoadOrder_CompareByLoadOrder_respects_order_comparer_and_line()
    {
        var loadOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ludeon.rimworld"] = 0,
            ["example.mod"] = 1,
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                DefLoadOrder.CompareByLoadOrder("ludeon.rimworld", "z.xml", 99, "example.mod", "a.xml", 1, loadOrder),
                Is.LessThan(0));
            Assert.That(
                DefLoadOrder.CompareByLoadOrder("example.mod", "a.xml", 1, "unlisted.mod", "a.xml", 1, loadOrder),
                Is.LessThan(0));
            Assert.That(
                DefLoadOrder.CompareByLoadOrder("example.mod", "A.xml", 10, "example.mod", "b.xml", 1, loadOrder),
                Is.LessThan(0));
            Assert.That(
                DefLoadOrder.CompareByLoadOrder("example.mod", "b.xml", 1, "example.mod", "A.xml", 10, loadOrder, StringComparison.Ordinal),
                Is.GreaterThan(0));
            Assert.That(
                DefLoadOrder.CompareByLoadOrder("example.mod", "a.xml", 5, "example.mod", "a.xml", 12, loadOrder),
                Is.LessThan(0));
        }
    }

    [Test]
    public void RelativePathHelpers_normalizes_separators_and_adds_parent_directories()
    {
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        RelativePathHelpers.AddDirAndParents(dirs, @"skills\defs\references\");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(RelativePathHelpers.NormalizeRel(@"a\b\c/\"), Is.EqualTo("a/b/c"));
            Assert.That(dirs, Is.EquivalentTo(new[] { "skills/defs/references", "skills/defs", "skills" }));
        }
    }

    [Test]
    public void GameDirResolver_TryResolve_respects_fallbackToOverride_on_failure()
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-gamedir-test-").FullName;
        try
        {
            var host = new HostEnvironment(tempDir, _ => null);
            var config = new SubcoreConfig();
            var missingOverride = Path.Combine(tempDir, "does-not-exist");
            var overrides = new PathOverrides(null, missingOverride, null);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(
                    GameDirResolver.TryResolve(host, config, overrides, fallbackToOverride: true),
                    Is.EqualTo(missingOverride));
                Assert.That(
                    GameDirResolver.TryResolve(host, config, overrides, fallbackToOverride: false),
                    Is.Null);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void TuiHelpers_SetTextBoxState_sets_text_clears_selection_and_moves_cursor()
    {
        var state = new TextBoxState { Text = "initial" };
        state.SelectionAnchor = 0;
        state.CursorPosition = 4;

        TuiHelpers.SetTextBoxState(state, "updated");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(state.Text, Is.EqualTo("updated"));
            Assert.That(state.HasSelection, Is.False);
            Assert.That(state.CursorPosition, Is.EqualTo("updated".Length));
        }
    }

    [Test]
    public void SqliteSchemaHelper_sets_busy_timeout_on_readonly_and_readwrite_connections()
    {
        var temp = Directory.CreateTempSubdirectory("subcore-sqlite-helper-").FullName;
        try
        {
            var dbPath = Path.Combine(temp, "test.db");
            using (var rw = SqliteSchemaHelper.Open(dbPath, readOnly: false))
            {
                using var cmd = rw.CreateCommand();
                cmd.CommandText = "PRAGMA busy_timeout;";
                var rwTimeout = Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                Assert.That(rwTimeout, Is.EqualTo(5000));
            }

            using (var ro = SqliteSchemaHelper.Open(dbPath, readOnly: true))
            {
                using var cmd = ro.CreateCommand();
                cmd.CommandText = "PRAGMA busy_timeout;";
                var roTimeout = Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                Assert.That(roTimeout, Is.EqualTo(5000));
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static void AssertAllEnumValues<TEnum>(Dictionary<TEnum, string> expected)
        where TEnum : struct, Enum
    {
        var values = Enum.GetValues<TEnum>();
        Assert.That(values, Has.Length.EqualTo(expected.Count), $"Expected every {typeof(TEnum).Name} value to be covered.");

        using (Assert.EnterMultipleScope())
        {
            foreach (var value in values)
            {
                Assert.That(
                    EnumFormatting.Snake(value),
                    Is.EqualTo(expected[value]),
                    $"{typeof(TEnum).Name}.{value}");
            }
        }
    }
}
