using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Subcore.Mcp.Prompts;

[McpServerPromptType]
public sealed class SubcorePrompts
{
    [McpServerPrompt(Name = "test")]
    [Description("Deploy and launch the current RimWorld 1.7 mod and report its errors.")]
    public string Test(
        [Description("Optional mod folder path.")] string? mod = null,
        [Description("Optional test profile name.")] string? profile = null,
        [Description("Stop at main menu instead of loading a map.")] bool no_map = false)
    {
        var args = new List<string> { "action=\"deploy\"", "launch=true" };
        if (!string.IsNullOrWhiteSpace(mod))
            args.Add($"mod=\"{mod}\"");
        if (!string.IsNullOrWhiteSpace(profile))
            args.Add($"profile=\"{profile}\"");
        if (no_map)
            args.Add("no_map=true");

        return $"""
            Run the mod test loop:
            1. Call `subcore_dev({string.Join(", ", args)})`.
            2. If an `op_id` is returned, poll `subcore_status(op_id=..., wait_seconds=15)` until complete.
            3. Read the compact `log` summary first (or call `subcore_log`). Only call `subcore_log(entry_id=N)` for entries needing full stack traces.
            4. Report build/deploy status, load time, and tested-mod errors/warnings concisely.
            """;
    }
}
