using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Subcore.Core.Scenarios;

internal static class ScenarioYamlLoader
{
    internal const int MaxDepth = 64;
    internal const int MaxParsingEvents = 20_000;
    internal const int MaxExpandedNodes = 10_000;

    internal static YamlMappingNode LoadSingleMapping(string content, string? sourcePath)
    {
        var stream = new YamlStream { MaxDepth = MaxDepth };
        try
        {
            using var reader = new StringReader(content);
            var guardParser = new GuardParser(new Parser(reader), sourcePath);
            var mergingParser = new MergingParser(guardParser, MaxParsingEvents);
            var dedupParser = new MergeDeduplicatingParser(
                mergingParser,
                guardParser.ExplicitKeyOffsetsByMapping,
                guardParser.ScalarAnchorValues);

            stream.Load(dedupParser);
        }
        catch (SubcoreException)
        {
            throw;
        }
        catch (MaximumRecursionLevelReachedException ex)
        {
            var line = ex.Start.Line > 0 ? (int)ex.Start.Line : 1;
            throw Error(sourcePath, line, $"YAML nesting depth limit ({MaxDepth}) exceeded.");
        }
        catch (YamlException ex)
        {
            var isTabIndent = ex.Message.Contains("tab", StringComparison.OrdinalIgnoreCase);
            var rawLine = isTabIndent ? ex.End.Line : ex.Start.Line;
            var line = rawLine > 0 ? (int)rawLine : (ex.End.Line > 0 ? (int)ex.End.Line : 1);
            throw Error(sourcePath, line, $"Invalid YAML: {ex.Message}");
        }

        if (stream.Documents.Count == 0)
        {
            throw Error(sourcePath, 1, "Scenario YAML contains no data.");
        }

        if (stream.Documents.Count > 1)
        {
            var secondLine = LineOf(stream.Documents[1].RootNode);
            throw Error(sourcePath, secondLine, "Scenario YAML must contain only a single document.");
        }

        var rootNode = stream.Documents[0].RootNode;
        if (rootNode is null || (rootNode is YamlScalarNode emptyScalar && IsYamlNull(emptyScalar)))
        {
            throw Error(sourcePath, LineOf(rootNode), "Scenario YAML contains no data.");
        }

        if (rootNode is not YamlMappingNode root)
        {
            throw Error(sourcePath, LineOf(rootNode), "Scenario YAML root must be a mapping.");
        }

        return root;
    }

    internal static bool IsYamlNull(YamlScalarNode scalar)
    {
        if (scalar.Tag == "tag:yaml.org,2002:null")
        {
            return true;
        }

        return scalar.Style == ScalarStyle.Plain
            && scalar.Tag.IsEmpty
            && (string.IsNullOrEmpty(scalar.Value)
                || scalar.Value.Equals("null", StringComparison.OrdinalIgnoreCase)
                || scalar.Value == "~");
    }

    internal static int LineOf(YamlNode? node) =>
        node is not null && node.Start.Line > 0 ? (int)node.Start.Line : 1;

    private static int LineOf(ParsingEvent ev) =>
        ev.Start.Line > 0 ? (int)ev.Start.Line : 1;

    private static SubcoreException Error(string? sourcePath, int line, string message) =>
        string.IsNullOrWhiteSpace(sourcePath)
            ? new SubcoreException($"Line {line}: {message}")
            : new SubcoreException($"{sourcePath}:{line}: {message}");

    /// <summary>
    /// Runs before <see cref="MergingParser"/> to reject alias cycles, exponential alias expansion,
    /// excessive nesting, non-scalar mapping keys, and duplicate explicit keys (case-insensitive)
    /// before YamlDotNet constructs any <see cref="YamlNode"/> graph.
    /// </summary>
    private sealed class GuardParser : IParser
    {
        private readonly IParser _inner;
        private readonly string? _sourcePath;
        private readonly Stack<ContainerFrame> _frames = new();
        private readonly Dictionary<AnchorName, int> _anchorWeights = new();
        private readonly HashSet<AnchorName> _nonScalarAnchors = new();
        private int _eventCount;
        private int _totalExpandedNodes;

