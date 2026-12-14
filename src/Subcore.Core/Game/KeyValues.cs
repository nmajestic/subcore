using System.Text;

namespace Subcore.Core.Game;

/// <summary>
/// Reads Valve's KeyValues text format (<c>.vdf</c> and <c>.acf</c> files): quoted keys, each
/// followed by a quoted value or a <c>{ block }</c>. Keys are case-insensitive.
/// </summary>
public sealed class KeyValues
{
    private readonly Dictionary<string, KeyValues> _blocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<KeyValues> Blocks => _blocks.Values;

    public KeyValues? Block(string key) => _blocks.GetValueOrDefault(key);

    public string? Value(string key) => _values.GetValueOrDefault(key);

    public static KeyValues Parse(string text)
    {
        var position = 0;
        return ParseBlock(text, ref position, isRoot: true);
    }

    private static KeyValues ParseBlock(string text, ref int position, bool isRoot)
    {
        var block = new KeyValues();
        while (NextToken(text, ref position) is { } key)
        {
            if (key is { Quoted: false, Text: "}" } && !isRoot)
                return block;

            var value = NextToken(text, ref position);
            if (!key.Quoted || value is null)
                throw new FormatException($"Unexpected '{key.Text}' at position {position}.");

            if (value is { Quoted: false, Text: "{" })
                block._blocks[key.Text] = ParseBlock(text, ref position, isRoot: false);
            else if (value.Quoted)
                block._values[key.Text] = value.Text;
            else
                throw new FormatException($"Unexpected '{value.Text}' at position {position}.");
        }

        return isRoot ? block : throw new FormatException("A block is not closed.");
    }

    private static Token? NextToken(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
            position++;
        if (position == text.Length)
            return null;
        if (text[position] != '"')
            return new Token(text[position++].ToString(), Quoted: false);

        var value = new StringBuilder();
        for (position++; position < text.Length; position++)
        {
            if (text[position] == '"')
            {
                position++;
                return new Token(value.ToString(), Quoted: true);
            }

            if (text[position] == '\\' && position + 1 < text.Length)
                position++;
            value.Append(text[position]);
        }

        throw new FormatException("A quoted string is not closed.");
    }

    private sealed record Token(string Text, bool Quoted);
}
