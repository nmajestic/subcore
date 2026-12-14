using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using HarmonyLib;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

/// <summary>
/// Executes compiled Harmony transpilers in an isolated, collectible <see cref="AssemblyLoadContext"/>
/// inside a short-lived child process, and validates Harmony 3.0 IL invariants on the output.
/// </summary>
public static class TranspilerDryRunWorker
{
    public const string InternalFlag = "--internal-transpile-dry-run";
    private const int MaxDiffLines = 25;

    /// <summary>
    /// Spawns the current Subcore host with <see cref="InternalFlag"/>, sends <paramref name="request"/>
    /// over stdin, enforces the timeout, and returns the deserialized <see cref="TranspilerDryRunResult"/>.
    /// </summary>
    public static TranspilerDryRunResult ExecuteInChildProcess(TranspilerDryRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transpilerFullName = $"{request.TranspilerTypeFullName}.{request.TranspilerMethodName}";
        if (!TryResolveHostInvocation(out var fileName, out var baseArgs, out var hostError))
            return FailedResult(request.TargetAssemblyPath, transpilerFullName, null, hostError!);

        var timeoutSeconds = Math.Clamp(request.TimeoutSeconds, 2, 60);
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        foreach (var arg in baseArgs)
            psi.ArgumentList.Add(arg);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                return FailedResult(request.TargetAssemblyPath, transpilerFullName, null, "Failed to start child dry-run process.");
        }
        catch (Exception ex)
        {
            return FailedResult(request.TargetAssemblyPath, transpilerFullName, ex.GetType().Name, $"Failed to start child dry-run process: {ex.Message}");
        }

