#!/usr/bin/env dotnet
#:property PublishAot=false
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property EnableSourceControlManagerQueries=false

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var subcoreBin = "src/Subcore.Cli/bin/Release/net10.0/subcore";
var mcpDll = "src/Subcore.Mcp/bin/Release/net10.0/subcore-mcp.dll";
var outputPath = "docs/reference.md";
var checkOnly = false;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--subcore-bin" when i + 1 < args.Length:
            subcoreBin = args[++i];
            break;
        case "--mcp-dll" when i + 1 < args.Length:
            mcpDll = args[++i];
            break;
        case "--output" when i + 1 < args.Length:
            outputPath = args[++i];
            break;
        case "--check":
            checkOnly = true;
            break;
        case "-h" or "--help":
            Console.WriteLine("Usage: dotnet run scripts/gen-reference-docs.cs -- [--subcore-bin <path>] [--mcp-dll <path>] [--output <path>] [--check]");
            return 0;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

var cliRoot = ReferenceDocs.ParseHelp(subcoreBin, []);
var (tools, prompts) = ReferenceDocs.QueryMcp(mcpDll);
var generated = ReferenceDocs.RenderMarkdown(cliRoot, tools, prompts);

if (checkOnly)
{
    if (!File.Exists(outputPath))
    {
        Console.Error.WriteLine($"ERROR: {outputPath} does not exist. Run `dotnet run scripts/gen-reference-docs.cs` to generate it.");
        return 1;
    }

    var existing = File.ReadAllText(outputPath, Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal);
    if (!string.Equals(existing, generated, StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"ERROR: {outputPath} is out of date. Run `dotnet run scripts/gen-reference-docs.cs` to regenerate.");
        return 1;
    }

    return 0;
}

var outDir = Path.GetDirectoryName(outputPath);
if (!string.IsNullOrEmpty(outDir))
    Directory.CreateDirectory(outDir);

