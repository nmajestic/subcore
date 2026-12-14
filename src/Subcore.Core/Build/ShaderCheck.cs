using System.Text.RegularExpressions;
using Subcore.Core.Mods;

namespace Subcore.Core.Build;

/// <summary>
/// Compiles a mod's GLSL shaders with <c>glslangValidator</c>. The game compiles them too, but
/// only when it loads the mod.
/// </summary>
public static partial class ShaderCheck
{
    private const string Validator = "glslangValidator";

    /// <param name="findGameShaders">Finds Core's shader folder, which mod shaders can include files from. Null without a game install.</param>
    /// <param name="required">Whether a missing validator is a failure.</param>
    public static StepResult Run(ModRepo mod, ToolRunner tools, Func<string?>? findGameShaders, bool required)
    {
        const string name = "shaders";
        var sources = PlayerFiles.List(mod).Where(file => ShaderPath().IsMatch(file.Path)).ToList();

        // The other .glsl files have no stage in their name. They are only included by these.
        var shaders = sources.Where(file => Stage(file) is not null).ToList();
        if (shaders.Count == 0)
            return new StepResult(name, StepStatus.Skipped, "no shaders");

        if (ToolRunner.Find(Validator) is not { } validator)
        {
            const string missing = $"{Validator} is not installed";
            return required
                ? new StepResult(name, StepStatus.Failed, missing, $"{missing}. It comes with the glslang package.")
                : new StepResult(name, StepStatus.Skipped, missing) { Warnings = [$"{shaders.Count} shaders not checked: {missing}."] };
        }

        var gameShaders = findGameShaders?.Invoke();
        var includes = sources.Select(file => ShaderPath().Match(file.Path).Groups["root"].Value)
            .Distinct()
            .Select(root => Path.Combine(mod.Root, root))
            .Append(gameShaders)
            .OfType<string>()
            .Select(dir => $"-I{dir}")
            .ToList();

        List<string> errors = [], warnings = [];
        foreach (var shader in shaders)
        {
            // Waylith supports #include without the extension line that glslang asks for.
            var result = tools.Run(
                validator,
                [
                    "--quiet", "--target-env", "vulkan1.2", "-P#extension GL_GOOGLE_include_directive : enable",
                    .. includes, "-S", Stage(shader)!, "-o", "/dev/null", shader.FullPath,
                ],
                mod.Root,
                alwaysCapture: true);
            if (!result.Failed)
                continue;
            if (gameShaders is null && MissingInclude().Match(result.Output) is { Success: true } missing)
                warnings.Add($"{shader.Path} not checked: it includes {missing.Groups["file"].Value}, which is not in the mod, and RimWorld was not found.");
            else
                errors.Add(result.Output);
        }

        return errors.Count == 0
            ? new StepResult(name, StepStatus.Passed, $"{shaders.Count - warnings.Count} checked") { Warnings = warnings }
            : new StepResult(name, StepStatus.Failed, $"{errors.Count} of {shaders.Count}", string.Join('\n', errors)) { Warnings = warnings };
    }

    private static string? Stage(PlayerFile shader) =>
        StageSuffix().Match(shader.Name) is { Success: true } match ? match.Groups["stage"].Value : null;

    [GeneratedRegex("^(?<root>(.*/)?Shaders)/.*\\.glsl$")]
    private static partial Regex ShaderPath();

    [GeneratedRegex("\\.(?<stage>frag|vert|comp)\\.glsl$")]
    private static partial Regex StageSuffix();

    [GeneratedRegex("Could not process include directive for header name: (?<file>.+)")]
    private static partial Regex MissingInclude();
}
