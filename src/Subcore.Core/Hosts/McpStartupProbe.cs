using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Core.Hosts;

public sealed record McpProbeResult(bool Ok, int ToolCount, string Detail);

public static class McpStartupProbe
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static string InitializeRequest { get; } = JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id = 1,
        method = "initialize",
        @params = new
        {
            protocolVersion = "2025-03-26",
            capabilities = new { },
            clientInfo = new
            {
                name = "subcore-doctor",
                version = SubcoreVersion.Current,
            },
        },
    });

    private const string InitializedNotification =
        """{"jsonrpc":"2.0","method":"notifications/initialized"}""";

    private const string ToolsListRequest =
        """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""";

    public static McpProbeResult Probe(McpServerCommand command, TimeSpan? timeout = null)
    {
        var effectiveTimeout = timeout ?? DefaultTimeout;
        var startInfo = new ProcessStartInfo(command.Command)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in command.Args)
            startInfo.ArgumentList.Add(arg);

        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
                return new McpProbeResult(false, 0, $"Failed to start {command.Command}");

            var stderrTask = process.StandardError.ReadToEndAsync();

            process.StandardInput.WriteLine(InitializeRequest);
            process.StandardInput.WriteLine(InitializedNotification);
            process.StandardInput.WriteLine(ToolsListRequest);
            process.StandardInput.Flush();

            using var cts = new CancellationTokenSource(effectiveTimeout);
            return ReadToolsListResponseAsync(process, stderrTask, effectiveTimeout, cts.Token).GetAwaiter().GetResult();
        }
        catch (Win32Exception ex)
        {
            return new McpProbeResult(false, 0, ex.Message);
        }
        catch (IOException ex)
        {
            return new McpProbeResult(false, 0, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return new McpProbeResult(false, 0, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return new McpProbeResult(false, 0, $"MCP server timed out after {effectiveTimeout.TotalSeconds:0.#}s");
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }

                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }

                process.Dispose();
            }
        }
    }

    private static async Task<McpProbeResult> ReadToolsListResponseAsync(
        Process process,
        Task<string> stderrTask,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new McpProbeResult(false, 0, $"MCP server timed out after {timeout.TotalSeconds:0.#}s");
            }

            if (line is null)
            {
                var stderr = await WaitStderrAsync(stderrTask).ConfigureAwait(false);
                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? "MCP server exited before responding to tools/list"
                    : $"MCP server exited before responding to tools/list: {FirstLine(stderr)}";
                return new McpProbeResult(false, 0, detail);
            }

            if (string.IsNullOrWhiteSpace(line))
                continue;

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                return new McpProbeResult(false, 0, "MCP server wrote non-JSON output to stdout");
            }

            if (node is not JsonObject obj)
                continue;

            if (!TryGetId(obj["id"], out var id) || id != 2)
                continue;

            if (obj["error"] is { } errorNode)
            {
                var message = errorNode["message"]?.GetValue<string>() ?? errorNode.ToJsonString();
                return new McpProbeResult(false, 0, $"MCP tools/list error: {message}");
            }

            if (obj["result"]?["tools"] is JsonArray tools && tools.Count >= 1)
                return new McpProbeResult(true, tools.Count, $"MCP server started ({tools.Count} tools)");

            return new McpProbeResult(false, 0, "MCP server returned no tools");
        }
    }

    private static bool TryGetId(JsonNode? idNode, out int id)
    {
        id = 0;
        return idNode is JsonValue val && val.TryGetValue(out id);
    }

    private static async Task<string> WaitStderrAsync(Task<string> stderrTask)
    {
        try
        {
            var completed = await Task.WhenAny(stderrTask, Task.Delay(TimeSpan.FromMilliseconds(200))).ConfigureAwait(false);
            return completed == stderrTask ? await stderrTask.ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return line ?? text.Trim();
    }
}