File.WriteAllText(outputPath, generated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
Console.WriteLine($"Generated {outputPath} ({cliRoot.Subcommands.Count} CLI commands, {tools.Count} MCP tools, {prompts.Count} MCP prompts).");
return 0;

internal sealed record HelpEntry(string Name, string Description)
{
    public string Description { get; set; } = Description;
}

internal sealed record CliCommandDoc(
    IReadOnlyList<string> Path,
    string Usage,
    string Description,
    IReadOnlyList<HelpEntry> Arguments,
    IReadOnlyList<HelpEntry> Options,
    IReadOnlyList<CliCommandDoc> Subcommands);

internal static class ReferenceDocs
{
    private static readonly HashSet<string> GlobalOptions = new(StringComparer.Ordinal)
    {
        "-?, -h, --help",
        "--version",
        "--json",
        "--game-dir <folder>",
        "--mods-dir <folder>",
        "--projects-dir <folder>",
    };

    private static readonly Regex TwoPlusSpaces = new(@"\s{2,}", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static CliCommandDoc ParseHelp(string subcoreBin, IReadOnlyList<string> cmdPath, int depth = 0, int maxDepth = 2)
    {
        var psi = new ProcessStartInfo(subcoreBin)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var part in cmdPath)
            psi.ArgumentList.Add(part);
        psi.ArgumentList.Add("--help");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {subcoreBin}");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{subcoreBin} {string.Join(' ', cmdPath)} --help failed ({proc.ExitCode}): {stderr}");

        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? current = null;
        foreach (var line in stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length > 0 && !line.StartsWith(' ') && line.EndsWith(':'))
            {
                current = line[..^1];
                sections[current] = [];
            }
            else if (current is not null)
            {
                sections[current].Add(line);
            }
        }

        var description = CollapseWs(string.Join(' ', sections.GetValueOrDefault("Description", [])));
        var usage = CollapseWs(string.Join(' ', sections.GetValueOrDefault("Usage", [])));
        var arguments = ParseEntries(sections.GetValueOrDefault("Arguments", []));
        var options = ParseEntries(sections.GetValueOrDefault("Options", []));
        if (cmdPath.Count > 0)
            options = options.Where(o => !GlobalOptions.Contains(o.Name)).ToList();

        var subcommands = new List<CliCommandDoc>();
        if (depth < maxDepth)
        {
            foreach (var entry in ParseEntries(sections.GetValueOrDefault("Commands", [])))
            {
                var subName = entry.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                subcommands.Add(ParseHelp(subcoreBin, [.. cmdPath, subName], depth + 1, maxDepth));
            }
        }

        return new CliCommandDoc(cmdPath, usage, description, arguments, options, subcommands);
    }

    public static (List<JsonObject> Tools, List<JsonObject> Prompts) QueryMcp(string mcpDll)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"subcore-docgen-{Guid.NewGuid():N}");
        var runtimeDir = Path.Combine(tmpDir, "runtime");
        Directory.CreateDirectory(runtimeDir);

        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(mcpDll);
            psi.Environment.Clear();
            psi.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin";
            psi.Environment["HOME"] = tmpDir;
            psi.Environment["XDG_CONFIG_HOME"] = Path.Combine(tmpDir, "config");
            psi.Environment["XDG_CACHE_HOME"] = Path.Combine(tmpDir, "cache");
            psi.Environment["XDG_RUNTIME_DIR"] = runtimeDir;
            if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { } dotnetRoot)
                psi.Environment["DOTNET_ROOT"] = dotnetRoot;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet subcore-mcp");

            void Send(JsonObject payload)
            {
                proc.StandardInput.WriteLine(payload.ToJsonString());
                proc.StandardInput.Flush();
            }

            JsonObject Recv(int expectedId)
            {
                while (true)
                {
                    var line = proc.StandardOutput.ReadLine();
                    if (line is null)
                    {
                        var err = proc.StandardError.ReadToEnd();
                        throw new InvalidOperationException($"MCP server closed stdout unexpectedly. stderr: {err}");
                    }

                    if (JsonNode.Parse(line) is not JsonObject msg)
                        continue;

                    if (msg["id"] is JsonValue idVal && idVal.TryGetValue<int>(out var id) && id == expectedId)
                    {
                        if (msg["error"] is not null)
                            throw new InvalidOperationException($"MCP error for id={expectedId}: {msg["error"]}");
                        return msg;
                    }
                }
            }

            JsonObject toolsRes;
            JsonObject promptsRes;
            try
            {
                Send(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = 1,
                    ["method"] = "initialize",
                    ["params"] = new JsonObject
                    {
                        ["protocolVersion"] = "2024-11-05",
                        ["capabilities"] = new JsonObject(),
                        ["clientInfo"] = new JsonObject { ["name"] = "subcore-docgen", ["version"] = "1.0" },
                    },
                });
                Recv(1);
                Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });

                Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" });
                toolsRes = Recv(2);

                Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "prompts/list" });
                promptsRes = Recv(3);
            }
            finally
            {
                proc.StandardInput.Close();
                proc.WaitForExit(10_000);
            }

            var tools = toolsRes["result"]?["tools"]?.AsArray()
                .OfType<JsonObject>()
                .OrderBy(t => t["name"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal)
                .ToList() ?? [];

            var prompts = promptsRes["result"]?["prompts"]?.AsArray()
                .OfType<JsonObject>()
                .OrderBy(p => p["name"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal)
                .ToList() ?? [];

            return (tools, prompts);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    public static string RenderMarkdown(CliCommandDoc cliRoot, List<JsonObject> tools, List<JsonObject> prompts)
    {
        var lines = new List<string>
        {
            "<!-- Generated by scripts/gen-reference-docs.cs. Do not edit manually. -->",
            "",
            "# Subcore CLI & MCP Reference",
            "",
            "This reference is generated directly from the compiled `subcore` CLI (`--help`) and `subcore-mcp` server (`tools/list`, `prompts/list`).",
            "",
            "## Table of Contents",
            "",
            "- [CLI Commands](#cli-commands)",
            $"- [MCP Tools ({tools.Count})](#mcp-tools)",
            $"- [MCP Prompts ({prompts.Count})](#mcp-prompts)",
            "",
            "---",
            "",
            "## CLI Commands",
            "",
        };

        RenderCliCommand(cliRoot, 3, lines);

        lines.AddRange(["---", "", "## MCP Tools", ""]);

        foreach (var tool in tools)
        {
            var name = tool["name"]?.GetValue<string>() ?? string.Empty;
            var desc = CollapseWs(tool["description"]?.GetValue<string>() ?? string.Empty);
            var ann = tool["annotations"] as JsonObject;
            var ro = GetBool(ann, "readOnlyHint").ToString().ToLowerInvariant();
            var dest = GetBool(ann, "destructiveHint").ToString().ToLowerInvariant();
            var idem = GetBool(ann, "idempotentHint").ToString().ToLowerInvariant();

            lines.Add($"### `{name}`");
            lines.Add("");
            if (!string.IsNullOrEmpty(desc))
            {
                lines.Add(desc);
                lines.Add("");
            }
            lines.Add($"**Annotations:** `readOnlyHint={ro}`, `destructiveHint={dest}`, `idempotentHint={idem}`");
            lines.Add("");

            var schema = tool["inputSchema"] as JsonObject;
            var props = schema?["properties"] as JsonObject;
            var required = new HashSet<string>(
                schema?["required"]?.AsArray().Select(n => n?.GetValue<string>() ?? string.Empty) ?? [],
                StringComparer.Ordinal);

            if (props is { Count: > 0 })
            {
                lines.Add("| Parameter | Type | Required | Default | Description |");
                lines.Add("| --- | --- | --- | --- | --- |");
                foreach (var (pname, pnode) in props)
                {
                    var pschema = pnode as JsonObject;
                    var ptype = FormatSchemaType(pschema);
                    var preq = required.Contains(pname) ? "yes" : "no";
                    var pdefault = pschema is not null && pschema.ContainsKey("default")
                        ? $"`{FormatDefault(pschema["default"])}`"
                        : "-";
                    var pdesc = MdCell(pschema?["description"]?.GetValue<string>() ?? string.Empty);
                    lines.Add($"| `{pname}` | `{ptype}` | {preq} | {pdefault} | {pdesc} |");
                }
                lines.Add("");
            }
            else
            {
                lines.Add("_No parameters._");
                lines.Add("");
            }
        }

        lines.AddRange(["---", "", "## MCP Prompts", ""]);

        foreach (var prompt in prompts)
        {
            var name = prompt["name"]?.GetValue<string>() ?? string.Empty;
            var desc = CollapseWs(prompt["description"]?.GetValue<string>() ?? string.Empty);
            var promptArgs = prompt["arguments"]?.AsArray().OfType<JsonObject>().ToList() ?? [];

            lines.Add($"### `{name}`");
            lines.Add("");
            if (!string.IsNullOrEmpty(desc))
            {
                lines.Add(desc);
                lines.Add("");
            }
            if (promptArgs.Count > 0)
            {
                lines.Add("| Argument | Required | Description |");
                lines.Add("| --- | --- | --- |");
                foreach (var arg in promptArgs)
                {
                    var aname = arg["name"]?.GetValue<string>() ?? string.Empty;
                    var areq = GetBool(arg, "required") ? "yes" : "no";
                    var adesc = MdCell(arg["description"]?.GetValue<string>() ?? string.Empty);
                    lines.Add($"| `{aname}` | {areq} | {adesc} |");
                }
                lines.Add("");
            }
            else
            {
                lines.Add("_No arguments._");
                lines.Add("");
            }
        }

        return string.Join('\n', lines).TrimEnd() + "\n";
    }

    private static void RenderCliCommand(CliCommandDoc cmd, int headingLevel, List<string> lines)
    {
        var title = cmd.Path.Count == 0 ? "subcore" : "subcore " + string.Join(' ', cmd.Path);
        lines.Add($"{new string('#', headingLevel)} `{title}`");
        lines.Add("");
        if (!string.IsNullOrEmpty(cmd.Description))
        {
            lines.Add(cmd.Description);
            lines.Add("");
        }
        if (!string.IsNullOrEmpty(cmd.Usage))
        {
            lines.Add($"**Usage:** `{cmd.Usage}`");
            lines.Add("");
        }

        if (cmd.Arguments.Count > 0)
        {
            lines.Add("| Argument | Description |");
            lines.Add("| --- | --- |");
            foreach (var arg in cmd.Arguments)
                lines.Add($"| `{MdCell(arg.Name)}` | {MdCell(arg.Description)} |");
            lines.Add("");
        }

        if (cmd.Options.Count > 0)
        {
            var label = cmd.Path.Count == 0 ? "Global Options" : "Options";
            lines.Add($"**{label}:**");
            lines.Add("");
            lines.Add("| Option | Description |");
            lines.Add("| --- | --- |");
            foreach (var opt in cmd.Options)
                lines.Add($"| `{MdCell(opt.Name)}` | {MdCell(opt.Description)} |");
            lines.Add("");
        }

        foreach (var sub in cmd.Subcommands)
            RenderCliCommand(sub, Math.Min(headingLevel + 1, 5), lines);
    }

    private static List<HelpEntry> ParseEntries(List<string> lines)
    {
        var entries = new List<HelpEntry>();
        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            if (raw.StartsWith("  ", StringComparison.Ordinal) && raw.Length > 2 && raw[2] != ' ')
            {
                var parts = TwoPlusSpaces.Split(raw[2..].Trim(), 2);
                var name = parts[0];
                var desc = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                entries.Add(new HelpEntry(name, desc));
            }
            else if (raw.StartsWith("   ", StringComparison.Ordinal) && entries.Count > 0)
            {
                var cont = raw.Trim();
                entries[^1].Description = string.IsNullOrEmpty(entries[^1].Description)
                    ? cont
                    : $"{entries[^1].Description} {cont}";
            }
        }

        return entries;
    }

    private static string CollapseWs(string text) => Whitespace.Replace(text, " ").Trim();

    private static string MdCell(string text) => CollapseWs(text).Replace("|", "\\|", StringComparison.Ordinal);

    private static bool GetBool(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static string FormatSchemaType(JsonObject? prop)
    {
        var raw = prop?["type"];
        if (raw is JsonArray arr)
            return string.Join(" | ", arr.Select(x => x?.ToString() ?? string.Empty));
        return raw?.ToString() ?? "any";
    }

    private static string FormatDefault(JsonNode? node) => node is null ? "null" : node.ToJsonString();
}
