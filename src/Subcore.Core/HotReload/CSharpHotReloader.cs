using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Subcore.Core.Build;

namespace Subcore.Core.HotReload;

public sealed class CSharpHotReloadSession : IDisposable
{
    private static readonly Guid EncLocalSlotMapGuid = new("755F52A8-91C5-45BE-B4B8-209571E552BD");
    private static readonly Guid EncLambdaAndClosureMapGuid = new("A643004C-0240-496F-A783-30D64F4979DE");
    private static readonly Guid EncStateMachineStateMapGuid = new("83C563C4-B4F3-47D5-B824-BA5441477EA8");

    private ModuleMetadata? _moduleMetadata;
    private MetadataReaderProvider? _pdbProvider;
    private PEReader? _peReader;
    private EmitBaseline? _currentBaseline;
    private CSharpCompilation? _currentCompilation;
    private CSharpParseOptions _parseOptions = CSharpParseOptions.Default;
    private bool _disposed;

    public CSharpBaselineInfo? Baseline { get; private set; }

    public CSharpBaselineInfo CaptureBaseline(
        string projectPath,
        string builtDllPath,
        string builtPdbPath,
        string baselineStoreDir,
        IReadOnlyList<string> sourceFiles,
        IReadOnlyList<string> referencePaths,
        CSharpParseOptions? parseOptions = null,
        CSharpCompilationOptions? compilationOptions = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(builtDllPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(builtPdbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baselineStoreDir);
        ArgumentNullException.ThrowIfNull(sourceFiles);
        ArgumentNullException.ThrowIfNull(referencePaths);

        if (!File.Exists(builtDllPath))
            throw new FileNotFoundException($"Built assembly not found: '{builtDllPath}'.", builtDllPath);

        if (!File.Exists(builtPdbPath))
            throw new FileNotFoundException($"Built portable PDB not found: '{builtPdbPath}'.", builtPdbPath);

        Directory.CreateDirectory(baselineStoreDir);

        var copiedDllPath = Path.Combine(baselineStoreDir, Path.GetFileName(builtDllPath));
        var copiedPdbPath = Path.Combine(baselineStoreDir, Path.GetFileName(builtPdbPath));
        File.Copy(builtDllPath, copiedDllPath, overwrite: true);
        File.Copy(builtPdbPath, copiedPdbPath, overwrite: true);

        var dllBytes = ImmutableArray.Create(File.ReadAllBytes(copiedDllPath));
        var pdbBytes = ImmutableArray.Create(File.ReadAllBytes(copiedPdbPath));

        Guid mvid;
        using (var peReader = new PEReader(dllBytes))
        {
            var metadataReader = peReader.GetMetadataReader();
            mvid = metadataReader.GetGuid(metadataReader.GetModuleDefinition().Mvid);
        }

        _parseOptions = parseOptions ?? CSharpParseOptions.Default;
        var effectiveCompilationOptions = compilationOptions
            ?? new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug);

        var syntaxTrees = new List<SyntaxTree>(sourceFiles.Count);
        foreach (var sourceFile in sourceFiles)
        {
            var fullPath = Path.GetFullPath(sourceFile);
            var text = File.ReadAllText(fullPath, Encoding.UTF8);
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, _parseOptions, path: fullPath, encoding: Encoding.UTF8));
        }

        return FinalizeBaseline(
            projectPath,
            copiedDllPath,
            copiedPdbPath,
            baselineStoreDir,
            dllBytes,
            pdbBytes,
            mvid,
            syntaxTrees,
            referencePaths,
            effectiveCompilationOptions);
    }

    public CSharpBaselineInfo CaptureBaselineFromContents(
        string projectPath,
        string builtDllPath,
        string builtPdbPath,
        string baselineStoreDir,
        IReadOnlyDictionary<string, string> sourceContents,
        IReadOnlyList<string> referencePaths,
        CSharpParseOptions? parseOptions = null,
        CSharpCompilationOptions? compilationOptions = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(builtDllPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(builtPdbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baselineStoreDir);
        ArgumentNullException.ThrowIfNull(sourceContents);
        ArgumentNullException.ThrowIfNull(referencePaths);

        if (!File.Exists(builtDllPath))
            throw new FileNotFoundException($"Built assembly not found: '{builtDllPath}'.", builtDllPath);

        if (!File.Exists(builtPdbPath))
            throw new FileNotFoundException($"Built portable PDB not found: '{builtPdbPath}'.", builtPdbPath);

        Directory.CreateDirectory(baselineStoreDir);

        var copiedDllPath = Path.Combine(baselineStoreDir, Path.GetFileName(builtDllPath));
        var copiedPdbPath = Path.Combine(baselineStoreDir, Path.GetFileName(builtPdbPath));
        if (!string.Equals(Path.GetFullPath(builtDllPath), Path.GetFullPath(copiedDllPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(builtDllPath, copiedDllPath, overwrite: true);
        if (!string.Equals(Path.GetFullPath(builtPdbPath), Path.GetFullPath(copiedPdbPath), StringComparison.OrdinalIgnoreCase))
            File.Copy(builtPdbPath, copiedPdbPath, overwrite: true);

        var dllBytes = ImmutableArray.Create(File.ReadAllBytes(copiedDllPath));
        var pdbBytes = ImmutableArray.Create(File.ReadAllBytes(copiedPdbPath));

        Guid mvid;
        using (var peReader = new PEReader(dllBytes))
        {
            var metadataReader = peReader.GetMetadataReader();
            mvid = metadataReader.GetGuid(metadataReader.GetModuleDefinition().Mvid);
        }

        _parseOptions = parseOptions ?? CSharpParseOptions.Default;
        var effectiveCompilationOptions = compilationOptions
            ?? new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug);

        var syntaxTrees = new List<SyntaxTree>(sourceContents.Count);
        foreach (var (rawPath, text) in sourceContents.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var fullPath = Path.GetFullPath(rawPath);
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, _parseOptions, path: fullPath, encoding: Encoding.UTF8));
        }

        return FinalizeBaseline(
            projectPath,
            copiedDllPath,
            copiedPdbPath,
            baselineStoreDir,
            dllBytes,
            pdbBytes,
            mvid,
            syntaxTrees,
            referencePaths,
            effectiveCompilationOptions);
    }

    private CSharpBaselineInfo FinalizeBaseline(
        string projectPath,
        string copiedDllPath,
        string copiedPdbPath,
        string baselineStoreDir,
        ImmutableArray<byte> dllBytes,
        ImmutableArray<byte> pdbBytes,
        Guid mvid,
        List<SyntaxTree> syntaxTrees,
        IReadOnlyList<string> referencePaths,
        CSharpCompilationOptions effectiveCompilationOptions)
    {
        var references = BuildMetadataReferences(referencePaths);
        var assemblyName = Path.GetFileNameWithoutExtension(copiedDllPath);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            syntaxTrees,
            references,
            effectiveCompilationOptions);

        DisposeMetadata();
        _moduleMetadata = ModuleMetadata.CreateFromImage(dllBytes);
        _pdbProvider = MetadataReaderProvider.FromPortablePdbImage(pdbBytes);
        _peReader = new PEReader(dllBytes);
        var pdbReader = _pdbProvider.GetMetadataReader();
        var peReader = _peReader;
        var mdReader = peReader.GetMetadataReader();

        _currentBaseline = EmitBaseline.CreateInitialBaseline(
            compilation,
            _moduleMetadata,
            methodHandle => ReadEncMethodDebugInfo(pdbReader, methodHandle),
            methodHandle => ReadLocalSignature(peReader, mdReader, methodHandle),
            hasPortableDebugInformation: true);

        _currentCompilation = compilation;

        var info = new CSharpBaselineInfo(
            Path.GetFullPath(projectPath),
            assemblyName,
            copiedDllPath,
            copiedPdbPath,
            mvid,
            Path.GetFullPath(baselineStoreDir));
        Baseline = info;
        return info;
    }

    public CSharpBaselineInfo CaptureBaseline(
        string projectPath,
        string builtDllPath,
        string builtPdbPath,
        string baselineStoreDir,
        CSharpCompilerInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return CaptureBaseline(
            projectPath,
            builtDllPath,
            builtPdbPath,
            baselineStoreDir,
            inputs.SourceFiles,
            inputs.ReferencePaths,
            inputs.ParseOptions,
            inputs.CompilationOptions);
    }

    public CSharpDeltaResult EmitDelta(
        IReadOnlyDictionary<string, string> updatedSourceContents,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(updatedSourceContents);

        if (Baseline is null || _currentBaseline is null || _currentCompilation is null)
            throw new InvalidOperationException("Baseline must be captured before calling EmitDelta.");

        var sw = Stopwatch.StartNew();

        var oldCompilation = _currentCompilation;
        var newTrees = oldCompilation.SyntaxTrees.ToList();
        var indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < newTrees.Count; i++)
        {
            if (!string.IsNullOrEmpty(newTrees[i].FilePath))
                indexByPath[Path.GetFullPath(newTrees[i].FilePath)] = i;
        }

        foreach (var (rawPath, content) in updatedSourceContents)
        {
            var fullPath = Path.GetFullPath(rawPath);
            var parsed = CSharpSyntaxTree.ParseText(content, _parseOptions, path: fullPath, encoding: Encoding.UTF8);
            if (indexByPath.TryGetValue(fullPath, out var existingIndex))
                newTrees[existingIndex] = parsed;
            else
                newTrees.Add(parsed);
        }

        var newCompilation = oldCompilation.RemoveAllSyntaxTrees().AddSyntaxTrees(newTrees);

        var compileErrors = newCompilation.GetDiagnostics(cancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToArray();
        if (compileErrors.Length > 0)
        {
            sw.Stop();
            return new CSharpDeltaResult(
                Ok: false,
                RestartRequired: false,
                Baseline.AssemblyName,
                Baseline.Mvid,
                MetadataDelta: null,
                IlDelta: null,
                PdbDelta: null,
                UpdatedMethodTokens: [],
                RudeEdits: [],
                CompileSeconds: sw.Elapsed.TotalSeconds,
                Error: string.Join(Environment.NewLine, compileErrors));
        }

        var rudeEdits = new List<string>();
        var edits = new List<SemanticEdit>();
        AnalyzeChanges(oldCompilation, newCompilation, edits, rudeEdits);

        if (rudeEdits.Count > 0)
        {
            sw.Stop();
            return new CSharpDeltaResult(
                Ok: false,
                RestartRequired: true,
                Baseline.AssemblyName,
                Baseline.Mvid,
                MetadataDelta: null,
                IlDelta: null,
                PdbDelta: null,
                UpdatedMethodTokens: [],
                RudeEdits: rudeEdits,
                CompileSeconds: sw.Elapsed.TotalSeconds,
                Error: string.Join(" ", rudeEdits));
        }

        if (edits.Count == 0)
        {
            sw.Stop();
            return new CSharpDeltaResult(
                Ok: true,
                RestartRequired: false,
                Baseline.AssemblyName,
                Baseline.Mvid,
                MetadataDelta: [],
                IlDelta: [],
                PdbDelta: [],
                UpdatedMethodTokens: [],
                RudeEdits: [],
                CompileSeconds: sw.Elapsed.TotalSeconds,
                Error: null);
        }

        using var metadataStream = new MemoryStream();
        using var ilStream = new MemoryStream();
        using var pdbStream = new MemoryStream();

        var addedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var edit in edits)
        {
            if (edit.Kind == SemanticEditKind.Insert && edit.NewSymbol is not null)
                addedSymbols.Add(edit.NewSymbol);
        }

        EmitDifferenceResult emitResult;
        try
        {
            emitResult = newCompilation.EmitDifference(
                _currentBaseline,
                edits,
                addedSymbols.Contains,
                metadataStream,
                ilStream,
                pdbStream,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new CSharpDeltaResult(
                Ok: false,
                RestartRequired: true,
                Baseline.AssemblyName,
                Baseline.Mvid,
                MetadataDelta: null,
                IlDelta: null,
                PdbDelta: null,
                UpdatedMethodTokens: [],
                RudeEdits: [ex.Message],
                CompileSeconds: sw.Elapsed.TotalSeconds,
                Error: $"EmitDifference failed: {ex.Message}");
        }

        if (!emitResult.Success || emitResult.Baseline is null)
        {
            var emitErrors = emitResult.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString())
                .ToArray();
            var errorMessage = emitErrors.Length > 0
                ? string.Join(Environment.NewLine, emitErrors)
                : "EmitDifference failed without diagnostics.";

            sw.Stop();
            return new CSharpDeltaResult(
                Ok: false,
                RestartRequired: true,
                Baseline.AssemblyName,
                Baseline.Mvid,
                MetadataDelta: null,
                IlDelta: null,
                PdbDelta: null,
                UpdatedMethodTokens: [],
                RudeEdits: emitErrors,
                CompileSeconds: sw.Elapsed.TotalSeconds,
                Error: errorMessage);
        }

        _currentBaseline = emitResult.Baseline;
        _currentCompilation = newCompilation;

        var tokens = emitResult.UpdatedMethods
            .Select(static h => MetadataTokens.GetToken(h))
            .Distinct()
            .ToArray();

        sw.Stop();
        return new CSharpDeltaResult(
            Ok: true,
            RestartRequired: false,
            Baseline.AssemblyName,
            Baseline.Mvid,
            metadataStream.ToArray(),
            ilStream.ToArray(),
            pdbStream.ToArray(),
            tokens,
            RudeEdits: [],
            CompileSeconds: sw.Elapsed.TotalSeconds,
            Error: null);
    }

    public static CSharpCompilerInputs ExtractCompilerInputs(
        string projectPath,
        string configuration = "Debug",
        TimeSpan? timeout = null)
    {
        var (fullProjectPath, effectiveTimeout, psi) = BuildCompilerInspectionStartInfo(projectPath, configuration, timeout);

        using var process = ChildProcess.StartWithoutInput(psi)
            ?? throw new SubcoreException("Failed to start 'dotnet msbuild' for C# hot-reload inspection.");

        var stdoutBuilder = new StringBuilder();
        var stderrBuilder = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                stdoutBuilder.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                stderrBuilder.AppendLine(e.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timeoutMs = (int)Math.Clamp(effectiveTimeout.TotalMilliseconds, 1000, int.MaxValue);
        if (!process.WaitForExit(timeoutMs))
        {
            TryKillProcessTree(process);
            throw new SubcoreException($"MSBuild compiler inspection timed out after {effectiveTimeout.TotalSeconds:F0}s for '{Path.GetFileName(fullProjectPath)}'.");
        }

        // Parameterless WaitForExit drains asynchronous stdout/stderr callbacks.
        process.WaitForExit();
        return ParseExtractedCompilerInputs(fullProjectPath, process.ExitCode, stdoutBuilder.ToString(), stderrBuilder.ToString());
    }

    public static async Task<CSharpCompilerInputs> ExtractCompilerInputsAsync(
        string projectPath,
        string configuration = "Debug",
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (fullProjectPath, effectiveTimeout, psi) = BuildCompilerInspectionStartInfo(projectPath, configuration, timeout);

        using var process = ChildProcess.StartWithoutInput(psi)
            ?? throw new SubcoreException("Failed to start 'dotnet msbuild' for C# hot-reload inspection.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            throw new SubcoreException($"MSBuild compiler inspection timed out after {effectiveTimeout.TotalSeconds:F0}s for '{Path.GetFileName(fullProjectPath)}'.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return ParseExtractedCompilerInputs(fullProjectPath, process.ExitCode, stdout, stderr);
    }

    private static (string FullProjectPath, TimeSpan Timeout, ProcessStartInfo StartInfo) BuildCompilerInspectionStartInfo(
        string projectPath,
        string configuration,
        TimeSpan? timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        var fullProjectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(fullProjectPath))
            throw new FileNotFoundException($"Project file not found: '{fullProjectPath}'.", fullProjectPath);

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(fullProjectPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("msbuild");
        psi.ArgumentList.Add(fullProjectPath);
        psi.ArgumentList.Add("/t:ResolveReferences;FindReferenceAssembliesForReferences;CoreCompile");
        psi.ArgumentList.Add($"/p:Configuration={configuration}");
        psi.ArgumentList.Add("/p:DesignTimeBuild=true");
        psi.ArgumentList.Add("/p:SkipCompilerExecution=true");
        psi.ArgumentList.Add("/p:ProvideCommandLineArgs=true");
        psi.ArgumentList.Add("/p:BuildingProject=false");
        psi.ArgumentList.Add("/p:DebugType=portable");
        psi.ArgumentList.Add("/p:ProduceReferenceAssembly=false");
        psi.ArgumentList.Add("-getItem:CscCommandLineArgs");
        return (fullProjectPath, effectiveTimeout, psi);
    }

    private static CSharpCompilerInputs ParseExtractedCompilerInputs(
        string fullProjectPath,
        int exitCode,
        string stdout,
        string stderr)
    {
        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            var firstLine = detail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
                ?? $"exit code {exitCode}";
            throw new SubcoreException($"MSBuild compiler inspection failed (exit {exitCode}): {firstLine}");
        }

        var projectDir = Path.GetDirectoryName(fullProjectPath)!;
        var parsed = TryParseCscCommandLineArgsJson(stdout, projectDir)
            ?? ParseCscCommandLineArgs(stdout, projectDir);

        if (parsed.ReferencePaths.Count == 0)
            throw new SubcoreException($"MSBuild returned no compiler references for '{Path.GetFileName(fullProjectPath)}'.");

        return parsed;
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
        }
    }

    public static CSharpCompilerInputs ParseCscCommandLineArgs(string msbuildDiagOutput, string projectDir)
    {
        var tokens = new List<string>();
        foreach (var rawLine in msbuildDiagOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            var idx = line.IndexOf("csc.dll", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                idx = line.IndexOf("csc.exe", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                continue;

            var afterCompiler = idx + 7;
            while (afterCompiler < line.Length && (line[afterCompiler] == '"' || line[afterCompiler] == '\''))
                afterCompiler++;

            var argsPart = line[afterCompiler..].Trim();
            tokens.AddRange(SplitCommandLineArgs(argsPart));
        }

        return ParseCscArgTokens(tokens, projectDir);
    }

    internal static CSharpCompilerInputs? TryParseCscCommandLineArgsJson(string msbuildJsonOutput, string projectDir)
    {
        var trimmed = msbuildJsonOutput.Trim();
        var jsonStart = trimmed.IndexOf('{');
        if (jsonStart < 0)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(trimmed[jsonStart..]);
            if (!doc.RootElement.TryGetProperty("Items", out var items)
                || !items.TryGetProperty("CscCommandLineArgs", out var argsEl)
                || argsEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var tokens = new List<string>();
            foreach (var entry in argsEl.EnumerateArray())
            {
                if (entry.TryGetProperty("Identity", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                {
                    var identity = idEl.GetString();
                    if (!string.IsNullOrWhiteSpace(identity))
                        tokens.Add(identity);
                }
            }

            return ParseCscArgTokens(tokens, projectDir);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CSharpCompilerInputs ParseCscArgTokens(IEnumerable<string> tokens, string projectDir)
    {
        var sources = new List<string>();
        var references = new List<string>();
        var defines = new List<string>();
        var langVersion = LanguageVersion.Default;
        var allowUnsafe = false;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.Trim();
            if (token.Length == 0)
                continue;

            if (token.StartsWith("/reference:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-reference:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("/r:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-r:", StringComparison.OrdinalIgnoreCase))
            {
                var colonIdx = token.IndexOf(':');
                var refPath = token[(colonIdx + 1)..].Trim('"');
                if (!string.IsNullOrWhiteSpace(refPath))
                    references.Add(Path.GetFullPath(refPath, projectDir));
            }
            else if (token.StartsWith("/define:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-define:", StringComparison.OrdinalIgnoreCase))
            {
                var colonIdx = token.IndexOf(':');
                var symbols = token[(colonIdx + 1)..].Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                defines.AddRange(symbols);
            }
            else if (token.StartsWith("/langversion:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-langversion:", StringComparison.OrdinalIgnoreCase))
            {
                var colonIdx = token.IndexOf(':');
                LanguageVersionFacts.TryParse(token[(colonIdx + 1)..], out langVersion);
            }
            else if (token.Equals("/unsafe", StringComparison.OrdinalIgnoreCase)
                || token.Equals("-unsafe", StringComparison.OrdinalIgnoreCase)
                || token.Equals("/unsafe+", StringComparison.OrdinalIgnoreCase)
                || token.Equals("-unsafe+", StringComparison.OrdinalIgnoreCase))
            {
                allowUnsafe = true;
            }
            else if (!token.StartsWith('/') && !token.StartsWith('-')
                && token.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                sources.Add(Path.GetFullPath(token.Trim('"'), projectDir));
            }
        }

        var parseOptions = CSharpParseOptions.Default
            .WithLanguageVersion(langVersion)
            .WithPreprocessorSymbols(defines.Distinct(StringComparer.Ordinal));

        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug,
            allowUnsafe: allowUnsafe);

        return new CSharpCompilerInputs(
            sources.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            references.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            parseOptions,
            compilationOptions);
    }

    private static IEnumerable<string> SplitCommandLineArgs(string commandLine)
    {
        var sb = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in commandLine)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (sb.Length > 0)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }

                continue;
            }

            sb.Append(ch);
        }

        if (sb.Length > 0)
            yield return sb.ToString();
    }

    private static void AnalyzeChanges(
        CSharpCompilation oldCompilation,
        CSharpCompilation newCompilation,
        List<SemanticEdit> edits,
        List<string> rudeEdits)
    {
        var oldTypes = CollectNamedTypes(oldCompilation.Assembly.GlobalNamespace);
        var newTypes = CollectNamedTypes(newCompilation.Assembly.GlobalNamespace);

        foreach (var (key, oldType) in oldTypes)
        {
            if (!newTypes.ContainsKey(key))
                rudeEdits.Add($"Removed type requires restart: {oldType.ToDisplayString()}");
        }

        foreach (var (key, newType) in newTypes)
        {
            if (!oldTypes.TryGetValue(key, out var oldType))
            {
                edits.Add(new SemanticEdit(SemanticEditKind.Insert, oldSymbol: null, newSymbol: newType));
                continue;
            }

            if (oldType.TypeKind != newType.TypeKind)
            {
                rudeEdits.Add($"Changed type kind requires restart: {newType.ToDisplayString()}");
                continue;
            }

            var oldBase = oldType.BaseType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var newBase = newType.BaseType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (!string.Equals(oldBase, newBase, StringComparison.Ordinal)
                || !InterfaceListsEqual(oldType.Interfaces, newType.Interfaces))
            {
                rudeEdits.Add($"Changed base type or interface list requires restart: {newType.ToDisplayString()}");
                continue;
            }

            if (!HarmonyAttributesEqual(oldType, newType))
            {
                rudeEdits.Add($"Changed Harmony attribute on type requires restart: {newType.ToDisplayString()}");
                continue;
            }

            AnalyzeTypeMembers(oldType, newType, edits, rudeEdits);
        }
    }

    private static void AnalyzeTypeMembers(
        INamedTypeSymbol oldType,
        INamedTypeSymbol newType,
        List<SemanticEdit> edits,
        List<string> rudeEdits)
    {
        var oldMembers = oldType.GetMembers()
            .Where(static m => !m.IsImplicitlyDeclared
                && m is not INamedTypeSymbol
                && m is not IMethodSymbol { AssociatedSymbol: IPropertySymbol or IEventSymbol })
            .ToDictionary(GetMemberKey, StringComparer.Ordinal);

        var newMembers = newType.GetMembers()
            .Where(static m => !m.IsImplicitlyDeclared
                && m is not INamedTypeSymbol
                && m is not IMethodSymbol { AssociatedSymbol: IPropertySymbol or IEventSymbol })
            .ToDictionary(GetMemberKey, StringComparer.Ordinal);

        foreach (var (key, oldMember) in oldMembers)
        {
            if (!newMembers.ContainsKey(key))
                rudeEdits.Add($"Removed member requires restart: {oldMember.ToDisplayString()}");
        }

        foreach (var (key, newMember) in newMembers)
        {
            if (!oldMembers.TryGetValue(key, out var oldMember))
            {
                if (newMember is IMethodSymbol { MethodKind: MethodKind.StaticConstructor })
                {
                    rudeEdits.Add($"Changed static initializer is not re-run by hot reload; restart required: {newMember.ToDisplayString()}");
                    continue;
                }

                if (newMember is IFieldSymbol { IsStatic: true } field && HasFieldInitializer(field))
                {
                    rudeEdits.Add($"Changed static initializer is not re-run by hot reload; restart required: {field.ToDisplayString()}");
                    continue;
                }

                edits.Add(new SemanticEdit(SemanticEditKind.Insert, oldSymbol: null, newSymbol: newMember));
                continue;
            }

            if (newMember is IFieldSymbol newField && oldMember is IFieldSymbol oldField)
            {
                if (oldField.IsStatic != newField.IsStatic)
                {
                    rudeEdits.Add($"Changing field static modifier requires restart: {newField.ToDisplayString()}");
                    continue;
                }

                if (oldField.IsConst != newField.IsConst
                    || (oldField.IsConst && !Equals(oldField.ConstantValue, newField.ConstantValue)))
                {
                    rudeEdits.Add($"Changing const field requires restart: {newField.ToDisplayString()}");
                    continue;
                }

                var oldFieldType = oldField.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var newFieldType = newField.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (!string.Equals(oldFieldType, newFieldType, StringComparison.Ordinal))
                {
                    rudeEdits.Add($"Changing field type requires restart: {newField.ToDisplayString()}");
                    continue;
                }

                if (newField.IsStatic && !FieldInitializerSyntaxEquals(oldField, newField))
                {
                    rudeEdits.Add($"Changed static initializer is not re-run by hot reload; restart required: {newField.ToDisplayString()}");
                }

                continue;
            }

            if (newMember is IMethodSymbol newMethod && oldMember is IMethodSymbol oldMethod)
            {
                if (MethodSyntaxEquals(oldMethod, newMethod))
                    continue;

                if (newMethod.MethodKind == MethodKind.StaticConstructor)
                {
                    rudeEdits.Add($"Changed static initializer is not re-run by hot reload; restart required: {newMethod.ToDisplayString()}");
                    continue;
                }

                if (!MethodSignatureCompatible(oldMethod, newMethod))
                {
                    rudeEdits.Add($"Changed method signature requires restart: {newMethod.ToDisplayString()}");
                    continue;
                }

                if (!HarmonyAttributesEqual(oldMethod, newMethod)
                    || (IsHarmonyPatchMethod(oldMethod, oldType) && !ParameterNamesEqual(oldMethod, newMethod)))
                {
                    rudeEdits.Add($"Changed Harmony patch signature or attribute requires restart: {newMethod.ToDisplayString()}");
                    continue;
                }

                var syntaxMap = BuildSyntaxMap(oldMethod, newMethod);
                edits.Add(new SemanticEdit(SemanticEditKind.Update, oldMethod, newMethod, syntaxMap));
            }
            else if (newMember is IPropertySymbol newProp && oldMember is IPropertySymbol oldProp)
            {
                var oldPropType = oldProp.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var newPropType = newProp.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (oldProp.IsStatic != newProp.IsStatic
                    || !string.Equals(oldPropType, newPropType, StringComparison.Ordinal)
                    || (oldProp.GetMethod is null) != (newProp.GetMethod is null)
                    || (oldProp.SetMethod is null) != (newProp.SetMethod is null))
                {
                    rudeEdits.Add($"Changed property signature requires restart: {newProp.ToDisplayString()}");
                    continue;
                }

                if (newProp.GetMethod is not null && oldProp.GetMethod is not null
                    && !MethodSyntaxEquals(oldProp.GetMethod, newProp.GetMethod))
                {
                    edits.Add(new SemanticEdit(
                        SemanticEditKind.Update,
                        oldProp.GetMethod,
                        newProp.GetMethod,
                        BuildSyntaxMap(oldProp.GetMethod, newProp.GetMethod)));
                }

                if (newProp.SetMethod is not null && oldProp.SetMethod is not null
                    && !MethodSyntaxEquals(oldProp.SetMethod, newProp.SetMethod))
                {
                    edits.Add(new SemanticEdit(
                        SemanticEditKind.Update,
                        oldProp.SetMethod,
                        newProp.SetMethod,
                        BuildSyntaxMap(oldProp.SetMethod, newProp.SetMethod)));
                }
            }
        }
    }

    private static Dictionary<string, INamedTypeSymbol> CollectNamedTypes(INamespaceSymbol root)
    {
        var result = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
        VisitNamespace(root, result);
        return result;
    }

    private static void VisitNamespace(INamespaceSymbol ns, Dictionary<string, INamedTypeSymbol> result)
    {
        foreach (var type in ns.GetTypeMembers())
            VisitType(type, result);

        foreach (var childNs in ns.GetNamespaceMembers())
            VisitNamespace(childNs, result);
    }

    private static void VisitType(INamedTypeSymbol type, Dictionary<string, INamedTypeSymbol> result)
    {
        result[type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "`" + type.Arity] = type;
        foreach (var nested in type.GetTypeMembers())
            VisitType(nested, result);
    }

    private static string GetMemberKey(ISymbol member) => member switch
    {
        IMethodSymbol m when m.MethodKind == MethodKind.Conversion =>
            $"M:{m.Name}`{m.Arity}({FormatParameterKeys(m.Parameters)})->{m.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}",
        IMethodSymbol m =>
            $"M:{m.Name}`{m.Arity}({FormatParameterKeys(m.Parameters)})",
        IPropertySymbol p =>
            $"P:{p.Name}[{FormatParameterKeys(p.Parameters)}]",
        IFieldSymbol f => $"F:{f.Name}",
        IEventSymbol e => $"E:{e.Name}",
        _ => $"{member.Kind}:{member.Name}",
    };

    private static string FormatParameterKeys(ImmutableArray<IParameterSymbol> parameters) =>
        string.Join(",", parameters.Select(static p =>
        {
            var type = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return p.RefKind == RefKind.None ? type : $"{p.RefKind} {type}";
        }));

    private static bool InterfaceListsEqual(ImmutableArray<INamedTypeSymbol> left, ImmutableArray<INamedTypeSymbol> right)
    {
        if (left.Length != right.Length)
            return false;

        for (var i = 0; i < left.Length; i++)
        {
            var leftName = left[i].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var rightName = right[i].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (!string.Equals(leftName, rightName, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool HasFieldInitializer(IFieldSymbol field)
    {
        foreach (var syntaxRef in field.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is VariableDeclaratorSyntax { Initializer: not null })
                return true;
        }

        return false;
    }

    private static bool FieldInitializerSyntaxEquals(IFieldSymbol oldField, IFieldSymbol newField)
    {
        var oldInit = oldField.DeclaringSyntaxReferences
            .Select(static r => (r.GetSyntax() as VariableDeclaratorSyntax)?.Initializer?.ToFullString())
            .FirstOrDefault();
        var newInit = newField.DeclaringSyntaxReferences
            .Select(static r => (r.GetSyntax() as VariableDeclaratorSyntax)?.Initializer?.ToFullString())
            .FirstOrDefault();

        return string.Equals(oldInit, newInit, StringComparison.Ordinal);
    }

    private static bool MethodSyntaxEquals(IMethodSymbol oldMethod, IMethodSymbol newMethod)
    {
        var oldSyntax = oldMethod.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var newSyntax = newMethod.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (oldSyntax is null || newSyntax is null)
            return false;

        return SyntaxFactory.AreEquivalent(oldSyntax, newSyntax);
    }

    private static bool MethodSignatureCompatible(IMethodSymbol oldMethod, IMethodSymbol newMethod)
    {
        if (oldMethod.IsStatic != newMethod.IsStatic
            || oldMethod.IsVirtual != newMethod.IsVirtual
            || oldMethod.IsOverride != newMethod.IsOverride
            || oldMethod.IsAbstract != newMethod.IsAbstract
            || oldMethod.DeclaredAccessibility != newMethod.DeclaredAccessibility)
        {
            return false;
        }

        var oldRet = oldMethod.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var newRet = newMethod.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (!string.Equals(oldRet, newRet, StringComparison.Ordinal))
            return false;

        if (oldMethod.Parameters.Length != newMethod.Parameters.Length)
            return false;

        for (var i = 0; i < oldMethod.Parameters.Length; i++)
        {
            if (oldMethod.Parameters[i].RefKind != newMethod.Parameters[i].RefKind)
                return false;
        }

        return true;
    }

    private static bool ParameterNamesEqual(IMethodSymbol oldMethod, IMethodSymbol newMethod)
    {
        if (oldMethod.Parameters.Length != newMethod.Parameters.Length)
            return false;

        for (var i = 0; i < oldMethod.Parameters.Length; i++)
        {
            if (!string.Equals(oldMethod.Parameters[i].Name, newMethod.Parameters[i].Name, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool IsHarmonyPatchMethod(IMethodSymbol method, INamedTypeSymbol containingType)
    {
        if (HasHarmonyAttribute(method) || HasHarmonyAttribute(containingType))
            return true;

        return method.Name is "Prefix" or "Postfix" or "Transpiler" or "Finalizer" or "Prepare" or "TargetMethod" or "TargetMethods"
            && method.Parameters.Any(static p => p.Name.StartsWith("__", StringComparison.Ordinal));
    }

    private static bool HasHarmonyAttribute(ISymbol symbol) =>
        GetHarmonyAttributeTexts(symbol).Length > 0;

    private static bool HarmonyAttributesEqual(ISymbol oldSymbol, ISymbol newSymbol)
    {
        var oldAttrs = GetHarmonyAttributeTexts(oldSymbol);
        var newAttrs = GetHarmonyAttributeTexts(newSymbol);
        if (oldAttrs.Length != newAttrs.Length)
            return false;

        for (var i = 0; i < oldAttrs.Length; i++)
        {
            if (!string.Equals(oldAttrs[i], newAttrs[i], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static string[] GetHarmonyAttributeTexts(ISymbol symbol)
    {
        var list = new List<string>();
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            var syntax = syntaxRef.GetSyntax();
            var attrLists = syntax switch
            {
                MemberDeclarationSyntax member => member.AttributeLists,
                _ => default,
            };

            foreach (var attrList in attrLists)
            {
                foreach (var attr in attrList.Attributes)
                {
                    var name = attr.Name.ToString();
                    if (name.Contains("Harmony", StringComparison.Ordinal))
                        list.Add(attr.NormalizeWhitespace().ToFullString());
                }
            }
        }

        list.Sort(StringComparer.Ordinal);
        return [.. list];
    }

    private static Func<SyntaxNode, SyntaxNode?>? BuildSyntaxMap(IMethodSymbol oldMethod, IMethodSymbol newMethod)
    {
        var oldRoot = oldMethod.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var newRoot = newMethod.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (oldRoot is null || newRoot is null)
            return null;

        var oldLambdas = oldRoot.DescendantNodes().Where(static n => n is AnonymousFunctionExpressionSyntax).ToList();
        var newLambdas = newRoot.DescendantNodes().Where(static n => n is AnonymousFunctionExpressionSyntax).ToList();

        var map = new Dictionary<SyntaxNode, SyntaxNode>();
        var pairCount = Math.Min(oldLambdas.Count, newLambdas.Count);
        for (var i = 0; i < pairCount; i++)
            map[newLambdas[i]] = oldLambdas[i];

        return node => map.TryGetValue(node, out var oldNode) ? oldNode : null;
    }

    private static IReadOnlyList<MetadataReference> BuildMetadataReferences(IReadOnlyList<string> referencePaths)
    {
        var refs = new List<MetadataReference>(referencePaths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in referencePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var fullPath = Path.GetFullPath(path);
            if (!seen.Add(fullPath) || !File.Exists(fullPath))
                continue;

            refs.Add(MetadataReference.CreateFromFile(fullPath));
        }

        return refs;
    }

    private static EditAndContinueMethodDebugInformation ReadEncMethodDebugInfo(
        MetadataReader pdbReader,
        MethodDefinitionHandle methodHandle)
    {
        var localSlots = ImmutableArray<byte>.Empty;
        var lambdas = ImmutableArray<byte>.Empty;
        var stateMachineStates = ImmutableArray<byte>.Empty;

        foreach (var cdiHandle in pdbReader.GetCustomDebugInformation(methodHandle))
        {
            var cdi = pdbReader.GetCustomDebugInformation(cdiHandle);
            var kind = pdbReader.GetGuid(cdi.Kind);

            if (kind == EncLocalSlotMapGuid)
                localSlots = pdbReader.GetBlobContent(cdi.Value);
            else if (kind == EncLambdaAndClosureMapGuid)
                lambdas = pdbReader.GetBlobContent(cdi.Value);
            else if (kind == EncStateMachineStateMapGuid)
                stateMachineStates = pdbReader.GetBlobContent(cdi.Value);
        }

        return EditAndContinueMethodDebugInformation.Create(localSlots, lambdas, stateMachineStates);
    }

    private static StandaloneSignatureHandle ReadLocalSignature(
        PEReader peReader,
        MetadataReader mdReader,
        MethodDefinitionHandle methodHandle)
    {
        var methodDef = mdReader.GetMethodDefinition(methodHandle);
        if (methodDef.RelativeVirtualAddress == 0)
            return default;

        var body = peReader.GetMethodBody(methodDef.RelativeVirtualAddress);
        return body.LocalSignature;
    }

    private void DisposeMetadata()
    {
        _peReader?.Dispose();
        _peReader = null;
        _pdbProvider?.Dispose();
        _pdbProvider = null;
        _moduleMetadata?.Dispose();
        _moduleMetadata = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DisposeMetadata();
        _currentBaseline = null;
        _currentCompilation = null;
    }
}
