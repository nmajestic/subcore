using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Defs;
using Subcore.Core.Mods;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

internal static class ModDefsAndHarmonyLinter
{
    internal static void CheckDefs(
        string root,
        ModRepo? mod,
        string packageId,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        foreach (var file in ModLinter.FindContentXmlFiles(root, activeFolders, "Defs"))
            ValidateXmlWellFormed(root, file, "defs", "invalid_def_xml", issues);

        if (options.DefDatabase is null || options.SourceIndex is null)
            return;

        var report = DefQueryService.CheckDefs(
            options.DefDatabase,
            options.SourceIndex,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId,
            root,
            options.IncludeMods);

        foreach (var group in report.Files)
        {
            foreach (var err in group.Errors)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "defs",
                    err.Code,
                    err.Message,
                    ModLinter.ToRelativeOrOriginal(root, err.File),
                    err.Line > 0 ? err.Line : null,
                    err.Fix));
            }

            foreach (var warn in group.Warnings)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "defs",
                    warn.Code,
                    warn.Message,
                    ModLinter.ToRelativeOrOriginal(root, warn.File),
                    warn.Line > 0 ? warn.Line : null,
                    warn.Fix));
            }
        }
    }

    internal static void CheckPatches(
        string root,
        ModRepo? mod,
        string packageId,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        foreach (var file in ModLinter.FindContentXmlFiles(root, activeFolders, "Patches"))
            ValidateXmlWellFormed(root, file, "patches", "invalid_patch_xml", issues);

        if (options.DefDatabase is null)
            return;

        var engine = options.PatchApplicator as PatchEngine ?? new PatchEngine();
        var modName = mod?.Name ?? (string.IsNullOrWhiteSpace(packageId) ? Path.GetFileName(root) : packageId);
        var report = DefQueryService.TestPatches(
            options.DefDatabase,
            engine,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId,
            modName,
            root,
            singlePatchFilePath: null,
            includeMods: options.IncludeMods);

        foreach (var fileReport in report.Files)
        {
            var rel = ModLinter.ToRelativeOrOriginal(root, fileReport.SourceFile);
            foreach (var warn in fileReport.Warnings)
            {
                issues.Add(new LintIssue(LintSeverity.Warning, "patches", "patch_warning", warn, rel));
            }

            foreach (var op in fileReport.Operations)
            {
                if (op.Status == PatchOperationStatus.Failed)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "patches",
                        "patch_operation_failed",
                        $"{op.OperationType} (op #{op.OperationIndex}) failed for xpath '{op.XPath}'.",
                        rel,
                        FixHint: "Verify the XPath matches target defs."));
                }
                else if (op.Status == PatchOperationStatus.Unsupported)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "patches",
                        "patch_operation_unsupported",
                        $"{op.OperationType} (op #{op.OperationIndex}) is not supported by dry-run.",
                        rel));
                }

                foreach (var warn in op.Warnings)
                {
                    issues.Add(new LintIssue(LintSeverity.Warning, "patches", "patch_operation_warning", warn, rel));
                }
            }
        }
    }

    internal static void CheckHarmony(string root, string packageId, ModLintOptions options, List<LintIssue> issues)
    {
        if (options.SourceIndex is null)
            return;

        var report = HarmonyPatchChecker.CheckMod(
            options.SourceIndex,
            root,
            options.GameDir,
            string.IsNullOrWhiteSpace(packageId) ? null : packageId);

        foreach (var warn in report.ScanWarnings)
            issues.Add(new LintIssue(LintSeverity.Warning, "harmony", "harmony_scan_warning", warn));

        foreach (var obsolete in report.ObsoleteApiCalls)
        {
            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "harmony",
                "obsolete_harmony_api",
                $"{obsolete.CallerMethodId} calls obsolete Harmony API '{obsolete.CalledApi}'.",
                obsolete.AssemblyName,
                FixHint: obsolete.Recommendation));
        }

        foreach (var item in report.Items)
        {
            var asmRel = ModLinter.ToRelativeOrOriginal(root, item.Patch.AssemblyPath);
            foreach (var err in item.Errors)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "harmony",
                    "harmony_patch_error",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {err}",
                    asmRel));
            }

            foreach (var warn in item.Warnings)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "harmony",
                    "harmony_patch_warning",
                    $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {warn}",
                    asmRel));
            }
        }
    }

    private static void ValidateXmlWellFormed(string root, string filePath, string area, string code, List<LintIssue> issues)
    {
        try
        {
            XDocument.Load(filePath, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            var rel = Path.GetRelativePath(root, filePath).Replace('\\', '/');
            issues.Add(new LintIssue(
                LintSeverity.Error,
                area,
                code,
                $"Malformed XML in '{rel}': {ex.Message}",
                rel,
                ex.LineNumber,
                "Fix the XML syntax error."));
        }
    }
}