        var payload = JsonSerializer.Serialize(request);
        proc.StandardInput.Write(payload);
        proc.StandardInput.Close();

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            proc.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup on timeout.
            }

            return FailedResult(
                request.TargetAssemblyPath,
                transpilerFullName,
                nameof(TimeoutException),
                $"Transpiler dry-run timed out after {timeoutSeconds}s (possible infinite loop in transpiler).");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();

        if (proc.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            return FailedResult(
                request.TargetAssemblyPath,
                transpilerFullName,
                null,
                $"Child dry-run process exited with code {proc.ExitCode}: {detail.Trim()}");
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            return FailedResult(
                request.TargetAssemblyPath,
                transpilerFullName,
                null,
                $"Child dry-run process returned empty output. Stderr: {stderr.Trim()}");
        }

        try
        {
            var result = JsonSerializer.Deserialize<TranspilerDryRunResult>(stdout);
            return result ?? FailedResult(request.TargetAssemblyPath, transpilerFullName, null, "Child dry-run process returned null JSON.");
        }
        catch (JsonException ex)
        {
            return FailedResult(
                request.TargetAssemblyPath,
                transpilerFullName,
                ex.GetType().Name,
                $"Invalid JSON from child dry-run process: {ex.Message}. Output: {stdout.Trim()}");
        }
    }

    /// <summary>
    /// Child-process entry point invoked when <see cref="InternalFlag"/> is passed on the command line.
    /// Reads a <see cref="TranspilerDryRunRequest"/> from stdin and writes <see cref="TranspilerDryRunResult"/> to stdout.
    /// </summary>
    public static int RunFromStdin()
    {
        TranspilerDryRunResult result;
        try
        {
            var input = Console.In.ReadToEnd();
            var request = JsonSerializer.Deserialize<TranspilerDryRunRequest>(input);
            result = request is null
                ? FailedResult(string.Empty, string.Empty, nameof(ArgumentException), "Empty or null dry-run request on stdin.")
                : RunInProcess(request);
        }
        catch (Exception ex)
        {
            result = FailedResult(string.Empty, string.Empty, ex.GetType().Name, $"Failed to process dry-run request: {ex.Message}");
        }

        Console.Out.WriteLine(JsonSerializer.Serialize(result));
        return 0;
    }

    /// <summary>
    /// Runs the transpiler in-process inside a collectible <see cref="AssemblyLoadContext"/>.
    /// Intended for use inside the isolated child process (and direct unit tests).
    /// </summary>
    public static TranspilerDryRunResult RunInProcess(TranspilerDryRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transpilerFullName = $"{request.TranspilerTypeFullName}.{request.TranspilerMethodName}";
        if (string.IsNullOrWhiteSpace(request.TargetAssemblyPath) || !File.Exists(request.TargetAssemblyPath))
            return FailedResult(request.TargetAssemblyPath, transpilerFullName, nameof(FileNotFoundException), $"Target assembly not found: {request.TargetAssemblyPath}");

        if (string.IsNullOrWhiteSpace(request.ModAssemblyPath) || !File.Exists(request.ModAssemblyPath))
            return FailedResult(request.TargetAssemblyPath, transpilerFullName, nameof(FileNotFoundException), $"Mod assembly not found: {request.ModAssemblyPath}");

        var redirects = !string.IsNullOrWhiteSpace(request.GameDir)
            ? AssemblyRedirects.LoadFromGameDir(request.GameDir)
            : null;

        var searchDirs = BuildSearchDirs(request);
        var alc = new ModDryRunLoadContext(searchDirs, redirects);

        try
        {
            var targetFullPath = Path.GetFullPath(request.TargetAssemblyPath);
            var modFullPath = Path.GetFullPath(request.ModAssemblyPath);

            var targetAsm = alc.LoadFromAssemblyPath(targetFullPath);
            var modAsm = string.Equals(targetFullPath, modFullPath, StringComparison.OrdinalIgnoreCase)
                ? targetAsm
                : alc.LoadFromAssemblyPath(modFullPath);

            MethodBase targetMethod;
            try
            {
                targetMethod = targetAsm.ManifestModule.ResolveMethod(request.TargetMetadataToken)
                    ?? throw new MissingMethodException($"Metadata token 0x{request.TargetMetadataToken:X8} resolved to null.");
            }
            catch (Exception ex)
            {
                return FailedResult(
                    request.TargetAssemblyPath,
                    transpilerFullName,
                    ex.GetType().Name,
                    $"Failed to resolve target method token 0x{request.TargetMetadataToken:X8} in '{Path.GetFileName(targetFullPath)}': {ex.Message}");
            }

            var targetSignature = FormatMethodSignature(targetMethod);

            var transpilerType = ResolveType(modAsm, request.TranspilerTypeFullName);
            if (transpilerType is null)
            {
                return FailedResult(
                    targetSignature,
                    transpilerFullName,
                    nameof(TypeLoadException),
                    $"Transpiler type '{request.TranspilerTypeFullName}' not found in '{Path.GetFileName(modFullPath)}'.");
            }

            var transpilerMethod = transpilerType.GetMethod(
                request.TranspilerMethodName,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (transpilerMethod is null)
            {
                return FailedResult(
                    targetSignature,
                    transpilerFullName,
                    nameof(MissingMethodException),
                    $"Static transpiler method '{request.TranspilerMethodName}' not found on '{transpilerType.FullName}'.");
            }

            List<CodeInstruction> originalInstructions;
            ILGenerator generator;
            try
            {
                originalInstructions = PatchProcessor.GetOriginalInstructions(targetMethod, out generator);
            }
            catch (Exception ex)
            {
                return FailedResult(
                    targetSignature,
                    transpilerFullName,
                    ex.GetType().Name,
                    $"Failed to read original IL instructions for '{targetSignature}': {ex.Message}");
            }

            var originalLines = originalInstructions
                .Select((ci, idx) => $"{idx}: {ci}")
                .ToList();

            var parameters = transpilerMethod.GetParameters();
            var invokeArgs = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                var paramType = parameters[i].ParameterType;
                if (paramType == typeof(IEnumerable<CodeInstruction>) || paramType == typeof(List<CodeInstruction>))
                {
                    invokeArgs[i] = originalInstructions;
                }
                else if (paramType == typeof(ILGenerator))
                {
                    invokeArgs[i] = generator;
                }
                else if (paramType == typeof(MethodBase))
                {
                    invokeArgs[i] = targetMethod;
                }
                else
                {
                    return FailedResult(
                        targetSignature,
                        transpilerFullName,
                        nameof(NotSupportedException),
                        $"Unsupported transpiler parameter '{parameters[i].Name}' of type '{paramType.FullName}'.");
                }
            }

            List<CodeInstruction> outputInstructions;
            try
            {
                var rawReturn = transpilerMethod.Invoke(null, invokeArgs);
                if (rawReturn is not IEnumerable<CodeInstruction> enumerable)
                {
                    return FailedResult(
                        targetSignature,
                        transpilerFullName,
                        nameof(InvalidCastException),
                        $"Transpiler '{transpilerFullName}' returned '{rawReturn?.GetType().FullName ?? "null"}' instead of IEnumerable<CodeInstruction>.");
                }

                outputInstructions = enumerable.ToList();
            }
            catch (TargetInvocationException ex)
            {
                var inner = ex.InnerException ?? ex;
                return new TranspilerDryRunResult(
                    Ok: false,
                    TargetSignature: targetSignature,
                    TranspilerFullName: transpilerFullName,
                    OriginalInstructionCount: originalLines.Count,
                    ResultInstructionCount: 0,
                    ChangedInstructionCount: 0,
                    FirstChangedIndex: null,
                    DiffSummary: [],
                    ValidationErrors: [],
                    ExceptionType: inner.GetType().FullName,
                    Error: inner.Message);
            }
            catch (Exception ex)
            {
                return new TranspilerDryRunResult(
                    Ok: false,
                    TargetSignature: targetSignature,
                    TranspilerFullName: transpilerFullName,
                    OriginalInstructionCount: originalLines.Count,
                    ResultInstructionCount: 0,
                    ChangedInstructionCount: 0,
                    FirstChangedIndex: null,
                    DiffSummary: [],
                    ValidationErrors: [],
                    ExceptionType: ex.GetType().FullName,
                    Error: ex.Message);
            }

            var validationErrors = ValidateOutputInstructions(outputInstructions);
            var outputLines = outputInstructions
                .Select((ci, idx) => $"{idx}: {ci}")
                .ToList();

            var (changedCount, firstChangedIndex, diffSummary) = ComputeDiff(originalLines, outputLines);
            var ok = validationErrors.Count == 0;

            return new TranspilerDryRunResult(
                Ok: ok,
                TargetSignature: targetSignature,
                TranspilerFullName: transpilerFullName,
                OriginalInstructionCount: originalLines.Count,
                ResultInstructionCount: outputLines.Count,
                ChangedInstructionCount: changedCount,
                FirstChangedIndex: firstChangedIndex,
                DiffSummary: diffSummary,
                ValidationErrors: validationErrors,
                ExceptionType: null,
                Error: ok ? null : string.Join(" ", validationErrors));
        }
        finally
        {
            alc.Unload();
        }
    }

    private static bool TryResolveHostInvocation(
        out string fileName,
        out IReadOnlyList<string> arguments,
        out string? error)
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var exeName = Path.GetFileNameWithoutExtension(processPath);
            if (string.Equals(exeName, "subcore", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(exeName, "subcore-mcp", StringComparison.OrdinalIgnoreCase))
            {
                fileName = processPath;
                arguments = [InternalFlag];
                error = null;
                return true;
            }
        }

        var baseDir = AppContext.BaseDirectory;
        var cliDll = Path.Combine(baseDir, "subcore.dll");
        if (File.Exists(cliDll))
        {
            fileName = "dotnet";
            arguments = [cliDll, InternalFlag];
            error = null;
            return true;
        }

        var mcpDll = Path.Combine(baseDir, "subcore-mcp.dll");
        if (File.Exists(mcpDll))
        {
            fileName = "dotnet";
            arguments = [mcpDll, InternalFlag];
            error = null;
            return true;
        }

        fileName = string.Empty;
        arguments = [];
        error = $"Could not locate subcore.dll or subcore-mcp.dll in '{baseDir}' to launch child dry-run worker.";
        return false;
    }

    private static List<string> BuildSearchDirs(TranspilerDryRunRequest request)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;
            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
                dirs.Add(full);
        }

        AddDir(Path.GetDirectoryName(request.ModAssemblyPath));
        AddDir(Path.GetDirectoryName(request.TargetAssemblyPath));
        AddDir(request.GameDir);

        if (request.AdditionalSearchDirs is not null)
        {
            foreach (var dir in request.AdditionalSearchDirs)
                AddDir(dir);
        }

        return dirs;
    }

    private static Type? ResolveType(Assembly modAsm, string typeFullName)
    {
        var direct = modAsm.GetType(typeFullName, throwOnError: false);
        if (direct is not null)
            return direct;

        var normalized = typeFullName.Replace('+', '.');
        foreach (var candidate in modAsm.GetTypes())
        {
            if (string.Equals(candidate.FullName, typeFullName, StringComparison.Ordinal) ||
                string.Equals(candidate.FullName?.Replace('+', '.'), normalized, StringComparison.Ordinal) ||
                string.Equals(candidate.Name, typeFullName, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    private static List<string> ValidateOutputInstructions(IReadOnlyList<CodeInstruction> instructions)
    {
        var errors = new List<string>();
        if (instructions.Count == 0)
        {
            errors.Add("Transpiler returned 0 instructions.");
            return errors;
        }

        var placedLabels = new HashSet<Label>();
        foreach (var ci in instructions)
        {
            if (ci is null)
                continue;

            foreach (var label in ci.labels)
                placedLabels.Add(label);
        }

        var blockDepth = 0;

        for (var i = 0; i < instructions.Count; i++)
        {
            var ci = instructions[i];
            if (ci is null)
            {
                errors.Add($"Output instruction #{i} is null.");
                continue;
            }

            if (ci.opcode.Size == 0 || string.IsNullOrEmpty(ci.opcode.Name))
                errors.Add($"Output instruction #{i} has an uninitialized (default) OpCode.");

            if (ci.operand is Label targetLabel && !placedLabels.Contains(targetLabel))
                errors.Add($"Output instruction #{i} ({ci.opcode}) branches to an unplaced Label (rejected by Harmony 3.0).");

            if (ci.operand is Label[] switchLabels)
            {
                for (var s = 0; s < switchLabels.Length; s++)
                {
                    if (!placedLabels.Contains(switchLabels[s]))
                        errors.Add($"Output instruction #{i} ({ci.opcode}) switch target #{s} references an unplaced Label (rejected by Harmony 3.0).");
                }
            }

            if (ci.opcode.OperandType == OperandType.InlineMethod && ci.operand is not MethodBase)
                errors.Add($"Output instruction #{i} ({ci.opcode}) requires a MethodBase operand, got '{ci.operand?.GetType().Name ?? "null"}'.");

            if (ci.opcode.OperandType == OperandType.InlineField && ci.operand is not FieldInfo)
                errors.Add($"Output instruction #{i} ({ci.opcode}) requires a FieldInfo operand, got '{ci.operand?.GetType().Name ?? "null"}'.");

            foreach (var block in ci.blocks)
            {
                if (block.blockType == ExceptionBlockType.BeginExceptionBlock)
                {
                    blockDepth++;
                }
                else if (block.blockType == ExceptionBlockType.EndExceptionBlock)
                {
                    blockDepth--;
                    if (blockDepth < 0)
                    {
                        errors.Add($"Output instruction #{i} has an unmatched EndExceptionBlock.");
                        blockDepth = 0;
                    }
                }
            }
        }

        if (blockDepth != 0)
            errors.Add($"Unclosed ExceptionBlock(s) at end of method (remaining depth: {blockDepth}).");

        return errors;
    }

    private static (int ChangedCount, int? FirstChangedIndex, IReadOnlyList<string> DiffSummary) ComputeDiff(
        IReadOnlyList<string> originalLines,
        IReadOnlyList<string> outputLines)
    {
        var minLen = Math.Min(originalLines.Count, outputLines.Count);
        int? firstChanged = null;
        var changedCount = 0;
        var diff = new List<string>();

        for (var i = 0; i < minLen; i++)
        {
            if (string.Equals(originalLines[i], outputLines[i], StringComparison.Ordinal))
                continue;

            firstChanged ??= i;
            changedCount++;

            if (diff.Count < MaxDiffLines)
            {
                diff.Add($"- {originalLines[i]}");
                if (diff.Count < MaxDiffLines)
                    diff.Add($"+ {outputLines[i]}");
            }
        }

        if (originalLines.Count != outputLines.Count)
        {
            firstChanged ??= minLen;
            changedCount += Math.Abs(originalLines.Count - outputLines.Count);

            for (var i = minLen; i < originalLines.Count && diff.Count < MaxDiffLines; i++)
                diff.Add($"- {originalLines[i]}");

            for (var i = minLen; i < outputLines.Count && diff.Count < MaxDiffLines; i++)
                diff.Add($"+ {outputLines[i]}");
        }

        return (changedCount, firstChanged, diff);
    }

    private static string FormatMethodSignature(MethodBase method)
    {
        var decl = method.DeclaringType?.FullName ?? "<global>";
        var parms = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name));
        return $"{decl}.{method.Name}({parms})";
    }

    private static TranspilerDryRunResult FailedResult(
        string targetSignature,
        string transpilerFullName,
        string? exceptionType,
        string error) =>
        new(
            Ok: false,
            TargetSignature: targetSignature,
            TranspilerFullName: transpilerFullName,
            OriginalInstructionCount: 0,
            ResultInstructionCount: 0,
            ChangedInstructionCount: 0,
            FirstChangedIndex: null,
            DiffSummary: [],
            ValidationErrors: [],
            ExceptionType: exceptionType,
            Error: error);

    private sealed class ModDryRunLoadContext(
        IReadOnlyList<string> searchDirs,
        AssemblyRedirects? redirects) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(name))
                return null;

            // Share Harmony types with the default ALC so CodeInstruction and CodeMatcher have exact type identity.
            if (string.Equals(name, "0Harmony", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Lib.Harmony", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var resolvedName = redirects?.ResolveName(name) ?? name;
            foreach (var dir in searchDirs)
            {
                var candidate = Path.Combine(dir, $"{resolvedName}.dll");
                if (File.Exists(candidate))
                    return LoadFromAssemblyPath(candidate);

                if (!string.Equals(resolvedName, name, StringComparison.OrdinalIgnoreCase))
                {
                    var fallback = Path.Combine(dir, $"{name}.dll");
                    if (File.Exists(fallback))
                        return LoadFromAssemblyPath(fallback);
                }
            }

            return null;
        }
    }
}
