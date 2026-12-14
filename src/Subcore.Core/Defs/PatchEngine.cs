using System.Collections;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Subcore.Core.Defs;

/// <summary>
/// Executes and dry-runs RimWorld 1.7 XML <c>PatchOperation</c> files against raw <c>&lt;Defs&gt;</c> XML,
/// preserving top-level def key annotations and stamping <see cref="AppliedPatchNote"/> provenance.
/// </summary>
public sealed class PatchEngine : IPatchApplicator
{
    private const int MaxSnippetLines = 20;
    private const int BroadMatchWarningThreshold = 20;

    private sealed record ExecutionContext(
        XDocument Document,
        DefPatchFileRow File,
        int OperationIndex,
        HashSet<string> ActivePackageIds,
        HashSet<string> ActiveModNames,
        bool CaptureSnippets,
        List<AppliedPatchNote> AppliedNotes);

    public XDocument ApplyPatches(
        XDocument rawDefsDocument,
        IReadOnlyList<DefPatchFileRow> patchFiles,
        IReadOnlySet<string> activePackageIds,
        IReadOnlySet<string> activeModNames,
        out IReadOnlyList<AppliedPatchNote> appliedNotes)
    {
        ArgumentNullException.ThrowIfNull(rawDefsDocument);
        ArgumentNullException.ThrowIfNull(patchFiles);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentNullException.ThrowIfNull(activeModNames);

        var doc = CloneDocumentPreservingAnnotations(rawDefsDocument);
        var pkgSet = new HashSet<string>(activePackageIds, StringComparer.OrdinalIgnoreCase);
        var modNameSet = new HashSet<string>(activeModNames, StringComparer.OrdinalIgnoreCase);
        var notes = new List<AppliedPatchNote>();

        foreach (var file in patchFiles)
        {
            ExecutePatchFile(doc, file, pkgSet, modNameSet, captureSnippets: false, notes);
        }

        appliedNotes = notes;
        return doc;
    }

    public PatchDryRunReport DryRun(
        XDocument rawDefsDocument,
        IReadOnlyList<DefPatchFileRow> earlierPatches,
        IReadOnlyList<DefPatchFileRow> targetPatches,
        string targetMod,
        IReadOnlySet<string> activePackageIds,
        IReadOnlySet<string> activeModNames)
    {
        ArgumentNullException.ThrowIfNull(rawDefsDocument);
        ArgumentNullException.ThrowIfNull(earlierPatches);
        ArgumentNullException.ThrowIfNull(targetPatches);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetMod);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentNullException.ThrowIfNull(activeModNames);

        var doc = CloneDocumentPreservingAnnotations(rawDefsDocument);
        var pkgSet = new HashSet<string>(activePackageIds, StringComparer.OrdinalIgnoreCase);
        var modNameSet = new HashSet<string>(activeModNames, StringComparer.OrdinalIgnoreCase);
        var notes = new List<AppliedPatchNote>();

        foreach (var earlier in earlierPatches)
        {
            ExecutePatchFile(doc, earlier, pkgSet, modNameSet, captureSnippets: false, notes);
        }

        var fileReports = new List<PatchFileReport>(targetPatches.Count);
        foreach (var target in targetPatches)
        {
            fileReports.Add(ExecutePatchFile(doc, target, pkgSet, modNameSet, captureSnippets: true, notes));
        }

        var totalOps = fileReports.Sum(f => f.Operations.Count);
        var succeededOps = fileReports.Sum(f => f.SucceededCount);
        var failedOps = fileReports.Sum(f => f.FailedCount);
        var skippedOps = fileReports.Sum(f => f.SkippedCount);
        var unsupportedOps = fileReports.Sum(f => f.UnsupportedCount);
        var allOk = fileReports.All(f => f.Ok);

