using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ModelContextProtocol.Server;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Hosts;
using Subcore.Core.Index;
using Subcore.Core.Scenarios;
using Subcore.Mcp;
using Subcore.Mcp.Prompts;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

public sealed partial class ContentSchemaContractTests
{
    private sealed record ToolSchema(
        string Name,
        Type ToolType,
        MethodInfo Method,
        HashSet<string> Parameters,
        HashSet<string> ValidActions,
        HashSet<string> DescribedActions);

    [Test]
    public void Tool_action_sources_of_truth_match_parameter_descriptions()
    {
        var tools = LoadToolSchemas();

        Assert.That(tools, Is.Not.Empty);

        using (Assert.EnterMultipleScope())
        {
            foreach (var tool in tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (tool.Parameters.Contains("action"))
                {
                    Assert.That(
                        tool.ValidActions,
                        Is.Not.Empty,
                        $"Tool '{tool.Name}' ({tool.ToolType.Name}) declares an 'action' parameter but no valid actions were extracted.");
                    Assert.That(
                        tool.ValidActions,
                        Is.EquivalentTo(tool.DescribedActions),
                        $"Tool '{tool.Name}' ({tool.ToolType.Name}) source-of-truth actions do not match [Description] on 'action'.");
                }
                else
                {
                    Assert.That(tool.ValidActions, Is.Empty, $"Tool '{tool.Name}' has no 'action' parameter.");
                }
            }
        }
    }

    [Test]
    public void Embedded_content_and_prompts_have_valid_mcp_tool_calls()
    {
        var tools = LoadToolSchemas();
        var violations = new List<string>();
        var totalCallsChecked = 0;

        var contentDocs = LoadEmbeddedContentDocuments();
        Assert.That(contentDocs, Is.Not.Empty);

        foreach (var (displayPath, content) in contentDocs)
            totalCallsChecked += ValidateToolReferences(displayPath, content, tools, isCSharpSource: false, violations);

        var promptsRelPath = "src/Subcore.Mcp/Prompts/SubcorePrompts.cs";
        var promptsContent = File.ReadAllText(Path.Combine(Repo.Root, promptsRelPath));
        totalCallsChecked += ValidateToolReferences(promptsRelPath, promptsContent, tools, isCSharpSource: true, violations);

        foreach (var (promptLabel, rendered) in RenderAllPrompts())
            totalCallsChecked += ValidateToolReferences(promptLabel, rendered, tools, isCSharpSource: false, violations);

        totalCallsChecked += ValidateToolReferences(
            "src/Subcore.Mcp/SubcoreServer.cs (Instructions)",
            SubcoreServer.Instructions,
            tools,
            isCSharpSource: false,
            violations);

        Assert.That(totalCallsChecked, Is.GreaterThan(150), "Expected to validate all shipped subcore_* calls.");
        Assert.That(violations, Is.Empty, "Invalid MCP tool calls found:\n" + string.Join("\n", violations));
    }

    [Test]
    public async Task Tool_error_skill_hints_and_content_skill_refs_reference_shipped_skills()
    {
        var shippedSkills = LoadShippedSkillNames();
        Assert.That(shippedSkills, Is.Not.Empty);

        var violations = new List<string>();

        // 1. Check all skill references in embedded content (`<name>` skill / skills).
        foreach (var (displayPath, content) in LoadEmbeddedContentDocuments())
            ValidateContentSkillReferences(displayPath, content, shippedSkills, violations);

        // 2. Check all skill hints in src/Subcore.Mcp/**/*.cs via Roslyn syntax inspection.
        var mcpDir = Path.Combine(Repo.Root, "src", "Subcore.Mcp");
        foreach (var csFile in Directory.EnumerateFiles(mcpDir, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var relPath = ToForwardSlash(Path.GetRelativePath(Repo.Root, csFile));
            var source = await File.ReadAllTextAsync(csFile);
            ValidateMcpSourceSkillHints(relPath, source, shippedSkills, violations);
        }

        // 3. Dynamically verify VerifyTool error responses never emit an unshipped skill hint.
        var temp = Directory.CreateTempSubdirectory("subcore-contract-verify-").FullName;
        try
        {
            var host = new HostEnvironment(temp, _ => null);
            var verifyTool = new VerifyTool(host, new IndexManager(host), new DefDatabaseManager(host), new PatchEngine());
            var missingMod = Path.Combine(temp, "does-not-exist");

            foreach (var action in new[] { "preflight", "patch_test", "lint", "compat", "docs_check", "not_a_real_action" })
            {
                var json = await verifyTool.Verify(action, mod: missingMod);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("hint", out var hintEl) && hintEl.ValueKind == JsonValueKind.String)
                {
                    var hint = hintEl.GetString() ?? string.Empty;
                    foreach (Match m in SeeSkillHintRegex().Matches(hint))
                    {
                        var skillName = m.Groups[1].Value;
                        if (!shippedSkills.Contains(skillName))
                            violations.Add($"src/Subcore.Mcp/Tools/VerifyTool.cs (runtime action='{action}'): unknown skill hint '{skillName}' in \"{hint}\"");
                    }
                }
            }
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }

        Assert.That(violations, Is.Empty, "Invalid skill hints/references found:\n" + string.Join("\n", violations));
    }

