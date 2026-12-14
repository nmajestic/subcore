using Microsoft.Extensions.Hosting;
using Subcore.Core.Patching;
using Subcore.Mcp;

if (args.Length == 1 && args[0] == TranspilerDryRunWorker.InternalFlag)
{
    Environment.ExitCode = TranspilerDryRunWorker.RunFromStdin();
    return;
}

await SubcoreServer.CreateBuilder(args).Build().RunAsync();