        return new PatchDryRunReport(
            allOk,
            targetMod,
            fileReports.Count,
            totalOps,
            succeededOps,
            failedOps,
            skippedOps,
            unsupportedOps,
            fileReports);
    }

    public PatchDryRunReport DryRunSingleFile(
        XDocument rawDefsDocument,
        IReadOnlyList<DefPatchFileRow> earlierPatches,
        string patchFilePath,
        string targetMod,
        string targetModName,
        IReadOnlySet<string> activePackageIds,
        IReadOnlySet<string> activeModNames)
    {
        ArgumentNullException.ThrowIfNull(rawDefsDocument);
        ArgumentNullException.ThrowIfNull(earlierPatches);
        ArgumentException.ThrowIfNullOrWhiteSpace(patchFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetMod);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetModName);
        ArgumentNullException.ThrowIfNull(activePackageIds);
        ArgumentNullException.ThrowIfNull(activeModNames);

        var fullPath = Path.GetFullPath(patchFilePath);
        var rawXml = File.ReadAllText(fullPath);
        var normalizedSource = patchFilePath.Replace('\\', '/');
        var patchRow = new DefPatchFileRow(
            $"{targetMod}|{normalizedSource}",
            targetMod,
            targetModName,
            normalizedSource,
            fullPath,
            rawXml);

        return DryRun(rawDefsDocument, earlierPatches, [patchRow], targetMod, activePackageIds, activeModNames);
    }

    private static PatchFileReport ExecutePatchFile(
        XDocument doc,
        DefPatchFileRow file,
        HashSet<string> activePackageIds,
        HashSet<string> activeModNames,
        bool captureSnippets,
        List<AppliedPatchNote> appliedNotes)
    {
        var fileWarnings = new List<string>();
        XDocument patchDoc;
        try
        {
            patchDoc = XDocument.Parse(file.RawXml);
        }
        catch (XmlException ex)
        {
            fileWarnings.Add($"Invalid patch XML '{file.SourceFile}': {ex.Message}");
            return new PatchFileReport(
                file.ModPackageId,
                file.ModName,
                file.SourceFile,
                Ok: false,
                0,
                0,
                0,
                0,
                [],
                fileWarnings);
        }

        if (patchDoc.Root is null || !patchDoc.Root.Name.LocalName.Equals("Patch", StringComparison.Ordinal))
        {
            fileWarnings.Add($"Patch file '{file.SourceFile}' root element is not <Patch>.");
            return new PatchFileReport(
                file.ModPackageId,
                file.ModName,
                file.SourceFile,
                Ok: false,
                0,
                0,
                0,
                0,
                [],
                fileWarnings);
        }

        var opReports = new List<PatchOperationReport>();
        var opIndex = 0;
        foreach (var opEl in patchDoc.Root.Elements("Operation"))
        {
            var ctx = new ExecutionContext(
                doc,
                file,
                opIndex,
                activePackageIds,
                activeModNames,
                captureSnippets,
                appliedNotes);

            opReports.Add(ExecuteOperation(opEl, ctx));
            opIndex++;
        }

        var succeeded = opReports.Count(r => r.Status == PatchOperationStatus.Succeeded);
        var failed = opReports.Count(r => r.Status == PatchOperationStatus.Failed);
        var skipped = opReports.Count(r => r.Status == PatchOperationStatus.Skipped);
        var unsupported = opReports.Count(r => r.Status == PatchOperationStatus.Unsupported);

        return new PatchFileReport(
            file.ModPackageId,
            file.ModName,
            file.SourceFile,
            Ok: failed == 0,
            succeeded,
            failed,
            skipped,
            unsupported,
            opReports,
            fileWarnings);
    }

    private static PatchOperationReport ExecuteOperation(XElement opEl, ExecutionContext ctx)
    {
        var warnings = new List<string>();
        var rawClass = opEl.Attribute("Class")?.Value?.Trim();
        var opType = NormalizeOperationClass(rawClass);
        var xpath = TrimOrNull(opEl.Element("xpath")?.Value);
        var successMode = ReadSuccessMode(opEl, warnings);

        if (!CheckMayRequire(opEl, ctx.ActivePackageIds))
        {
            warnings.Add("Skipped: MayRequire/MayRequireAnyOf condition not met.");
            return new PatchOperationReport(
                ctx.OperationIndex,
                string.IsNullOrEmpty(opType) ? "Unknown" : opType,
                xpath,
                successMode,
                PatchOperationStatus.Skipped,
                0,
                null,
                null,
                [],
                warnings);
        }

        if (string.IsNullOrWhiteSpace(opType))
        {
            warnings.Add("Missing Class attribute on patch operation.");
            return new PatchOperationReport(
                ctx.OperationIndex,
                "Unknown",
                xpath,
                successMode,
                PatchOperationStatus.Failed,
                0,
                null,
                null,
                [],
                warnings);
        }

        return opType switch
        {
            "PatchOperationAdd" => ExecuteAdd(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationReplace" => ExecuteReplace(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationRemove" => ExecuteRemove(opType, xpath, successMode, warnings, ctx),
            "PatchOperationInsert" => ExecuteInsert(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationAddModExtension" => ExecuteAddModExtension(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationSetName" => ExecuteSetName(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationAttributeAdd" => ExecuteAttributeAdd(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationAttributeSet" => ExecuteAttributeSet(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationAttributeRemove" => ExecuteAttributeRemove(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationTest" => ExecuteTest(opType, xpath, successMode, warnings, ctx),
            "PatchOperationSequence" => ExecuteSequence(opEl, opType, successMode, warnings, ctx),
            "PatchOperationConditional" => ExecuteConditional(opEl, opType, xpath, successMode, warnings, ctx),
            "PatchOperationFindMod" => ExecuteFindMod(opEl, opType, successMode, warnings, ctx),
            _ => UnsupportedReport(ctx.OperationIndex, rawClass ?? opType, xpath, successMode, warnings),
        };
    }

    private static PatchOperationReport ExecuteAdd(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var valueEl = opEl.Element("value");
        if (valueEl is null)
        {
            warnings.Add("PatchOperationAdd is missing <value> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var prepend = string.Equals(opEl.Element("order")?.Value.Trim(), "Prepend", StringComparison.OrdinalIgnoreCase);
        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var target in matches.OfType<XElement>())
        {
            var clones = valueEl.Nodes().Select(CloneNode).ToList();
            if (clones.Count == 0)
                continue;

            if (prepend)
                target.AddFirst(clones);
            else
                target.Add(clones);

            StampElementsOrFallback(clones, target, note);
            mutated = true;
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteReplace(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var valueEl = opEl.Element("value");
        if (valueEl is null)
        {
            warnings.Add("PatchOperationReplace is missing <value> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);
        var replacementTopDefs = new List<XElement>();

        var mutated = false;
        foreach (var match in matches)
        {
            if (match is XElement oldEl)
            {
                var isTopLevelDef = oldEl.Parent == ctx.Document.Root;
                var defKey = isTopLevelDef ? oldEl.Annotation<string>() : null;
                var clones = valueEl.Nodes().Select(CloneNode).ToList();

                foreach (var cloneEl in clones.OfType<XElement>())
                {
                    if (defKey is not null)
                        cloneEl.AddAnnotation(defKey);

                    cloneEl.AddAnnotation(note);
                    if (isTopLevelDef)
                        replacementTopDefs.Add(cloneEl);
                }

                if (!clones.OfType<XElement>().Any() && oldEl.Parent is not null)
                    oldEl.Parent.AddAnnotation(note);

                oldEl.ReplaceWith(clones);
                mutated = true;
            }
            else if (match is XAttribute oldAttr && oldAttr.Parent is not null)
            {
                oldAttr.Value = valueEl.Value.Trim();
                oldAttr.Parent.AddAnnotation(note);
                mutated = true;
            }
            else if (match is XNode oldNode && oldNode.Parent is not null)
            {
                var parent = oldNode.Parent;
                var clones = valueEl.Nodes().Select(CloneNode).ToList();
                StampElementsOrFallback(clones, parent, note);
                oldNode.ReplaceWith(clones);
                mutated = true;
            }
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var afterTargets = trackedTopDefs
            .Where(e => e.Parent is not null)
            .Concat(replacementTopDefs)
            .ToList();

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, afterTargets, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteRemove(
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var match in matches)
        {
            if (match is XNode node && node.Parent is not null)
            {
                node.Parent.AddAnnotation(note);
                node.Remove();
                mutated = true;
            }
            else if (match is XAttribute attr && attr.Parent is not null)
            {
                attr.Parent.AddAnnotation(note);
                attr.Remove();
                mutated = true;
            }
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, "<!-- removed -->");

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteInsert(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var valueEl = opEl.Element("value");
        if (valueEl is null)
        {
            warnings.Add("PatchOperationInsert is missing <value> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var append = string.Equals(opEl.Element("order")?.Value.Trim(), "Append", StringComparison.OrdinalIgnoreCase);
        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var node in matches.OfType<XNode>())
        {
            if (node.Parent is null)
                continue;

            var clones = valueEl.Nodes().Select(CloneNode).ToList();
            if (clones.Count == 0)
                continue;

            if (append)
                node.AddAfterSelf(clones);
            else
                node.AddBeforeSelf(clones);

            StampElementsOrFallback(clones, node.Parent, note);
            mutated = true;
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteAddModExtension(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var valueEl = opEl.Element("value");
        if (valueEl is null)
        {
            warnings.Add("PatchOperationAddModExtension is missing <value> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var target in matches.OfType<XElement>())
        {
            var modExt = target.Element("modExtensions");
            if (modExt is null)
            {
                modExt = new XElement("modExtensions");
                modExt.AddAnnotation(note);
                target.Add(modExt);
            }

            var items = valueEl.Elements().Select(CloneElementPreservingAnnotations).ToList();
            if (items.Count == 0)
                continue;

            foreach (var item in items)
            {
                item.AddAnnotation(note);
                modExt.Add(item);
            }

            mutated = true;
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteSetName(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var newName = TrimOrNull(opEl.Element("name")?.Value);
        if (newName is null)
        {
            warnings.Add("PatchOperationSetName is missing a non-empty <name> element.");
            return new PatchOperationReport(
                ctx.OperationIndex,
                opType,
                xpath,
                successMode,
                ApplySuccessMode(false, successMode),
                matches.Count,
                null,
                null,
                [],
                warnings);
        }

        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var target in matches.OfType<XElement>())
        {
            target.Name = XName.Get(newName);
            target.AddAnnotation(note);
            mutated = true;
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteAttributeAdd(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var attrName = TrimOrNull(opEl.Element("attribute")?.Value);
        if (attrName is null)
        {
            warnings.Add("PatchOperationAttributeAdd is missing <attribute> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var valueText = opEl.Element("value")?.Value.Trim() ?? string.Empty;
        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var addedCount = 0;
        foreach (var target in matches.OfType<XElement>())
        {
            if (target.Attribute(attrName) is not null)
                continue;

            target.Add(new XAttribute(attrName, valueText));
            target.AddAnnotation(note);
            addedCount++;
        }

        var mutated = addedCount > 0;
        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteAttributeSet(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var attrName = TrimOrNull(opEl.Element("attribute")?.Value);
        if (attrName is null)
        {
            warnings.Add("PatchOperationAttributeSet is missing <attribute> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var valueText = opEl.Element("value")?.Value.Trim() ?? string.Empty;
        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var mutated = false;
        foreach (var target in matches.OfType<XElement>())
        {
            target.SetAttributeValue(attrName, valueText);
            target.AddAnnotation(note);
            mutated = true;
        }

        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteAttributeRemove(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateMutatingXPath(ctx.Document, xpath, out var matches, out var errorReport, ctx.OperationIndex, opType, successMode, warnings))
            return errorReport!;

        var attrName = TrimOrNull(opEl.Element("attribute")?.Value);
        if (attrName is null)
        {
            warnings.Add("PatchOperationAttributeRemove is missing <attribute> element.");
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, matches.Count, warnings);
        }

        var (affectedKeys, trackedTopDefs, beforeSnippet) = PrepareBeforeState(ctx.Document, matches, ctx.CaptureSnippets);
        var note = CreateNote(ctx, opType, xpath, affectedKeys);

        var removedCount = 0;
        foreach (var target in matches.OfType<XElement>())
        {
            var attr = target.Attribute(attrName);
            if (attr is null)
                continue;

            target.AddAnnotation(note);
            attr.Remove();
            removedCount++;
        }

        var mutated = removedCount > 0;
        if (mutated)
            ctx.AppliedNotes.Add(note);

        var status = ApplySuccessMode(mutated, successMode);
        var (finalBefore, finalAfter) = FinalizeSnippets(ctx.CaptureSnippets, mutated, beforeSnippet, trackedTopDefs, null);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            finalBefore,
            finalAfter,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteTest(
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateXPath(ctx.Document, xpath, out var matches, out var xpathError))
        {
            warnings.Add(xpathError!);
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, 0, warnings);
        }

        AddBroadMatchWarning(matches.Count, warnings);
        var (affectedKeys, _, _) = PrepareBeforeState(ctx.Document, matches, captureSnippets: false);
        var status = ApplySuccessMode(matches.Count > 0, successMode);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            null,
            null,
            affectedKeys,
            warnings);
    }

    private static PatchOperationReport ExecuteSequence(
        XElement opEl,
        string opType,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        var operationsEl = opEl.Element("operations");
        if (operationsEl is null)
        {
            warnings.Add("PatchOperationSequence is missing <operations> element.");
            return FailedReport(ctx.OperationIndex, opType, null, successMode, 0, warnings);
        }

        var children = new List<PatchOperationReport>();
        var rawSuccess = true;
        foreach (var li in operationsEl.Elements("li"))
        {
            var childReport = ExecuteOperation(li, ctx);
            children.Add(childReport);
            if (childReport.Status == PatchOperationStatus.Failed)
            {
                rawSuccess = false;
                break;
            }
        }

        var affectedKeys = CollectChildAffectedKeys(children);
        var status = ApplySuccessMode(rawSuccess, successMode);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            null,
            successMode,
            status,
            0,
            null,
            null,
            affectedKeys,
            warnings,
            children);
    }

    private static PatchOperationReport ExecuteConditional(
        XElement opEl,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        if (!TryEvaluateXPath(ctx.Document, xpath, out var matches, out var xpathError))
        {
            warnings.Add(xpathError!);
            return FailedReport(ctx.OperationIndex, opType, xpath, successMode, 0, warnings);
        }

        AddBroadMatchWarning(matches.Count, warnings);
        var children = new List<PatchOperationReport>();
        bool rawSuccess;

        if (matches.Count > 0)
        {
            var matchEl = opEl.Element("match");
            if (matchEl is not null)
            {
                var childReport = ExecuteOperation(matchEl, ctx);
                children.Add(childReport);
                rawSuccess = childReport.Status != PatchOperationStatus.Failed;
            }
            else
            {
                rawSuccess = true;
            }
        }
        else
        {
            var nomatchEl = opEl.Element("nomatch");
            if (nomatchEl is not null)
            {
                var childReport = ExecuteOperation(nomatchEl, ctx);
                children.Add(childReport);
                rawSuccess = childReport.Status != PatchOperationStatus.Failed;
            }
            else
            {
                rawSuccess = false;
            }
        }

        var affectedKeys = CollectChildAffectedKeys(children);
        var status = ApplySuccessMode(rawSuccess, successMode);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            xpath,
            successMode,
            status,
            matches.Count,
            null,
            null,
            affectedKeys,
            warnings,
            children);
    }

    private static PatchOperationReport ExecuteFindMod(
        XElement opEl,
        string opType,
        string successMode,
        List<string> warnings,
        ExecutionContext ctx)
    {
        var modNames = opEl.Element("mods")?
            .Elements("li")
            .Select(li => li.Value.Trim())
            .Where(s => s.Length > 0)
            .ToList() ?? [];

        foreach (var modName in modNames)
        {
            if (!ctx.ActiveModNames.Contains(modName)
                && modName.Contains('.', StringComparison.Ordinal)
                && ctx.ActivePackageIds.Contains(modName))
            {
                warnings.Add(
                    $"FindMod entry '{modName}' matches an active packageId, but PatchOperationFindMod matches mod display <name>, not packageId.");
            }
        }

        var anyActive = modNames.Any(ctx.ActiveModNames.Contains);
        var children = new List<PatchOperationReport>();
        bool rawSuccess;

        if (anyActive)
        {
            var matchEl = opEl.Element("match");
            if (matchEl is not null)
            {
                var childReport = ExecuteOperation(matchEl, ctx);
                children.Add(childReport);
                rawSuccess = childReport.Status != PatchOperationStatus.Failed;
            }
            else
            {
                rawSuccess = true;
            }
        }
        else
        {
            var nomatchEl = opEl.Element("nomatch");
            if (nomatchEl is not null)
            {
                var childReport = ExecuteOperation(nomatchEl, ctx);
                children.Add(childReport);
                rawSuccess = childReport.Status != PatchOperationStatus.Failed;
            }
            else
            {
                warnings.Add($"FindMod target(s) [{string.Join(", ", modNames)}] not active in load order.");
                rawSuccess = true;
            }
        }

        var affectedKeys = CollectChildAffectedKeys(children);
        var status = ApplySuccessMode(rawSuccess, successMode);

        return new PatchOperationReport(
            ctx.OperationIndex,
            opType,
            null,
            successMode,
            status,
            0,
            null,
            null,
            affectedKeys,
            warnings,
            children);
    }

    private static bool TryEvaluateMutatingXPath(
        XDocument doc,
        string? xpath,
        out List<XObject> matches,
        out PatchOperationReport? errorReport,
        int opIndex,
        string opType,
        string successMode,
        List<string> warnings)
    {
        if (!TryEvaluateXPath(doc, xpath, out matches, out var xpathError))
        {
            warnings.Add(xpathError!);
            errorReport = FailedReport(opIndex, opType, xpath, successMode, 0, warnings);
            return false;
        }

        if (matches.Count == 0)
        {
            warnings.Add(
                "XPath matched 0 nodes. Remember patches run on raw un-inherited XML before ParentName inheritance.");
        }
        else
        {
            AddBroadMatchWarning(matches.Count, warnings);
        }

        errorReport = null;
        return true;
    }

    private static bool TryEvaluateXPath(
        XDocument doc,
        string? xpath,
        out List<XObject> matches,
        out string? error)
    {
        if (string.IsNullOrWhiteSpace(xpath))
        {
            matches = [];
            error = "Missing <xpath> element.";
            return false;
        }

        try
        {
            var result = doc.XPathEvaluate(xpath);
            if (result is IEnumerable enumerable)
            {
                matches = enumerable.OfType<XObject>().ToList();
            }
            else
            {
                matches = [];
            }

            error = null;
            return true;
        }
        catch (XPathException ex)
        {
            matches = [];
            error = $"Invalid XPath '{xpath}': {ex.Message}";
            return false;
        }
    }

    private static void AddBroadMatchWarning(int matchCount, List<string> warnings)
    {
        if (matchCount > BroadMatchWarningThreshold)
            warnings.Add($"XPath matched {matchCount} nodes (broad match — verify this is intentional).");
    }

    private static (IReadOnlyList<string> AffectedKeys, List<XElement> TrackedElements, string? BeforeSnippet) PrepareBeforeState(
        XDocument doc,
        IReadOnlyList<XObject> matches,
        bool captureSnippets)
    {
        var topDefs = new List<XElement>();
        var seenTopDefs = new HashSet<XElement>();
        var affectedKeys = new List<string>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var fallbackElements = new List<XElement>();
        var seenFallback = new HashSet<XElement>();

        foreach (var match in matches)
        {
            var el = match switch
            {
                XElement e => e,
                XAttribute a => a.Parent,
                XNode n => n.Parent,
                _ => null,
            };

            if (el is null)
                continue;

            if (seenFallback.Add(el))
                fallbackElements.Add(el);

            var topDef = FindTopLevelDef(doc, el);
            if (topDef is not null && seenTopDefs.Add(topDef))
            {
                topDefs.Add(topDef);
                var key = topDef.Annotation<string>();
                if (!string.IsNullOrWhiteSpace(key) && seenKeys.Add(key))
                    affectedKeys.Add(key);
            }
        }

        if (!captureSnippets || matches.Count == 0)
            return (affectedKeys, [], null);

        var tracked = ChooseSnippetTargets(topDefs, fallbackElements);
        var before = RenderSnippet(tracked);
        return (affectedKeys, tracked, before);
    }

    private static List<XElement> ChooseSnippetTargets(List<XElement> topDefs, List<XElement> fallbackElements)
    {
        if (topDefs.Count > 0)
        {
            var rendered = string.Join("\n", topDefs.Select(e => e.ToString()));
            if (CountLines(rendered) <= MaxSnippetLines)
                return topDefs;
        }

        return fallbackElements;
    }

    private static (string? Before, string? After) FinalizeSnippets(
        bool captureSnippets,
        bool mutated,
        string? beforeSnippet,
        List<XElement> trackedTargets,
        string? removedPlaceholder)
    {
        if (!captureSnippets || !mutated || beforeSnippet is null)
            return (null, null);

        var liveTargets = trackedTargets.Where(e => e.Parent is not null).ToList();
        var afterSnippet = liveTargets.Count > 0
            ? RenderSnippet(liveTargets)
            : removedPlaceholder;

        if (string.Equals(beforeSnippet, afterSnippet, StringComparison.Ordinal))
            return (null, null);

        return (beforeSnippet, afterSnippet);
    }

    private static string? RenderSnippet(IReadOnlyList<XElement> elements)
    {
        if (elements.Count == 0)
            return null;

        var raw = string.Join("\n", elements.Select(e => e.ToString()));
        return CapLines(raw, MaxSnippetLines);
    }

    private static string CapLines(string text, int maxLines)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length <= maxLines)
            return string.Join('\n', lines);

        return string.Join('\n', lines.Take(maxLines)) + "\n... (truncated)";
    }

    private static int CountLines(string text)
    {
        var count = 1;
        foreach (var ch in text)
        {
            if (ch == '\n')
                count++;
        }

        return count;
    }

    private static XElement? FindTopLevelDef(XDocument doc, XElement element)
    {
        if (doc.Root is null)
            return null;

        var current = element;
        while (current.Parent is not null && current.Parent != doc.Root)
        {
            current = current.Parent;
        }

        return current.Parent == doc.Root ? current : null;
    }

    private static AppliedPatchNote CreateNote(
        ExecutionContext ctx,
        string opType,
        string? xpath,
        IReadOnlyList<string> affectedKeys)
    {
        return new AppliedPatchNote(
            ctx.File.ModPackageId,
            ctx.File.ModName,
            ctx.File.SourceFile,
            ctx.OperationIndex,
            opType,
            xpath,
            affectedKeys);
    }

    private static void StampElementsOrFallback(IReadOnlyList<XNode> nodes, XElement fallbackTarget, AppliedPatchNote note)
    {
        var stampedElement = false;
        foreach (var el in nodes.OfType<XElement>())
        {
            el.AddAnnotation(note);
            stampedElement = true;
        }

        if (!stampedElement)
            fallbackTarget.AddAnnotation(note);
    }

    private static IReadOnlyList<string> CollectChildAffectedKeys(IReadOnlyList<PatchOperationReport> children)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in children)
        {
            foreach (var key in child.AffectedDefKeys)
            {
                if (seen.Add(key))
                    keys.Add(key);
            }
        }

        return keys;
    }

    private static PatchOperationReport FailedReport(
        int opIndex,
        string opType,
        string? xpath,
        string successMode,
        int matchedCount,
        IReadOnlyList<string> warnings)
    {
        return new PatchOperationReport(
            opIndex,
            opType,
            xpath,
            successMode,
            PatchOperationStatus.Failed,
            matchedCount,
            null,
            null,
            [],
            warnings);
    }

    private static PatchOperationReport UnsupportedReport(
        int opIndex,
        string opType,
        string? xpath,
        string successMode,
        List<string> warnings)
    {
        warnings.Add($"Unsupported custom PatchOperation '{opType}' skipped.");
        return new PatchOperationReport(
            opIndex,
            opType,
            xpath,
            successMode,
            PatchOperationStatus.Unsupported,
            0,
            null,
            null,
            [],
            warnings);
    }

    private static string NormalizeOperationClass(string? rawClass)
    {
        if (string.IsNullOrWhiteSpace(rawClass))
            return string.Empty;

        var trimmed = rawClass.Trim();
        if (trimmed.StartsWith("Verse.", StringComparison.Ordinal))
            return trimmed["Verse.".Length..];

        if (trimmed.StartsWith("RimWorld.", StringComparison.Ordinal))
            return trimmed["RimWorld.".Length..];

        return trimmed;
    }

    private static string ReadSuccessMode(XElement opEl, List<string> warnings)
    {
        var raw = TrimOrNull(opEl.Element("success")?.Value) ?? TrimOrNull(opEl.Attribute("success")?.Value);
        if (raw is null)
            return "Normal";

        if (raw.Equals("Normal", StringComparison.OrdinalIgnoreCase))
            return "Normal";
        if (raw.Equals("Always", StringComparison.OrdinalIgnoreCase))
            return "Always";
        if (raw.Equals("Invert", StringComparison.OrdinalIgnoreCase))
            return "Invert";
        if (raw.Equals("Never", StringComparison.OrdinalIgnoreCase))
            return "Never";

        warnings.Add($"Unknown <success> mode '{raw}'; defaulting to Normal.");
        return "Normal";
    }

    private static PatchOperationStatus ApplySuccessMode(bool rawSuccess, string successMode)
    {
        return successMode switch
        {
            "Always" => PatchOperationStatus.Succeeded,
            "Invert" => rawSuccess ? PatchOperationStatus.Failed : PatchOperationStatus.Succeeded,
            "Never" => PatchOperationStatus.Failed,
            _ => rawSuccess ? PatchOperationStatus.Succeeded : PatchOperationStatus.Failed,
        };
    }

    private static bool CheckMayRequire(XElement opEl, HashSet<string> activePackageIds)
    {
        var mayRequire = opEl.Attribute("MayRequire")?.Value;
        if (!string.IsNullOrWhiteSpace(mayRequire))
        {
            var required = ParsePackageIdList(mayRequire);
            if (required.Count > 0 && !required.All(activePackageIds.Contains))
                return false;
        }

        var mayRequireAny = opEl.Attribute("MayRequireAnyOf")?.Value;
        if (!string.IsNullOrWhiteSpace(mayRequireAny))
        {
            var anyOf = ParsePackageIdList(mayRequireAny);
            if (anyOf.Count > 0 && !anyOf.Any(activePackageIds.Contains))
                return false;
        }

        return true;
    }

    private static List<string> ParsePackageIdList(string raw)
    {
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static XDocument CloneDocumentPreservingAnnotations(XDocument source)
    {
        var cloned = source.Declaration is not null
            ? new XDocument(new XDeclaration(source.Declaration))
            : new XDocument();

        foreach (var node in source.Nodes())
        {
            cloned.Add(CloneNode(node));
        }

        return cloned;
    }

    private static XNode CloneNode(XNode node)
    {
        return node switch
        {
            XElement el => CloneElementPreservingAnnotations(el),
            XCData cdata => new XCData(cdata),
            XText text => new XText(text),
            XComment comment => new XComment(comment),
            XProcessingInstruction pi => new XProcessingInstruction(pi),
            _ => throw new NotSupportedException($"Unsupported XNode type: {node.GetType().Name}"),
        };
    }

    private static XElement CloneElementPreservingAnnotations(XElement source)
    {
        var clone = new XElement(source.Name);
        foreach (var attr in source.Attributes())
        {
            clone.Add(new XAttribute(attr));
        }

        foreach (var node in source.Nodes())
        {
            clone.Add(CloneNode(node));
        }

        var defKey = source.Annotation<string>();
        if (defKey is not null)
            clone.AddAnnotation(defKey);

        foreach (var note in source.Annotations<AppliedPatchNote>())
        {
            clone.AddAnnotation(note);
        }

        return clone;
    }

    private static string? TrimOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim();
    }
}