        public GuardParser(IParser inner, string? sourcePath)
        {
            _inner = inner;
            _sourcePath = sourcePath;
        }

        public Dictionary<long, HashSet<long>> ExplicitKeyOffsetsByMapping { get; } = new();

        public Dictionary<AnchorName, string> ScalarAnchorValues { get; } = new();

        public ParsingEvent? Current => _inner.Current;

        public bool MoveNext()
        {
            if (!_inner.MoveNext())
            {
                return false;
            }

            var ev = _inner.Current!;
            _eventCount++;
            if (_eventCount > MaxParsingEvents)
            {
                throw Error(_sourcePath, LineOf(ev), $"YAML event limit ({MaxParsingEvents}) exceeded.");
            }

            switch (ev)
            {
                case DocumentStart:
                    _anchorWeights.Clear();
                    _nonScalarAnchors.Clear();
                    ScalarAnchorValues.Clear();
                    break;

                case MappingStart ms:
                    HandleContainerStart(ms, isMapping: true);
                    break;

                case SequenceStart ss:
                    HandleContainerStart(ss, isMapping: false);
                    break;

                case MappingEnd:
                case SequenceEnd:
                    HandleContainerEnd();
                    break;

                case Scalar scalar:
                    HandleScalar(scalar);
                    break;

                case AnchorAlias alias:
                    HandleAlias(alias);
                    break;
            }

            return true;
        }

        private void HandleContainerStart(NodeEvent ev, bool isMapping)
        {
            if (_frames.Count > 0)
            {
                var parent = _frames.Peek();
                if (parent.IsMapping && parent.ExpectingKey)
                {
                    throw Error(_sourcePath, LineOf(ev), "Mapping keys must be scalar strings.");
                }
            }

            if (_frames.Count >= MaxDepth)
            {
                throw Error(_sourcePath, LineOf(ev), $"YAML nesting depth limit ({MaxDepth}) exceeded.");
            }

            AddExpandedNodes(1, ev);
            _frames.Push(new ContainerFrame(isMapping, ev.Anchor, ev.Start.Index));
        }

        private void HandleContainerEnd()
        {
            if (_frames.Count == 0)
            {
                return;
            }

            var closed = _frames.Pop();
            if (!closed.Anchor.IsEmpty)
            {
                _anchorWeights[closed.Anchor] = closed.Weight;
                _nonScalarAnchors.Add(closed.Anchor);
                ScalarAnchorValues.Remove(closed.Anchor);
            }

            if (closed.IsMapping && closed.HasMergeKey && closed.ExplicitKeyOffsets is not null)
            {
                ExplicitKeyOffsetsByMapping[closed.StartIndex] = closed.ExplicitKeyOffsets;
            }

            if (_frames.Count > 0)
            {
                var parent = _frames.Peek();
                parent.AddWeight(closed.Weight);
                if (parent.IsMapping)
                {
                    parent.ExpectingKey = true;
                }
            }
        }

        private void HandleScalar(Scalar scalar)
        {
            AddExpandedNodes(1, scalar);

            if (!scalar.Anchor.IsEmpty)
            {
                _anchorWeights[scalar.Anchor] = 1;
                _nonScalarAnchors.Remove(scalar.Anchor);
                ScalarAnchorValues[scalar.Anchor] = scalar.Value;
            }

            if (_frames.Count == 0)
            {
                return;
            }

            var parent = _frames.Peek();
            parent.AddWeight(1);

            if (!parent.IsMapping)
            {
                return;
            }

            if (parent.ExpectingKey)
            {
                if (((scalar.Style == ScalarStyle.Plain && scalar.Tag.IsEmpty) || scalar.Tag == "tag:yaml.org,2002:merge")
                    && scalar.Value == "<<")
                {
                    parent.HasMergeKey = true;
                    if (!parent.ExplicitKeys!.Add("<<"))
                    {
                        throw Error(_sourcePath, LineOf(scalar), "Duplicate key '<<'.");
                    }
                }
                else
                {
                    if (!parent.ExplicitKeys!.Add(scalar.Value))
                    {
                        throw Error(_sourcePath, LineOf(scalar), $"Duplicate key '{scalar.Value}'.");
                    }

                    parent.ExplicitKeyOffsets!.Add(scalar.Start.Index);
                }

                parent.ExpectingKey = false;
            }
            else
            {
                parent.ExpectingKey = true;
            }
        }

