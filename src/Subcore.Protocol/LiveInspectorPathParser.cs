using System.Text;

namespace Subcore.Link;

public static partial class LiveObjectInspector
{
    internal enum PathSegmentKind
    {
        Member,
        Index,
    }

    internal readonly record struct PathSegment(PathSegmentKind Kind, string Text);

    internal static List<PathSegment> SplitPathSegments(string path)
    {
        var segments = new List<PathSegment>();
        var sb = new StringBuilder();
        var i = 0;

        while (i < path.Length)
        {
            var ch = path[i];

            if (ch is '"' or '\'')
            {
                var quote = ch;
                sb.Append(ch);
                i++;
                while (i < path.Length)
                {
                    var inner = path[i];
                    sb.Append(inner);
                    i++;
                    if (inner == '\\' && i < path.Length)
                    {
                        sb.Append(path[i]);
                        i++;
                        continue;
                    }

                    if (inner == quote)
                        break;
                }
                continue;
            }

            if (ch == '.')
            {
                FlushMember(segments, sb);
                i++;
                continue;
            }

            if (ch == '[')
            {
                FlushMember(segments, sb);
                var close = FindMatchingBracket(path, i);
                if (close < 0)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unclosed '[' in path '{path}'.");

                var indexContent = path.Substring(i + 1, close - i - 1);
                segments.Add(new PathSegment(PathSegmentKind.Index, indexContent));
                i = close + 1;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        FlushMember(segments, sb);
        return segments;
    }

    private static void FlushMember(List<PathSegment> segments, StringBuilder sb)
    {
        if (sb.Length == 0)
            return;

        var text = sb.ToString().Trim();
        sb.Clear();
        if (text.Length > 0)
            segments.Add(new PathSegment(PathSegmentKind.Member, text));
    }

    private static int FindMatchingBracket(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '"' or '\'')
            {
                var quote = ch;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == quote)
                        break;
                    i++;
                }
                continue;
            }

            if (ch == '[')
                depth++;
            else if (ch == ']')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }
}
