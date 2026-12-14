using Microsoft.CodeAnalysis.CSharp;

namespace Subcore.Core.HotReload;

/// <summary>Captured baseline DLL/PDB metadata for an active mod assembly.</summary>
public sealed record CSharpBaselineInfo(
    string ProjectPath,
    string AssemblyName,
    string BaselineDllPath,
    string BaselinePdbPath,
    Guid Mvid,
    string BaselineDir);

/// <summary>Result of compiling a C# Edit-and-Continue delta against the active baseline.</summary>
public sealed record CSharpDeltaResult(
    bool Ok,
    bool RestartRequired,
    string AssemblyName,
    Guid ExpectedMvid,
    byte[]? MetadataDelta,
    byte[]? IlDelta,
    byte[]? PdbDelta,
    IReadOnlyList<int> UpdatedMethodTokens,
    IReadOnlyList<string> RudeEdits,
    double CompileSeconds,
    string? Error);

/// <summary>Compiler inputs extracted from MSBuild <c>CscCommandLineArgs</c> or constructed directly.</summary>
public sealed record CSharpCompilerInputs(
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<string> ReferencePaths,
    CSharpParseOptions ParseOptions,
    CSharpCompilationOptions CompilationOptions);