        private void HandleAlias(AnchorAlias alias)
        {
            foreach (var open in _frames)
            {
                if (!open.Anchor.IsEmpty && open.Anchor == alias.Value)
                {
                    throw Error(_sourcePath, LineOf(alias), $"Cyclic YAML alias '*{alias.Value}' is not allowed.");
                }
            }

            if (!_anchorWeights.TryGetValue(alias.Value, out var weight))
            {
                throw Error(_sourcePath, LineOf(alias), $"Unknown YAML alias '*{alias.Value}'.");
            }

            AddExpandedNodes(weight, alias);

            if (_frames.Count == 0)
            {
                return;
            }

            var parent = _frames.Peek();
            parent.AddWeight(weight);

            if (!parent.IsMapping)
            {
                return;
            }

            if (parent.ExpectingKey)
            {
                if (_nonScalarAnchors.Contains(alias.Value))
                {
                    throw Error(_sourcePath, LineOf(alias), "Mapping keys must be scalar strings.");
                }

                if (ScalarAnchorValues.TryGetValue(alias.Value, out var keyText))
                {
                    if (!parent.ExplicitKeys!.Add(keyText))
                    {
                        throw Error(_sourcePath, LineOf(alias), $"Duplicate key '{keyText}'.");
                    }

                    parent.ExplicitKeyOffsets!.Add(alias.Start.Index);
                }

                parent.ExpectingKey = false;
            }
            else
            {
                parent.ExpectingKey = true;
            }
        }

        private void AddExpandedNodes(int delta, ParsingEvent ev)
        {
            if (delta > MaxExpandedNodes - _totalExpandedNodes)
            {
                throw Error(_sourcePath, LineOf(ev), $"YAML alias expansion limit ({MaxExpandedNodes}) exceeded.");
            }

            _totalExpandedNodes += delta;
        }

        private sealed class ContainerFrame
        {
            public ContainerFrame(bool isMapping, AnchorName anchor, long startIndex)
            {
                IsMapping = isMapping;
                Anchor = anchor;
                StartIndex = startIndex;
                ExpectingKey = isMapping;
                Weight = 1;
                if (isMapping)
                {
                    ExplicitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ExplicitKeyOffsets = new HashSet<long>();
                }
            }

            public bool IsMapping { get; }
            public AnchorName Anchor { get; }
            public long StartIndex { get; }
            public bool ExpectingKey { get; set; }
            public bool HasMergeKey { get; set; }
            public int Weight { get; private set; }
            public HashSet<string>? ExplicitKeys { get; }
            public HashSet<long>? ExplicitKeyOffsets { get; }

            public void AddWeight(int delta)
            {
                Weight = delta > MaxExpandedNodes - Weight ? MaxExpandedNodes + 1 : Weight + delta;
            }
        }
    }

    /// <summary>
    /// Runs after <see cref="MergingParser"/> so mappings that use YAML merge keys (<c>&lt;&lt;</c>)
    /// can override merged keys without triggering <see cref="YamlMappingNode"/>'s duplicate-key error.
    /// Explicit duplicates have already been rejected by <see cref="GuardParser"/>.
    /// </summary>
    private sealed class MergeDeduplicatingParser : IParser
    {
        private readonly IParser _inner;
        private readonly Dictionary<long, HashSet<long>> _explicitKeyOffsetsByMapping;
        private readonly Dictionary<AnchorName, string> _scalarAnchorValues;
        private readonly Queue<ParsingEvent> _buffer = new();

        public MergeDeduplicatingParser(
            IParser inner,
            Dictionary<long, HashSet<long>> explicitKeyOffsetsByMapping,
            Dictionary<AnchorName, string> scalarAnchorValues)
        {
            _inner = inner;
            _explicitKeyOffsetsByMapping = explicitKeyOffsetsByMapping;
            _scalarAnchorValues = scalarAnchorValues;
        }

