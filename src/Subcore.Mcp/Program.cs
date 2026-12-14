using Microsoft.Extensions.Hosting;
using Subcore.Mcp;

await SubcoreServer.CreateBuilder(args).Build().RunAsync();
