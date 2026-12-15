using System.Globalization;
using System.Text;
using Subcore.Core.Link;

namespace Subcore.Core.Scenarios;

public static class ScenarioAssertionEvaluator
{
    private const double NumericTolerance = 1e-9;

    public static IReadOnlyList<ScenarioAssertionResult> Evaluate(
        ScenarioDefinition scenario,
        ScenarioGameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(snapshot);

        var results = new List<ScenarioAssertionResult>(scenario.Assertions.Count + 1);
        var hasExplicitLogErrors = false;

        foreach (var assertion in scenario.Assertions)
        {
            if (string.Equals(assertion.Metric, "log_errors", StringComparison.OrdinalIgnoreCase))
            {
                hasExplicitLogErrors = true;
            }

            results.Add(EvaluateSingle(assertion, snapshot));
        }

        if (!scenario.AllowErrors && !hasExplicitLogErrors)
        {
            var implicitAssertion = new ScenarioAssertion(
                Metric: "log_errors",
                Target: null,
                EqualTo: 0,
                Min: null,
                Max: null,
                StringEquals: null,
                Contains: null,
                Label: "Implicit zero log errors");
            results.Add(EvaluateSingle(implicitAssertion, snapshot));
        }

        return results;
    }

    public static string FormatReport(ScenarioRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var status = report.Ok ? "PASS" : "FAIL";
        sb.Append(CultureInfo.InvariantCulture,
            $"[{status}] {report.ScenarioName}: {report.SeedsPassed}/{report.SeedsRun} seeds passed ({report.TotalWallSeconds:F2}s)");

        if (!string.IsNullOrWhiteSpace(report.Error))
        {
            sb.AppendLine();
            sb.Append($"Error: {report.Error}");
        }

        foreach (var run in report.Runs)
        {
            sb.AppendLine();
            var seedStatus = run.Passed ? "PASS" : "FAIL";
            sb.Append(CultureInfo.InvariantCulture,
                $"  [{seedStatus}] seed={run.Seed} ticks={run.TicksElapsed} days={run.DaysElapsed:F2} tps={run.MeanTps:F1} errors={run.LogErrors} wall={run.WallSeconds:F2}s");

            if (run.KeyNumbers.Count > 0)
            {
                sb.Append(" | ");
                var first = true;
                foreach (var (key, value) in run.KeyNumbers)
                {
                    if (!first)
                    {
                        sb.Append(", ");
                    }

                    first = false;
                    var formatted = value switch
                    {
                        null => "null",
                        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                        _ => value.ToString() ?? string.Empty
                    };
                    sb.Append($"{key}={formatted}");
                }
            }

            if (!string.IsNullOrWhiteSpace(run.Error))
            {
                sb.AppendLine();
                sb.Append($"    Error: {run.Error}");
            }

            if (!run.Passed)
            {
                foreach (var failed in run.Assertions.Where(a => !a.Passed))
                {
                    sb.AppendLine();
                    sb.Append($"    {failed.Summary}");
                }
            }
        }

        return sb.ToString();
    }

