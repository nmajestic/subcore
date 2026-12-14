using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Subcore.Core;
using Subcore.Core.Configuration;

namespace Subcore.Mcp;

public static class SubcoreServer
{
    public const string Instructions =
        "Subcore RimWorld 1.7 modding tools. Use subcore_status to inspect version, paths, and running test games.";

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
            .WithToolsFromAssembly(typeof(SubcoreServer).Assembly);

        return builder;
    }
}