    [Test]
    public void Scenario_step_names_and_examples_match_ScenarioParser()
    {
        var supportedSteps = LoadScenarioParserStepTypes();
        Assert.That(supportedSteps, Is.Not.Empty);

        // Confirm every reflected step type is actually accepted by ScenarioParser.Parse.
        foreach (var step in supportedSteps)
        {
            var yaml = $"name: check\nrun_ticks: 1\nsetup:\n  - type: {step}\n";
            Assert.DoesNotThrow(() => ScenarioParser.Parse(yaml), $"ScenarioParser rejected reflected step '{step}'.");
        }

        var violations = new List<string>();
        var yamlExamplesValidated = 0;

        foreach (var (displayPath, content) in LoadEmbeddedContentDocuments())
        {
            yamlExamplesValidated += ValidateScenarioStepsAndExamples(displayPath, content, supportedSteps, violations);
        }

        Assert.That(yamlExamplesValidated, Is.GreaterThanOrEqualTo(3), "Expected to parse scenario YAML examples in references.");
        Assert.That(violations, Is.Empty, "Invalid scenario steps/examples found:\n" + string.Join("\n", violations));
    }

    [Test]
    public void Contract_validators_report_file_line_and_bad_token()
    {
        var tools = LoadToolSchemas();
        var shippedSkills = LoadShippedSkillNames();
        var supportedSteps = LoadScenarioParserStepTypes();

        var badMarkdown = """
            line 1 ok
            Use `subcore_bogus(action="x")` here.
            Use `subcore_def(action="schema", target="JobDef")`.
            Use `subcore_src(action="find" | "search", target="Foo")`.
            Use `subcore_harmony(action="il", target="A.B", search="foo")`.
            Use `subcore_link_act` (`reload_xml` or `reload_cs`).
            See the `nonexistent` skill.
            Run a `save_reload` step in `subcore_scenario`.
            """;

        var toolViolations = new List<string>();
        ValidateToolReferences("sample/broken.md", badMarkdown, tools, isCSharpSource: false, toolViolations);

        var skillViolations = new List<string>();
        ValidateContentSkillReferences("sample/broken.md", badMarkdown, shippedSkills, skillViolations);

        var scenarioViolations = new List<string>();
        ValidateScenarioStepsAndExamples("sample/broken.md", badMarkdown, supportedSteps, scenarioViolations);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(toolViolations, Has.Some.Contains("sample/broken.md:2:").And.Contain("subcore_bogus"));
            Assert.That(toolViolations, Has.Some.Contains("sample/broken.md:3:").And.Contain("schema"));
            Assert.That(toolViolations, Has.Some.Contains("sample/broken.md:4:").And.Contain("search"));
            Assert.That(toolViolations, Has.Some.Contains("sample/broken.md:5:").And.Contain("search"));
            Assert.That(toolViolations, Has.Some.Contains("sample/broken.md:6:").And.Contain("reload_cs"));
            Assert.That(skillViolations, Has.Some.Contains("sample/broken.md:7:").And.Contain("nonexistent"));
            Assert.That(scenarioViolations, Has.Some.Contains("sample/broken.md:8:").And.Contain("save_reload"));
        }
    }

    private static Dictionary<string, ToolSchema> LoadToolSchemas()
    {
        var result = new Dictionary<string, ToolSchema>(StringComparer.Ordinal);
        var mcpAssembly = typeof(SubcoreServer).Assembly;

        foreach (var type in mcpAssembly.GetTypes())
        {
            if (type.GetCustomAttribute<McpServerToolTypeAttribute>() is null)
                continue;

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attr is null)
                    continue;

                var toolName = attr.Name ?? throw new InvalidOperationException($"Tool method {type.Name}.{method.Name} has no Name.");
                var parameters = new HashSet<string>(StringComparer.Ordinal);
                var describedActions = new HashSet<string>(StringComparer.Ordinal);

                foreach (var param in method.GetParameters())
                {
                    if (param.ParameterType == typeof(McpServer) || param.ParameterType == typeof(CancellationToken))
                        continue;

                    if (param.Name is not null)
                        parameters.Add(param.Name);

                    if (string.Equals(param.Name, "action", StringComparison.Ordinal))
                    {
                        var desc = param.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
                        if (!string.IsNullOrWhiteSpace(desc))
                        {
                            foreach (var part in desc.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                                describedActions.Add(part);
                        }
                    }
                }

                var validActions = parameters.Contains("action")
                    ? ExtractValidActionsFromSourceOfTruth(type, method)
                    : new HashSet<string>(StringComparer.Ordinal);

                result[toolName] = new ToolSchema(toolName, type, method, parameters, validActions, describedActions);
            }
        }

        return result;
    }

    private static HashSet<string> ExtractValidActionsFromSourceOfTruth(Type toolType, MethodInfo method)
    {
        // 1. Prefer the tool's own static ValidActions collection if present.
        var validActionsField = toolType.GetField("ValidActions", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (validActionsField?.GetValue(null) is IEnumerable<string> staticActions)
            return new HashSet<string>(staticActions, StringComparer.Ordinal);

        // 2. Otherwise inspect the tool's own C# source file for SourceQueryActions.All, action switch, or action pattern guard.
        var toolSourcePath = Path.Combine(Repo.Root, "src", "Subcore.Mcp", "Tools", $"{toolType.Name}.cs");
        if (!File.Exists(toolSourcePath))
            throw new FileNotFoundException($"Could not locate tool source file for {toolType.Name}.", toolSourcePath);

        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(toolSourcePath));
        var root = tree.GetRoot();
        var methodSyntax = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(m.Identifier.ValueText, method.Name, StringComparison.Ordinal));

        if (methodSyntax.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Any(ma => string.Equals(ma.ToString(), "SourceQueryActions.All", StringComparison.Ordinal)))
        {
            return new HashSet<string>(SourceQueryActions.All, StringComparer.Ordinal);
        }

        var actions = new HashSet<string>(StringComparer.Ordinal);

        // Look for `normalized is not ("a" or "b" ...)` guard.
        foreach (var isPattern in methodSyntax.DescendantNodes().OfType<IsPatternExpressionSyntax>())
        {
            var exprText = isPattern.Expression.ToString();
            if (exprText is not ("normalized" or "act" or "action"))
                continue;

            if (isPattern.Pattern is not UnaryPatternSyntax { RawKind: (int)SyntaxKind.NotPattern })
                continue;

            foreach (var constant in isPattern.Pattern.DescendantNodesAndSelf().OfType<ConstantPatternSyntax>())
            {
                if (constant.Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
                    actions.Add(lit.Token.ValueText);
            }
        }

        if (actions.Count > 0)
            return actions;

        // Look for `act switch { "a" => ..., "b" => ..., _ => ... }` dispatch.
        foreach (var sw in methodSyntax.DescendantNodes().OfType<SwitchExpressionSyntax>())
        {
            var governing = sw.GoverningExpression.ToString();
            if (governing is not ("normalized" or "act" or "action"))
                continue;

            foreach (var arm in sw.Arms)
            {
                foreach (var constant in arm.Pattern.DescendantNodesAndSelf().OfType<ConstantPatternSyntax>())
                {
                    if (constant.Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
                        actions.Add(lit.Token.ValueText);
                }
            }

            if (actions.Count > 0)
                return actions;
        }

        throw new InvalidOperationException($"Could not extract valid actions from source of truth in {toolType.Name}.{method.Name}.");
    }

    private static IReadOnlyList<(string DisplayPath, string Content)> LoadEmbeddedContentDocuments()
    {
        var contentRoot = Path.Combine(Repo.Root, "src", "Subcore.Core", "Hosts", "Content");
        var diskFiles = Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        var coreAssembly = typeof(PluginBundle).Assembly;
        var embeddedResources = coreAssembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Subcore.Plugin.", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var docs = new List<(string DisplayPath, string Content)>();
        var coveredResources = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in diskFiles)
        {
            var relFromContent = ToForwardSlash(Path.GetRelativePath(contentRoot, file));
            var expectedResourceName = "Subcore.Plugin." + relFromContent.Replace('/', '.');
            Assert.That(
                embeddedResources,
                Does.Contain(expectedResourceName),
                $"Content file '{relFromContent}' is not embedded as '{expectedResourceName}'.");

            var diskText = File.ReadAllText(file, Encoding.UTF8);
            using var stream = coreAssembly.GetManifestResourceStream(expectedResourceName)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var embeddedText = reader.ReadToEnd();
            Assert.That(
                embeddedText,
                Is.EqualTo(diskText),
                $"Embedded resource '{expectedResourceName}' differs from disk file '{relFromContent}'.");

            coveredResources.Add(expectedResourceName);
            docs.Add((ToForwardSlash(Path.GetRelativePath(Repo.Root, file)), embeddedText));
        }

        var uncovered = embeddedResources.Except(coveredResources, StringComparer.Ordinal).ToList();
        Assert.That(uncovered, Is.Empty, $"Uncovered embedded resources: {string.Join(", ", uncovered)}");

        return docs;
    }

    private static IReadOnlyList<(string Label, string Content)> RenderAllPrompts()
    {
        var prompts = new SubcorePrompts();
        var results = new List<(string Label, string Content)>
        {
            ("SubcorePrompts.Test(default)", prompts.Test()),
            ("SubcorePrompts.Test(all)", prompts.Test(mod: "MyMod", profile: "dev", no_map: true)),
            ("SubcorePrompts.Scenario(default)", prompts.Scenario(file: "Scenarios/smoke.yaml")),
            ("SubcorePrompts.Scenario(all)", prompts.Scenario(file: "Scenarios/smoke.yaml", mod: "MyMod", running: true)),
            ("SubcorePrompts.New(default)", prompts.New(name: "TestMod")),
            ("SubcorePrompts.New(all)", prompts.New(name: "TestMod", template: "harmony", author: "Author", package_id: "author.testmod")),
            ("SubcorePrompts.Adopt(dry_run=true)", prompts.Adopt(mod: "MyMod", dry_run: true)),
            ("SubcorePrompts.Adopt(dry_run=false)", prompts.Adopt(mod: "MyMod", dry_run: false)),
            ("SubcorePrompts.Docs(check_only=true)", prompts.Docs(mod: "MyMod", site: "/site", check_only: true)),
            ("SubcorePrompts.Docs(check_only=false)", prompts.Docs(mod: "MyMod", site: "/site", check_only: false)),
            ("SubcorePrompts.Migrate(all)", prompts.Migrate(from_build: "1.7.1", to_build: "1.7.2", mod: "MyMod")),
            ("SubcorePrompts.Publish(dry_run=true)", prompts.Publish(mod: "MyMod", bump: "patch", dry_run: true)),
            ("SubcorePrompts.Publish(dry_run=false)", prompts.Publish(mod: "MyMod", bump: "minor", dry_run: false)),
            ("SubcorePrompts.Tutorial(default)", prompts.Tutorial()),
        };

        // Ensure every [McpServerPrompt] method on SubcorePrompts is represented above.
        var promptMethods = typeof(SubcorePrompts)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<McpServerPromptAttribute>() is not null)
            .Select(m => m.Name)
            .ToList();

        foreach (var methodName in promptMethods)
        {
            Assert.That(
                results.Any(r => r.Label.StartsWith($"SubcorePrompts.{methodName}(", StringComparison.Ordinal)),
                Is.True,
                $"SubcorePrompts.{methodName} is missing from RenderAllPrompts().");
        }

        return results;
    }

    private static int ValidateToolReferences(
        string displayPath,
        string content,
        Dictionary<string, ToolSchema> tools,
        bool isCSharpSource,
        List<string> violations)
    {
        var callsChecked = 0;
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var line = lines[i];

            // 1. Every `subcore_*` identifier must be a registered tool name.
            foreach (Match m in SubcoreIdentifierRegex().Matches(line))
            {
                var toolName = m.Groups[1].Value;
                if (!tools.ContainsKey(toolName))
                    violations.Add($"{displayPath}:{lineNumber}: unknown MCP tool '{toolName}'");
            }

            // 2. Every function-style `subcore_*(...)` call.
            var scanLine = isCSharpSource
                ? line.Replace("\\\"", "\"", StringComparison.Ordinal)
                : line;
            foreach (var (toolName, rawArgs) in ExtractToolCalls(scanLine))
            {
                callsChecked++;
                if (!tools.TryGetValue(toolName, out var schema))
                {
                    // Unknown tool name already recorded above.
                    continue;
                }

                ValidateCallArguments(displayPath, lineNumber, schema, rawArgs, isCSharpSource, violations);
            }

            // 3. Parenthesized prose action lists right after a backticked tool name:
            //    e.g. `subcore_link_act` (`reload_xml` or `reload_csharp`).
            if (!isCSharpSource)
            {
                foreach (Match m in BacktickedToolParenRegex().Matches(line))
                {
                    var toolName = m.Groups[1].Value;
                    var inside = m.Groups[2].Value.Trim();
                    if (!tools.TryGetValue(toolName, out var schema) || !schema.Parameters.Contains("action"))
                        continue;

                    if (!IsActionOnlyList(inside, out var tokens))
                        continue;

                    foreach (var token in tokens)
                    {
                        if (!schema.ValidActions.Contains(token))
                        {
                            violations.Add(
                                $"{displayPath}:{lineNumber}: unknown action '{token}' for tool '{toolName}' " +
                                $"(valid: {string.Join(", ", schema.ValidActions.OrderBy(a => a, StringComparer.Ordinal))})");
                        }
                    }
                }
            }
        }

        return callsChecked;
    }

    private static IEnumerable<(string ToolName, string RawArgs)> ExtractToolCalls(string line)
    {
        foreach (Match m in ToolCallStartRegex().Matches(line))
        {
            var toolName = m.Groups[1].Value;
            var start = m.Index + m.Length;
            var depth = 1;
            var pos = start;
            char? quote = null;

            while (pos < line.Length && depth > 0)
            {
                var ch = line[pos];
                if (quote is not null)
                {
                    if (ch == '\\' && pos + 1 < line.Length)
                    {
                        pos += 2;
                        continue;
                    }

                    if (ch == quote.Value)
                        quote = null;
                }
                else
                {
                    if (ch is '"' or '\'')
                        quote = ch;
                    else if (ch == '(')
                        depth++;
                    else if (ch == ')')
                        depth--;
                }

                pos++;
            }

            var end = depth == 0 ? pos - 1 : line.Length;
            yield return (toolName, line[start..end]);
        }
    }

    private static void ValidateCallArguments(
        string displayPath,
        int lineNumber,
        ToolSchema schema,
        string rawArgs,
        bool isCSharpSource,
        List<string> violations)
    {
        var trimmed = rawArgs.Trim();
        if (trimmed.Length == 0)
            return;

        foreach (var rawPart in SplitTopLevelArgs(trimmed))
        {
            var part = rawPart.Trim();
            if (part.Length == 0 || part == "...")
                continue;

            // In C# interpolated strings (SubcorePrompts.cs), skip pure `{expr}` splices
            // (their runtime outputs are separately validated via RenderAllPrompts).
            if (isCSharpSource && part.StartsWith('{') && part.EndsWith('}'))
                continue;

            var eqIdx = FindTopLevelEquals(part);
            if (eqIdx < 0)
            {
                // Positional placeholder identifier such as `op_id` in `subcore_status(op_id, wait_seconds=15)`.
                if (IdentifierRegex().IsMatch(part) && !schema.Parameters.Contains(part))
                {
                    violations.Add(
                        $"{displayPath}:{lineNumber}: unknown parameter '{part}' for tool '{schema.Name}' " +
                        $"(valid: {string.Join(", ", schema.Parameters.OrderBy(p => p, StringComparer.Ordinal))})");
                }

                continue;
            }

            var paramName = part[..eqIdx].Trim();
            var valueExpr = part[(eqIdx + 1)..].Trim();

            if (!schema.Parameters.Contains(paramName))
            {
                violations.Add(
                    $"{displayPath}:{lineNumber}: unknown parameter '{paramName}' for tool '{schema.Name}' " +
                    $"(valid: {string.Join(", ", schema.Parameters.OrderBy(p => p, StringComparer.Ordinal))})");
                continue;
            }

            if (string.Equals(paramName, "action", StringComparison.Ordinal))
            {
                var actionLiterals = ExtractQuotedLiterals(valueExpr, isCSharpSource);
                foreach (var lit in actionLiterals)
                {
                    foreach (var alt in lit.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (alt is "..." || (alt.StartsWith('<') && alt.EndsWith('>')))
                            continue;

                        if (!schema.ValidActions.Contains(alt))
                        {
                            violations.Add(
                                $"{displayPath}:{lineNumber}: unknown action '{alt}' for tool '{schema.Name}' " +
                                $"(valid: {string.Join(", ", schema.ValidActions.OrderBy(a => a, StringComparer.Ordinal))})");
                        }
                    }
                }
            }
        }
    }

    private static List<string> SplitTopLevelArgs(string args)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var bracketDepth = 0;

        for (var i = 0; i < args.Length; i++)
        {
            var ch = args[i];
            if (quote is not null)
            {
                if (ch == '\\' && i + 1 < args.Length)
                {
                    current.Append(ch);
                    current.Append(args[++i]);
                    continue;
                }

                if (ch == quote.Value)
                    quote = null;

                current.Append(ch);
                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                current.Append(ch);
            }
            else if (ch is '[' or '{' or '(')
            {
                bracketDepth++;
                current.Append(ch);
            }
            else if (ch is ']' or '}' or ')')
            {
                bracketDepth = Math.Max(0, bracketDepth - 1);
                current.Append(ch);
            }
            else if (ch == ',' && bracketDepth == 0)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            parts.Add(current.ToString());

        return parts;
    }

    private static int FindTopLevelEquals(string expr)
    {
        char? quote = null;
        var bracketDepth = 0;

        for (var i = 0; i < expr.Length; i++)
        {
            var ch = expr[i];
            if (quote is not null)
            {
                if (ch == '\\' && i + 1 < expr.Length)
                {
                    i++;
                    continue;
                }

                if (ch == quote.Value)
                    quote = null;
                continue;
            }

            if (ch is '"' or '\'')
                quote = ch;
            else if (ch is '[' or '{' or '(')
                bracketDepth++;
            else if (ch is ']' or '}' or ')')
                bracketDepth = Math.Max(0, bracketDepth - 1);
            else if (ch == '=' && bracketDepth == 0)
                return i;
        }

        return -1;
    }

    private static List<string> ExtractQuotedLiterals(string valueExpr, bool isCSharpSource)
    {
        var normalized = isCSharpSource
            ? valueExpr.Replace("\\\"", "\"", StringComparison.Ordinal)
            : valueExpr;

        // Strip trailing `{interpolation}` chunks when embedded inside C# interpolated strings
        // such as `action=\"adopt\"{modArg}`.
        if (isCSharpSource)
            normalized = CSharpInterpolationRegex().Replace(normalized, string.Empty);

        var literals = new List<string>();
        foreach (Match m in QuotedLiteralRegex().Matches(normalized))
            literals.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);

        return literals;
    }

    private static bool IsActionOnlyList(string inside, out List<string> tokens)
    {
        var found = new List<string>();
        var remaining = BacktickedSnakeTokenRegex().Replace(inside, match =>
        {
            found.Add(match.Groups[1].Value);
            return string.Empty;
        });

        tokens = found;
        if (found.Count == 0)
            return false;

        // Only treat as an action list if every non-backtick word is a separator/connector.
        var stripped = ActionListConnectorRegex().Replace(remaining, string.Empty).Trim();
        return stripped.Length == 0;
    }

    private static HashSet<string> LoadShippedSkillNames()
    {
        var layout = PluginBundle.Antigravity(new McpServerCommand("subcore-mcp", []));
        var skills = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in layout.Files.Keys)
        {
            if (path.StartsWith("skills/", StringComparison.Ordinal) && path.EndsWith("/SKILL.md", StringComparison.Ordinal))
            {
                var name = path["skills/".Length..^"/SKILL.md".Length];
                if (!name.Contains('/', StringComparison.Ordinal))
                    skills.Add(name);
            }
        }

        return skills;
    }

    private static void ValidateContentSkillReferences(
        string displayPath,
        string content,
        HashSet<string> shippedSkills,
        List<string> violations)
    {
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var line = lines[i];

            foreach (Match m in ContentSkillRefRegex().Matches(line))
            {
                for (var g = 1; g <= 2; g++)
                {
                    if (!m.Groups[g].Success)
                        continue;

                    var skillName = m.Groups[g].Value;
                    if (!shippedSkills.Contains(skillName))
                        violations.Add($"{displayPath}:{lineNumber}: unknown skill reference '{skillName}'");
                }
            }
        }
    }

    private static void ValidateMcpSourceSkillHints(
        string relPath,
        string source,
        HashSet<string> shippedSkills,
        List<string> violations)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();

        // 1. Check all string literals containing "See the `<skill>` skill."
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            if (!lit.IsKind(SyntaxKind.StringLiteralExpression))
                continue;

            var value = lit.Token.ValueText;
            foreach (Match m in SeeSkillHintRegex().Matches(value))
            {
                var skillName = m.Groups[1].Value;
                if (!shippedSkills.Contains(skillName))
                {
                    var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{relPath}:{line}: unknown skill hint '{skillName}' in literal \"{value}\"");
                }
            }
        }

        // 2. Check all McpErrors.Fail(..., skill) calls and trace local `skill` variables / `SkillFor` helpers.
        foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (inv.Expression is not MemberAccessExpressionSyntax ma
                || !string.Equals(ma.ToString(), "McpErrors.Fail", StringComparison.Ordinal))
            {
                continue;
            }

            if (inv.ArgumentList.Arguments.Count < 3)
                continue;

            var skillArg = inv.ArgumentList.Arguments[2].Expression;
            CheckSkillExpression(relPath, root, inv, skillArg, shippedSkills, violations);
        }

        // 3. Check McpErrors.cs fallback skill literals in effectiveSkill ternary chain.
        if (relPath.EndsWith("/McpErrors.cs", StringComparison.Ordinal))
        {
            foreach (var decl in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (!string.Equals(decl.Identifier.ValueText, "effectiveSkill", StringComparison.Ordinal) || decl.Initializer is null)
                    continue;

                foreach (var lit in decl.Initializer.Value.DescendantNodes().OfType<LiteralExpressionSyntax>())
                {
                    if (!lit.IsKind(SyntaxKind.StringLiteralExpression))
                        continue;

                    var skillName = lit.Token.ValueText;
                    if (!shippedSkills.Contains(skillName))
                    {
                        var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        violations.Add($"{relPath}:{line}: unknown fallback skill hint '{skillName}' in McpErrors.Fail");
                    }
                }
            }
        }
    }

    private static void CheckSkillExpression(
        string relPath,
        SyntaxNode root,
        SyntaxNode callSite,
        ExpressionSyntax expr,
        HashSet<string> shippedSkills,
        List<string> violations)
    {
        if (expr is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression))
            {
                var skillName = lit.Token.ValueText;
                if (!shippedSkills.Contains(skillName))
                {
                    var line = lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    violations.Add($"{relPath}:{line}: unknown skill hint '{skillName}' passed to McpErrors.Fail");
                }
            }

            return;
        }

        if (expr is IdentifierNameSyntax id)
        {
            var enclosingMethod = callSite.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
            if (enclosingMethod is null)
                return;

            var declarator = enclosingMethod.DescendantNodes()
                .OfType<VariableDeclaratorSyntax>()
                .FirstOrDefault(v => string.Equals(v.Identifier.ValueText, id.Identifier.ValueText, StringComparison.Ordinal));
            if (declarator?.Initializer is null)
                return;

            CheckSkillExpression(relPath, root, declarator, declarator.Initializer.Value, shippedSkills, violations);
            return;
        }

        if (expr is SwitchExpressionSyntax sw)
        {
            foreach (var arm in sw.Arms)
                CheckSkillExpression(relPath, root, arm, arm.Expression, shippedSkills, violations);
            return;
        }

        if (expr is InvocationExpressionSyntax helperCall && helperCall.Expression is IdentifierNameSyntax helperId)
        {
            var helperMethod = root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => string.Equals(m.Identifier.ValueText, helperId.Identifier.ValueText, StringComparison.Ordinal));
            if (helperMethod is null)
                return;

            foreach (var swExpr in helperMethod.DescendantNodes().OfType<SwitchExpressionSyntax>())
            {
                foreach (var arm in swExpr.Arms)
                    CheckSkillExpression(relPath, root, arm, arm.Expression, shippedSkills, violations);
            }
        }
    }

    private static HashSet<string> LoadScenarioParserStepTypes()
    {
        var field = typeof(ScenarioParser).GetField("SupportedStepTypes", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "ScenarioParser.SupportedStepTypes field not found.");
        var value = field!.GetValue(null) as IEnumerable<string>;
        Assert.That(value, Is.Not.Null);
        return new HashSet<string>(value!, StringComparer.OrdinalIgnoreCase);
    }

    private static int ValidateScenarioStepsAndExamples(
        string displayPath,
        string content,
        HashSet<string> supportedSteps,
        List<string> violations)
    {
        var yamlExamplesParsed = 0;
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var inSetupStepSection = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var line = lines[i];

            if (line.StartsWith("## ", StringComparison.Ordinal))
                inSetupStepSection = line.Contains("Setup Step Types", StringComparison.OrdinalIgnoreCase);

            // 1. Inline `<step>` step in `subcore_scenario`
            foreach (Match m in InlineScenarioStepRegex().Matches(line))
            {
                var step = m.Groups[1].Value;
                if (!supportedSteps.Contains(step))
                {
                    violations.Add(
                        $"{displayPath}:{lineNumber}: unknown scenario step '{step}' " +
                        $"(valid: {string.Join(", ", supportedSteps.OrderBy(s => s, StringComparer.Ordinal))})");
                }
            }

            // 2. Inline setup steps (`a`, `b`, ...)
            foreach (Match m in SetupStepsListRegex().Matches(line))
            {
                foreach (Match tok in BacktickedSnakeTokenRegex().Matches(m.Groups[1].Value))
                {
                    var step = tok.Groups[1].Value;
                    if (!supportedSteps.Contains(step))
                    {
                        violations.Add(
                            $"{displayPath}:{lineNumber}: unknown scenario setup step '{step}' " +
                            $"(valid: {string.Join(", ", supportedSteps.OrderBy(s => s, StringComparer.Ordinal))})");
                    }
                }
            }

            // 3. Bullet items under `## Setup Step Types`
            if (inSetupStepSection)
            {
                var bullet = SetupStepBulletRegex().Match(line);
                if (bullet.Success)
                {
                    var step = bullet.Groups[1].Value;
                    if (!supportedSteps.Contains(step))
                    {
                        violations.Add(
                            $"{displayPath}:{lineNumber}: unknown scenario setup step '{step}' " +
                            $"(valid: {string.Join(", ", supportedSteps.OrderBy(s => s, StringComparer.Ordinal))})");
                    }
                }
            }

            // 4. Fenced ```yaml blocks containing scenario definitions
            if (line.Trim().Equals("```yaml", StringComparison.OrdinalIgnoreCase))
            {
                var startLine = lineNumber + 1;
                var block = new StringBuilder();
                var j = i + 1;
                while (j < lines.Length && !lines[j].Trim().Equals("```", StringComparison.Ordinal))
                {
                    block.AppendLine(lines[j]);
                    j++;
                }

                var yaml = block.ToString();
                if (yaml.Contains("setup:", StringComparison.Ordinal)
                    || yaml.Contains("assertions:", StringComparison.Ordinal)
                    || yaml.Contains("run_ticks:", StringComparison.Ordinal)
                    || yaml.Contains("run_days:", StringComparison.Ordinal))
                {
                    yamlExamplesParsed++;
                    try
                    {
                        _ = ScenarioParser.Parse(yaml, $"{displayPath}:{startLine}");
                    }
                    catch (Exception ex)
                    {
                        violations.Add($"{displayPath}:{startLine}: invalid scenario YAML example: {ex.Message}");
                    }
                }

                i = j;
            }
        }

        return yamlExamplesParsed;
    }

    private static string ToForwardSlash(string path) => path.Replace('\\', '/');

    [GeneratedRegex(@"\b(subcore_[a-z0-9_]+)\b")]
    private static partial Regex SubcoreIdentifierRegex();

    [GeneratedRegex(@"\b(subcore_[a-z0-9_]+)\s*\(")]
    private static partial Regex ToolCallStartRegex();

    [GeneratedRegex(@"`(subcore_[a-z0-9_]+)`\s*\(([^)\n]+)\)")]
    private static partial Regex BacktickedToolParenRegex();

    [GeneratedRegex(@"^[a-z_][a-z0-9_]*$")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex CSharpInterpolationRegex();

    [GeneratedRegex(@"""([^""]*)""|'([^']*)'")]
    private static partial Regex QuotedLiteralRegex();

    [GeneratedRegex(@"`([a-z_][a-z0-9_]*)`")]
    private static partial Regex BacktickedSnakeTokenRegex();

    [GeneratedRegex(@"(\bor\b|\band\b|[,|/]|->|\s)+")]
    private static partial Regex ActionListConnectorRegex();

    [GeneratedRegex(@"See the `([a-z0-9_-]+)` skill", RegexOptions.IgnoreCase)]
    private static partial Regex SeeSkillHintRegex();

    [GeneratedRegex(@"`([a-z0-9_-]+)`(?:\s*/\s*`([a-z0-9_-]+)`)?\s+skills?\b", RegexOptions.IgnoreCase)]
    private static partial Regex ContentSkillRefRegex();

    [GeneratedRegex(@"`([a-z_][a-z0-9_]*)`\s+step\s+in\s+`subcore_scenario`", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScenarioStepRegex();

    [GeneratedRegex(@"setup steps\s*\(([^)\n]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex SetupStepsListRegex();

    [GeneratedRegex(@"^\s*-\s+`([a-z_][a-z0-9_]*)`:")]
    private static partial Regex SetupStepBulletRegex();
}
