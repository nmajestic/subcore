using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Launch;

namespace Subcore.Mcp;

public static class SubcoreServer
{
    public const string Instructions = """
        Subcore RimWorld 1.7 modding tools.
        Routing:
        - Build/test/deploy/launch/logs: `loop` (`subcore_dev`, `subcore_status`, `subcore_log`).
        - RimWorld C# code/refs/callers: `source` (`subcore_src`).
        - XML defs: `defs` (`subcore_def`). XPath `patches`/lint/docs check: `subcore_verify`.
        - Harmony 3.0 IL/patches/conflicts: `harmony` (`subcore_harmony`; `runtime=true` for live).
        - Live game state/actions/XML reload/PNG capture: `live` (`subcore_link_read`, `subcore_link_act`, `subcore_capture`).
        - Deterministic scenarios: `scenario` (`subcore_scenario`).
        - Build diffs & update impact: `migrate` (`subcore_diff`).
        - Scaffold/adopt/docs/agents/publish: `subcore_project`.
        - Paths & profiles: `subcore_config` or `subcore_status`.
        Prompts: `test`, `scenario`, `new`, `adopt`, `docs`, `migrate`, `publish`, `tutorial`.
        Rules: Read `subcore_log` summary first; pass `entry_id` only when needed. Use `subcore_src` queries instead of reading decompiled files. Poll long ops with `subcore_status(op_id, wait_seconds=15)`.
        """;

    // The server instructions reach every MCP host, including those with no Subcore rules file.
    internal static string InstructionsFor(HostEnvironment host)
    {
        ParallelConfig? parallel;
        try
        {
            parallel = SubcoreConfig.Load(SubcoreConfig.FilePath(host)).Models?.Parallel;
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return Instructions;
        }

        var resolved = ParallelWork.Resolve(parallel);
        return resolved.Enabled ? Instructions + "\n" + ParallelWork.Summary(resolved) : Instructions;
    }

    public static HostApplicationBuilder CreateBuilder(string[] args, HostEnvironment? host = null)
    {
        var env = host ?? HostEnvironment.Current;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            DisableDefaults = true,
        });

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(env.SubcoreCacheDir, "mcp.log")));

        builder.Services.AddSingleton(env);
        builder.Services.AddSingleton<RuntimeSessionStore>();
        builder.Services.AddSingleton<ISourceIndexProvider>(sp => new IndexManager(sp.GetRequiredService<HostEnvironment>()));
        builder.Services.AddSingleton<IDefDatabaseProvider>(sp => new DefDatabaseManager(sp.GetRequiredService<HostEnvironment>()));
        builder.Services.AddSingleton<IPatchApplicator, PatchEngine>();
        builder.Services.AddSingleton<BackgroundOperations>();
        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "subcore",
                    Version = SubcoreVersion.Current,
                };
                options.ServerInstructions = InstructionsFor(env);
            })
            .WithStdioServerTransport()
            .WithToolsFromAssembly(typeof(SubcoreServer).Assembly)
            .WithPromptsFromAssembly(typeof(SubcoreServer).Assembly);

        return builder;
    }
}