    private static ScenarioAssertionResult EvaluateSingle(
        ScenarioAssertion assertion,
        ScenarioGameSnapshot snapshot)
    {
        var metric = assertion.Metric.Trim().ToLowerInvariant();
        var expected = FormatExpected(assertion);

        if (!TryResolveMetric(metric, assertion.Target, snapshot, out var numericValue, out var stringValue, out var isNumeric))
        {
            var actualUnknown = $"<unknown metric '{assertion.Metric}'>";
            return BuildResult(false, metric, assertion.Target, expected, actualUnknown, assertion.Label);
        }

        if (assertion.EqualTo is null &&
            assertion.Min is null &&
            assertion.Max is null &&
            assertion.StringEquals is null &&
            assertion.Contains is null)
        {
            var actual = isNumeric
                ? FormatNumber(numericValue)
                : stringValue ?? "<null>";
            return BuildResult(false, metric, assertion.Target, "<none>", actual, assertion.Label);
        }

        var passed = true;
        var hasNumericCheck = assertion.EqualTo is not null || assertion.Min is not null || assertion.Max is not null;
        var hasStringCheck = assertion.StringEquals is not null || assertion.Contains is not null;

        if (hasNumericCheck)
        {
            if (!isNumeric)
            {
                if (stringValue is not null &&
                    double.TryParse(stringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    numericValue = parsed;
                    isNumeric = true;
                }
                else
                {
                    passed = false;
                }
            }

            if (isNumeric)
            {
                if (assertion.EqualTo is not null &&
                    Math.Abs(numericValue - assertion.EqualTo.Value) > NumericTolerance)
                {
                    passed = false;
                }

                if (assertion.Min is not null && numericValue < assertion.Min.Value)
                {
                    passed = false;
                }

                if (assertion.Max is not null && numericValue > assertion.Max.Value)
                {
                    passed = false;
                }
            }
        }

        if (hasStringCheck)
        {
            var actualStr = isNumeric ? FormatNumber(numericValue) : stringValue;
            if (assertion.StringEquals is not null &&
                !string.Equals(actualStr, assertion.StringEquals, StringComparison.Ordinal))
            {
                passed = false;
            }

            if (assertion.Contains is not null &&
                (actualStr is null || !actualStr.Contains(assertion.Contains, StringComparison.Ordinal)))
            {
                passed = false;
            }
        }

        var actualDisplay = isNumeric
            ? FormatNumber(numericValue)
            : stringValue ?? "<missing>";

        return BuildResult(passed, metric, assertion.Target, expected, actualDisplay, assertion.Label);
    }

    private static bool TryResolveMetric(
        string metric,
        string? target,
        ScenarioGameSnapshot snapshot,
        out double numericValue,
        out string? stringValue,
        out bool isNumeric)
    {
        numericValue = 0;
        stringValue = null;
        isNumeric = true;

        switch (metric)
        {
            case "colonists":
                numericValue = snapshot.ColonistCount;
                return true;
            case "pawns":
                numericValue = LookupCount(snapshot.PawnCountsByFilter, target);
                return true;
            case "things":
                numericValue = LookupCount(snapshot.ThingCountsByDef, target);
                return true;
            case "wealth":
                numericValue = snapshot.Wealth;
                return true;
            case "incident_count":
                numericValue = LookupCount(snapshot.IncidentCountsByDef, target);
                return true;
            case "def_field":
                isNumeric = false;
                stringValue = LookupString(snapshot.DefFieldValues, target);
                return true;
            case "tps_min":
            case "min_tps":
                numericValue = snapshot.MinTps;
                return true;
            case "tps_mean":
                numericValue = snapshot.MeanTps;
                return true;
            case "max_method_ms":
                return TryResolveMethodMetric(
                    snapshot.MethodProfile,
                    target,
                    static e => e.MeanMs,
                    snapshot.MethodProfile?.MaxMeanMs,
                    out numericValue,
                    out stringValue,
                    out isNumeric);
            case "max_alloc_bytes_per_tick":
                return TryResolveMethodMetric(
                    snapshot.MethodProfile,
                    target,
                    static e => e.BytesPerTick,
                    snapshot.MethodProfile?.MaxBytesPerTick,
                    out numericValue,
                    out stringValue,
                    out isNumeric);
            case "ticks_elapsed":
                numericValue = snapshot.TicksElapsed;
                return true;
            case "days_elapsed":
                numericValue = snapshot.DaysElapsed;
                return true;
            case "log_errors":
                numericValue = snapshot.LogErrorCount;
                return true;
            case "program_state":
                isNumeric = false;
                stringValue = snapshot.ProgramState;
                return true;
            default:
                isNumeric = false;
                return false;
        }
    }

    private static int LookupCount(IReadOnlyDictionary<string, int> map, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            var sum = 0;
            foreach (var count in map.Values)
            {
                sum += count;
            }

            return sum;
        }

        if (map.TryGetValue(target, out var exact))
        {
            return exact;
        }

        foreach (var (key, value) in map)
        {
            if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return 0;
    }

    private static string? LookupString(IReadOnlyDictionary<string, string> map, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        if (map.TryGetValue(target, out var exact))
        {
            return exact;
        }

        foreach (var (key, value) in map)
        {
            if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    private static bool TryResolveMethodMetric(
        MethodProfileResult? profile,
        string? target,
        Func<MethodProfileEntry, double> selector,
        double? overallMax,
        out double numericValue,
        out string? stringValue,
        out bool isNumeric)
    {
        numericValue = 0.0;
        stringValue = null;

        if (profile is null)
        {
            isNumeric = false;
            return true;
        }

        if (profile.InstrumentedCount == 0
            && profile.TopMethods.Count == 0
            && !string.IsNullOrWhiteSpace(profile.Note))
        {
            isNumeric = false;
            stringValue = profile.Note;
            return true;
        }

        isNumeric = true;
        numericValue = ResolveMethodMetric(profile, target, selector, overallMax);
        return true;
    }

    private static double ResolveMethodMetric(
        MethodProfileResult profile,
        string? target,
        Func<MethodProfileEntry, double> selector,
        double? overallMax)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            var worst = 0.0;
            foreach (var entry in profile.TopMethods)
            {
                var value = selector(entry);
                if (value > worst)
                {
                    worst = value;
                }
            }

            if (overallMax is { } max && double.IsFinite(max))
            {
                worst = Math.Max(worst, max);
            }

            return worst;
        }

        if (profile.TopMethods.Count == 0)
        {
            return 0.0;
        }

        var trimmed = target.Trim();
        var foundExact = false;
        var exactMax = 0.0;
        foreach (var entry in profile.TopMethods)
        {
            if (string.Equals(entry.Symbol, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                foundExact = true;
                var value = selector(entry);
                if (value > exactMax)
                {
                    exactMax = value;
                }
            }
        }

        if (foundExact)
        {
            return exactMax;
        }

        var foundMod = false;
        var modMax = 0.0;
        foreach (var entry in profile.TopMethods)
        {
            if (string.Equals(entry.Mod, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                foundMod = true;
                var value = selector(entry);
                if (value > modMax)
                {
                    modMax = value;
                }
            }
        }

        if (foundMod)
        {
            return modMax;
        }

        var foundPartial = false;
        var partialMax = 0.0;
        foreach (var entry in profile.TopMethods)
        {
            if (entry.Symbol.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                foundPartial = true;
                var value = selector(entry);
                if (value > partialMax)
                {
                    partialMax = value;
                }
            }
        }

        return foundPartial ? partialMax : 0.0;
    }

    private static string FormatExpected(ScenarioAssertion assertion)
    {
        var parts = new List<string>(4);
        if (assertion.EqualTo is not null)
        {
            parts.Add($"== {FormatNumber(assertion.EqualTo.Value)}");
        }

        if (assertion.Min is not null && assertion.Max is not null)
        {
            parts.Add($"{FormatNumber(assertion.Min.Value)}..{FormatNumber(assertion.Max.Value)}");
        }
        else if (assertion.Min is not null)
        {
            parts.Add($">= {FormatNumber(assertion.Min.Value)}");
        }
        else if (assertion.Max is not null)
        {
            parts.Add($"<= {FormatNumber(assertion.Max.Value)}");
        }

        if (assertion.StringEquals is not null)
        {
            parts.Add($"== \"{assertion.StringEquals}\"");
        }

        if (assertion.Contains is not null)
        {
            parts.Add($"contains \"{assertion.Contains}\"");
        }

        return parts.Count > 0 ? string.Join(" && ", parts) : "<none>";
    }

    private static string FormatNumber(double value) =>
        value.ToString("G15", CultureInfo.InvariantCulture);

    private static ScenarioAssertionResult BuildResult(
        bool passed,
        string metric,
        string? target,
        string expected,
        string actual,
        string? label)
    {
        var subject = string.IsNullOrWhiteSpace(target) ? metric : $"{metric}({target})";
        var prefix = passed ? "PASS" : "FAIL";
        var labelPart = string.IsNullOrWhiteSpace(label) ? string.Empty : $" [{label}]";
        var summary = $"{prefix} {subject}{labelPart}: expected {expected}, got {actual}";

        return new ScenarioAssertionResult(passed, metric, target, expected, actual, label, summary);
    }
}