        public ParsingEvent? Current { get; private set; }

        public bool MoveNext()
        {
            if (_buffer.Count > 0)
            {
                Current = _buffer.Dequeue();
                return true;
            }

            if (!_inner.MoveNext())
            {
                Current = null;
                return false;
            }

            var ev = _inner.Current!;
            if (ev is MappingStart ms && _explicitKeyOffsetsByMapping.TryGetValue(ms.Start.Index, out var explicitOffsets))
            {
                BufferMergedMapping(ms, explicitOffsets, _buffer);
                Current = _buffer.Dequeue();
                return true;
            }

            Current = ev;
            return true;
        }

        private void BufferMergedMapping(MappingStart start, HashSet<long> explicitOffsets, Queue<ParsingEvent> output)
        {
            var entries = new List<(string? Key, bool IsExplicit, List<ParsingEvent> KeyEvents, List<ParsingEvent> ValueEvents)>();
            var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            ParsingEvent? endEvent = null;
            while (_inner.MoveNext())
            {
                var ev = _inner.Current!;
                if (ev is MappingEnd)
                {
                    endEvent = ev;
                    break;
                }

                var keyEvents = ReadNodeEvents(ev);
                if (!_inner.MoveNext())
                {
                    break;
                }

                var valueEvents = ReadNodeEvents(_inner.Current!);
                var (keyText, isExplicit) = ExtractKeyMeta(ev, explicitOffsets);

                if (keyText is not null && indexByKey.TryGetValue(keyText, out var existingIndex))
                {
                    var existing = entries[existingIndex];
                    if (existing.IsExplicit && !isExplicit)
                    {
                        continue;
                    }

                    entries[existingIndex] = (keyText, isExplicit, keyEvents, valueEvents);
                }
                else
                {
                    if (keyText is not null)
                    {
                        indexByKey[keyText] = entries.Count;
                    }

                    entries.Add((keyText, isExplicit, keyEvents, valueEvents));
                }
            }

            output.Enqueue(start);
            foreach (var entry in entries)
            {
                foreach (var ke in entry.KeyEvents)
                {
                    output.Enqueue(ke);
                }

                foreach (var ve in entry.ValueEvents)
                {
                    output.Enqueue(ve);
                }
            }

            if (endEvent is not null)
            {
                output.Enqueue(endEvent);
            }
        }

        private List<ParsingEvent> ReadNodeEvents(ParsingEvent first)
        {
            if (first is MappingStart ms && _explicitKeyOffsetsByMapping.TryGetValue(ms.Start.Index, out var explicitOffsets))
            {
                var nested = new Queue<ParsingEvent>();
                BufferMergedMapping(ms, explicitOffsets, nested);
                return [.. nested];
            }

            var events = new List<ParsingEvent> { first };
            if (first is not (MappingStart or SequenceStart))
            {
                return events;
            }

            var depth = 1;
            while (depth > 0 && _inner.MoveNext())
            {
                var ev = _inner.Current!;
                if (ev is MappingStart nestedMs && _explicitKeyOffsetsByMapping.TryGetValue(nestedMs.Start.Index, out var nestedOffsets))
                {
                    var nested = new Queue<ParsingEvent>();
                    BufferMergedMapping(nestedMs, nestedOffsets, nested);
                    events.AddRange(nested);
                    continue;
                }

                events.Add(ev);
                if (ev is MappingStart or SequenceStart)
                {
                    depth++;
                }
                else if (ev is MappingEnd or SequenceEnd)
                {
                    depth--;
                }
            }

            return events;
        }

        private (string? KeyText, bool IsExplicit) ExtractKeyMeta(ParsingEvent keyEvent, HashSet<long> explicitOffsets)
        {
            if (keyEvent is Scalar scalar)
            {
                return (scalar.Value, explicitOffsets.Contains(scalar.Start.Index));
            }

            if (keyEvent is AnchorAlias alias && _scalarAnchorValues.TryGetValue(alias.Value, out var value))
            {
                return (value, explicitOffsets.Contains(alias.Start.Index));
            }

            return (null, false);
        }
    }
}
