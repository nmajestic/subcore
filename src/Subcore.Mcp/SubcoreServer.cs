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
        - Build, test, deploy, launch, or diagnose mod errors: use the `loop` skill (`subcore_dev`, `subcore_status`, `subcore_log`).
        - Explore RimWorld C# code (how the game decides X, callers, refs, overrides, subtypes, source): use the `source` skill (`subcore_src`).
        - Create, inspect, or validate XML defs: use `defs` (`subcore_def`). Modify existing defs via XPath patches: use `patches` (`subcore_verify`).
        - Write, check, conflict-scan, or inspect IL for Harmony 3.0 patches: use `harmony` (`subcore_harmony`).
        - Quick deploy + launch + error report: `/test` command or `test` prompt.
        - Inspect or update paths and profiles: `subcore_config` or `subcore_status`.
        Rules: Read `subcore_log` summary first; pass `entry_id` only when needed. Use `subcore_src` outline/queries instead of reading decompiled files. Poll long ops with `subcore_status(op_id, wait_seconds=15)`.
        """;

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
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(env.CacheHome, "subcore", "mcp.log")));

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
                options.ServerInstructions = Instructions;
            })
            .WithStdioServerTransport()
            .WithToolsFromAssembly(typeof(SubcoreServer).Assembly)
            .WithPromptsFromAssembly(typeof(SubcoreServer).Assembly);

        return builder;
    }
}
