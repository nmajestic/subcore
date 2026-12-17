using System.Net.Sockets;
using System.Text.RegularExpressions;
using Subcore.Core;

namespace Subcore.Mcp;

public static partial class McpErrors
{
    private static readonly HashSet<string> LoopActions =
    [
        "build", "test", "format", "check", "deploy", "launch", "stop", "modlist", "log",
    ];

    private static readonly HashSet<string> SourceActions =
    [
        "find", "type", "callers", "callees", "refs", "overrides", "subtypes", "source", "src", "index",
    ];

    private static readonly HashSet<string> DefsActions =
    [
        "def", "find_def", "show", "fields", "usage", "check_def",
    ];

    private static readonly HashSet<string> PatchActions =
    [
        "patch", "patch_test", "verify",
    ];

    private static readonly HashSet<string> HarmonyActions =
    [
        "harmony", "il", "patch_new", "patch_check", "conflicts", "transpile_match",
    ];

    public static bool IsExpected(Exception e) =>
        e is SubcoreException or IOException or UnauthorizedAccessException or ArgumentException or SocketException or TimeoutException;

    public static string OneLine(string message)
    {
        var joined = string.Join(
            ' ',
            message
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => line.Length > 0));
        return WhitespaceRegex().Replace(joined, " ").Trim();
    }

    public static string Fail(string action, Exception exception, string? skill = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return FailCore(action, exception.Message, skill, isModNotDeployed: exception is ModNotDeployedException);
    }

    public static string Fail(string action, string message, string? skill = null) =>
        FailCore(action, message, skill, isModNotDeployed: false);

    private static string FailCore(string action, string message, string? skill, bool isModNotDeployed)
    {
        var effectiveSkill = skill ?? (DefsActions.Contains(action) ? "defs"
            : PatchActions.Contains(action) ? "patches"
            : HarmonyActions.Contains(action) ? "harmony"
            : SourceActions.Contains(action) ? "source"
            : LoopActions.Contains(action) ? "loop"
            : null);
        var error = OneLine(message);

        if ((isModNotDeployed
                || error.Contains("Run `subcore deploy", StringComparison.OrdinalIgnoreCase))
            && !error.Contains("subcore_dev", StringComparison.OrdinalIgnoreCase))
        {
            error += " Try subcore_dev(action='deploy') first.";
        }

        if (error.Contains("already running", StringComparison.OrdinalIgnoreCase)
            && !error.Contains("subcore_dev", StringComparison.OrdinalIgnoreCase))
        {
            error += " Stop it with subcore_dev(action='stop') or pass restart=true.";
        }

        return McpJson.Serialize(new
        {
            Ok = false,
            Action = action,
            Error = error,
            Hint = effectiveSkill is null ? null : $"See the `{effectiveSkill}` skill.",
        });
    }

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex WhitespaceRegex();
}
