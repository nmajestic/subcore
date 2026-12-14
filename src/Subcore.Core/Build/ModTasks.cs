using Subcore.Core.Mods;

namespace Subcore.Core.Build;

/// <summary>
/// The work Subcore does on one mod. Each step reports its result instead of throwing, and the
/// methods that run several steps yield them one by one, stopping when the rest cannot work.
/// </summary>
/// <param name="references">Set to build against the installed game.</param>
/// <param name="gameShaders">Finds Core's shader folder, or null without a game install.</param>
public sealed class ModTasks(ModRepo mod, ToolRunner tools, GameReferences? references = null, Func<string?>? gameShaders = null)
{
    /// <summary>The name of the step that builds the mod.</summary>
    public const string BuildStep = "build";

    private readonly IReadOnlyList<string> _targets = mod.BuildTargets();

    /// <summary>Raised with the step's name before each step runs.</summary>
    public event Action<string>? Starting;

    public ModRepo Mod => mod;

    /// <summary>The one gate for local use and CI. New kinds of checks are added here.</summary>
    public IEnumerable<StepResult> Check(bool requireShaders)
    {
        // Formatting and shader problems do not stop the build, so one run finds everything.
        yield return Format(verifyOnly: true);
        yield return Shaders(requireShaders);
        var build = Build();
        yield return build;
        if (build.Failed)
            yield break;
        yield return Test();
        yield return Hygiene();
    }

    /// <summary>Two steps, so that code that does not build is not reported as a failed test.</summary>
    public IEnumerable<StepResult> BuildAndTest()
    {
        var build = Build();
        yield return build;
        if (!build.Failed)
            yield return Test();
    }

    /// <summary>What has to pass before a mod is deployed or packaged.</summary>
    public IEnumerable<StepResult> Prepare(bool build, bool test)
    {
        if (build)
        {
            var result = Build();
            yield return result;
            if (result.Failed)
                yield break;
        }

        if (test)
        {
            var result = Test();
            yield return result;
            if (result.Failed)
                yield break;
        }

        yield return Hygiene();
    }

    public IEnumerable<StepResult> Package(bool build, bool test) =>
        WhenReady(build, test, "package", () => ModPackage.Create(mod, PlayerFiles.List(mod)));

    /// <summary>Installs the mod in the game's mods folder.</summary>
    /// <param name="takeover">Whether to replace copies of the mod that Subcore did not make.</param>
    public IEnumerable<StepResult> Deploy(string modsDir, bool build, bool test, bool takeover) =>
        WhenReady(build, test, "deploy", () => ModInstaller.Install(mod, PlayerFiles.List(mod), modsDir, takeover));

    public StepResult Format(bool verifyOnly) =>
        Dotnet("format", target => verifyOnly ? ["format", target, "--verify-no-changes"] : ["format", target]);

    public StepResult Build(bool codeStyle = false) =>
        Dotnet(BuildStep, target =>
        [
            // The compiler only reports warnings when it runs, so an incremental build would pass
            // the second time.
            "build", target, "-c", "Release", "-warnaserror", "--no-incremental", .. Quiet("quiet"), .. Properties,
            // Without this, the summary repeats every error.
            .. tools.Captures ? ["-clp:ErrorsOnly"] : Array.Empty<string>(),
            .. codeStyle ? ["-p:EnforceCodeStyleInBuild=true"] : Array.Empty<string>(),
        ]);

    /// <summary>Runs the tests as they were last built.</summary>
    public StepResult Test() =>
        Dotnet("test", target =>
            ["test", target, "-c", "Release", .. Quiet("minimal"), .. Properties, "--no-build"]);

    public StepResult Shaders(bool required)
    {
        Starting?.Invoke("shaders");
        return ShaderCheck.Run(mod, tools, gameShaders, required);
    }

    public StepResult Hygiene()
    {
        Starting?.Invoke("hygiene");
        var files = PlayerFiles.List(mod);
        var errors = AssemblyHygiene.Errors(files);
        return new StepResult(
            "hygiene",
            errors.Count == 0 ? StepStatus.Passed : StepStatus.Failed,
            Output: errors.Count == 0 ? null : string.Join('\n', errors))
        {
            Warnings = AssemblyHygiene.Warnings(mod, files),
        };
    }

    private IEnumerable<StepResult> WhenReady(bool build, bool test, string name, Func<string> write)
    {
        foreach (var result in Prepare(build, test))
        {
            yield return result;
            if (result.Failed)
                yield break;
        }

        yield return WriteFiles(name, write);
    }

    /// <summary>A step that only writes files. It returns what it wrote, and fails on a file error.</summary>
    private StepResult WriteFiles(string name, Func<string> write)
    {
        Starting?.Invoke(name);
        try
        {
            return new StepResult(name, StepStatus.Passed, write());
        }
        catch (Exception e) when (e is SubcoreException or IOException or UnauthorizedAccessException)
        {
            return new StepResult(name, StepStatus.Failed, Output: e.Message);
        }
    }

    private IEnumerable<string> Properties => references?.Properties ?? [];

    private string[] Quiet(string verbosity) => tools.Captures ? ["--nologo", "-v", verbosity] : ["--nologo"];

    private StepResult Dotnet(string name, Func<string, IEnumerable<string>> args)
    {
        Starting?.Invoke(name);
        if (_targets.Count == 0)
            return new StepResult(name, StepStatus.Skipped, "no C# projects");

        foreach (var target in _targets)
        {
            var result = tools.Run("dotnet", args(target), mod.Root);
            if (result.Failed)
                return new StepResult(name, StepStatus.Failed, Path.GetFileName(target), tools.Captures ? result.Output : null);
        }

        return new StepResult(name, StepStatus.Passed);
    }
}
