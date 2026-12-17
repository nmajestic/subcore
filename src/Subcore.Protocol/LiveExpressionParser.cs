using System.Globalization;
using System.Text;

namespace Subcore.Link;

public static partial class LiveExpressionEvaluator
{
    private enum TokenKind
    {
        Eof,
        Identifier,
        Number,
        String,
        Dot,
        QuestionDot,
        Colon,
        DoubleColon,
        LParen,
        RParen,
        LBracket,
        RBracket,
        Comma,
        Arrow,
        EqEq,
        NotEq,
        Lt,
        LtEq,
        Gt,
        GtEq,
        AndAnd,
        OrOr,
        Bang,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        var i = 0;

        while (i < input.Length)
        {
            var ch = input[i];

            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == ';')
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Statement separators (';') are not allowed in read-only eval.");

            if (ch is '"' or '\'')
            {
                var start = i;
                var quote = ch;
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < input.Length)
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        sb.Append(input[i + 1] switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            var other => other,
                        });
                        i += 2;
                        continue;
                    }

                    if (input[i] == quote)
                    {
                        i++;
                        closed = true;
                        break;
                    }

                    sb.Append(input[i]);
                    i++;
                }

                if (!closed)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Unterminated string literal in expression.");

                tokens.Add(new Token(TokenKind.String, sb.ToString(), start));
                continue;
            }

            if (char.IsDigit(ch))
            {
                var start = i;
                var seenDot = false;
                while (i < input.Length && (char.IsDigit(input[i]) || (!seenDot && input[i] == '.' && i + 1 < input.Length && char.IsDigit(input[i + 1]))))
                {
                    if (input[i] == '.')
                        seenDot = true;
                    i++;
                }

                tokens.Add(new Token(TokenKind.Number, input[start..i], start));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_'))
                    i++;

                var ident = input[start..i];
                if (string.Equals(ident, "new", StringComparison.Ordinal))
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Object allocation ('new') is not allowed in read-only eval.");

                tokens.Add(new Token(TokenKind.Identifier, ident, start));
                continue;
            }

            var next = i + 1 < input.Length ? input[i + 1] : '\0';

            if (ch == '=' && next == '>')
            {
                tokens.Add(new Token(TokenKind.Arrow, "=>", i));
                i += 2;
                continue;
            }

            if (ch == '=' && next == '=')
            {
                tokens.Add(new Token(TokenKind.EqEq, "==", i));
                i += 2;
                continue;
            }

            if (ch == '=')
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Assignments ('=') are not allowed in read-only eval.");

            if (ch == '!' && next == '=')
            {
                tokens.Add(new Token(TokenKind.NotEq, "!=", i));
                i += 2;
                continue;
            }

            if (ch == '<' && next == '=')
            {
                tokens.Add(new Token(TokenKind.LtEq, "<=", i));
                i += 2;
                continue;
            }

            if (ch == '>' && next == '=')
            {
                tokens.Add(new Token(TokenKind.GtEq, ">=", i));
                i += 2;
                continue;
            }

            if (ch == '&' && next == '&')
            {
                tokens.Add(new Token(TokenKind.AndAnd, "&&", i));
                i += 2;
                continue;
            }

            if (ch == '|' && next == '|')
            {
                tokens.Add(new Token(TokenKind.OrOr, "||", i));
                i += 2;
                continue;
            }

            if (ch == '?' && next == '.')
            {
                tokens.Add(new Token(TokenKind.QuestionDot, "?.", i));
                i += 2;
                continue;
            }

            if (ch == ':' && next == ':')
            {
                tokens.Add(new Token(TokenKind.DoubleColon, "::", i));
                i += 2;
                continue;
            }

            if ((ch == '+' && next is '+' or '=')
                || (ch == '-' && next is '-' or '=')
                || (ch == '*' && next == '=')
                || (ch == '/' && next == '='))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Mutating operator '{ch}{next}' is not allowed in read-only eval.");
            }

            var kind = ch switch
            {
                '.' => TokenKind.Dot,
                ':' => TokenKind.Colon,
                '(' => TokenKind.LParen,
                ')' => TokenKind.RParen,
                '[' => TokenKind.LBracket,
                ']' => TokenKind.RBracket,
                ',' => TokenKind.Comma,
                '<' => TokenKind.Lt,
                '>' => TokenKind.Gt,
                '!' => TokenKind.Bang,
                '+' => TokenKind.Plus,
                '-' => TokenKind.Minus,
                '*' => TokenKind.Star,
                '/' => TokenKind.Slash,
                '%' => TokenKind.Percent,
                _ => throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unexpected character '{ch}' at position {i} in expression."),
            };

            tokens.Add(new Token(kind, ch.ToString(), i));
            i++;
        }

        tokens.Add(new Token(TokenKind.Eof, string.Empty, input.Length));
        return tokens;
    }

    private abstract record ExprNode;
    private sealed record LiteralNode(object? Value) : ExprNode;
    private sealed record IdentNode(string Name) : ExprNode;
    private sealed record RootNode(string Kind, string Arg) : ExprNode;
    private sealed record StaticChainNode(IReadOnlyList<string> Parts) : ExprNode;
    private sealed record MemberNode(ExprNode Target, string Name, bool NullConditional) : ExprNode;
    private sealed record CompNode(ExprNode Target, string TypeName, bool NullConditional) : ExprNode;
    private sealed record IndexNode(ExprNode Target, ExprNode IndexExpr) : ExprNode;
    private sealed record CallNode(ExprNode Target, string MethodName, IReadOnlyList<ExprNode> Args, bool NullConditional) : ExprNode;
    private sealed record LambdaNode(string ParamName, ExprNode Body) : ExprNode;
    private sealed record UnaryNode(TokenKind Op, ExprNode Operand) : ExprNode;
    private sealed record BinaryNode(TokenKind Op, ExprNode Left, ExprNode Right) : ExprNode;

    private sealed class Parser(List<Token> tokens, string raw)
    {
        private int _pos;

        private Token Current => tokens[_pos];
        private Token Peek(int offset) => _pos + offset < tokens.Count ? tokens[_pos + offset] : tokens[^1];

        private Token Advance()
        {
            var t = Current;
            if (_pos < tokens.Count - 1)
                _pos++;
            return t;
        }

        private bool Match(TokenKind kind)
        {
            if (Current.Kind != kind)
                return false;
            Advance();
            return true;
        }

        private Token Expect(TokenKind kind, string expected)
        {
            if (Current.Kind != kind)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Expected {expected} at position {Current.Position} in '{raw}', got '{Current.Text}'.");
            }

            return Advance();
        }

        public void EnsureEnd()
        {
            if (Current.Kind != TokenKind.Eof)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Unexpected token '{Current.Text}' at position {Current.Position} in '{raw}'.");
            }
        }

        public ExprNode ParseExpression() => ParseOr();

        private ExprNode ParseOr()
        {
            var left = ParseAnd();
            while (Match(TokenKind.OrOr))
                left = new BinaryNode(TokenKind.OrOr, left, ParseAnd());
            return left;
        }

        private ExprNode ParseAnd()
        {
            var left = ParseEquality();
            while (Match(TokenKind.AndAnd))
                left = new BinaryNode(TokenKind.AndAnd, left, ParseEquality());
            return left;
        }

        private ExprNode ParseEquality()
        {
            var left = ParseRelational();
            while (Current.Kind is TokenKind.EqEq or TokenKind.NotEq)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseRelational());
            }
            return left;
        }

        private ExprNode ParseRelational()
        {
            var left = ParseAdditive();
            while (Current.Kind is TokenKind.Lt or TokenKind.LtEq or TokenKind.Gt or TokenKind.GtEq)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseAdditive());
            }
            return left;
        }

        private ExprNode ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseMultiplicative());
            }
            return left;
        }

        private ExprNode ParseMultiplicative()
        {
            var left = ParseUnary();
            while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseUnary());
            }
            return left;
        }

        private ExprNode ParseUnary()
        {
            if (Current.Kind is TokenKind.Bang or TokenKind.Minus)
            {
                var op = Advance().Kind;
                return new UnaryNode(op, ParseUnary());
            }

            return ParsePostfix();
        }

        private ExprNode ParsePostfix()
        {
            var expr = ParsePrimary();

            while (true)
            {
                if (Current.Kind is TokenKind.Dot or TokenKind.QuestionDot)
                {
                    var nullCond = Advance().Kind == TokenKind.QuestionDot;
                    var name = Expect(TokenKind.Identifier, "member name").Text;

                    if (string.Equals(name, "comp", StringComparison.OrdinalIgnoreCase) && Match(TokenKind.Colon))
                    {
                        var compTypeName = ParseQualifiedTypeArg();
                        expr = new CompNode(expr, compTypeName, nullCond);
                        continue;
                    }

                    if (Match(TokenKind.LParen))
                    {
                        var args = ParseArgumentList();
                        expr = new CallNode(expr, name, args, nullCond);
                        continue;
                    }

                    expr = new MemberNode(expr, name, nullCond);
                    continue;
                }

                if (Match(TokenKind.LBracket))
                {
                    var indexExpr = ParseExpression();
                    Expect(TokenKind.RBracket, "']'");
                    expr = new IndexNode(expr, indexExpr);
                    continue;
                }

                break;
            }

            return expr;
        }

        private ExprNode ParsePrimary()
        {
            if (Match(TokenKind.LParen))
            {
                var inner = ParseExpression();
                Expect(TokenKind.RParen, "')'");
                return inner;
            }

            if (Current.Kind == TokenKind.String)
                return new LiteralNode(Advance().Text);

            if (Current.Kind == TokenKind.Number)
            {
                var numText = Advance().Text;
                if (numText.Contains('.')
                    && double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    return new LiteralNode(d);
                }

                if (long.TryParse(numText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                    return new LiteralNode(l is >= int.MinValue and <= int.MaxValue ? (object)(int)l : l);

                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid numeric literal '{numText}'.");
            }

            if (Current.Kind == TokenKind.Identifier)
            {
                var ident = Advance().Text;
                var lower = ident.ToLowerInvariant();

                if (lower == "null")
                    return new LiteralNode(null);
                if (lower == "true")
                    return new LiteralNode(true);
                if (lower == "false")
                    return new LiteralNode(false);

                if (Current.Kind == TokenKind.Colon && lower is "pawn" or "thing" or "def" or "static")
                {
                    Advance();
                    if (lower == "static")
                        return ParseStaticRoot();

                    if (lower == "def")
                    {
                        var firstPart = ParseSelectorToken();
                        if (Match(TokenKind.Colon))
                        {
                            var secondPart = ParseSelectorToken();
                            return new RootNode("def", $"{firstPart}:{secondPart}");
                        }

                        return new RootNode("def", firstPart);
                    }

                    var arg = ParseSelectorToken();
                    return new RootNode(lower, arg);
                }

                if (lower is "game" or "map" or "world")
                    return new RootNode(lower, string.Empty);

                return new IdentNode(ident);
            }

            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unexpected token '{Current.Text}' at position {Current.Position} in '{raw}'.");
        }

        private ExprNode ParseStaticRoot()
        {
            var parts = new List<string> { ParseTypeSegmentToken() };

            while (Current.Kind == TokenKind.Dot
                && Peek(1).Kind == TokenKind.Identifier
                && Peek(2).Kind != TokenKind.LParen
                && !(string.Equals(Peek(1).Text, "comp", StringComparison.OrdinalIgnoreCase) && Peek(2).Kind == TokenKind.Colon))
            {
                Advance();
                parts.Add(ParseTypeSegmentToken());
            }

            if (Current.Kind == TokenKind.DoubleColon)
            {
                Advance();
                var explicitType = string.Join(".", parts);
                var member = Expect(TokenKind.Identifier, "static member name").Text;
                ExprNode root = new StaticChainNode([explicitType]);
                if (Match(TokenKind.LParen))
                    return new CallNode(root, member, ParseArgumentList(), NullConditional: false);
                return new MemberNode(root, member, NullConditional: false);
            }

            return new StaticChainNode(parts);
        }

        private string ParseTypeSegmentToken()
        {
            var part = Expect(TokenKind.Identifier, "type or member name").Text;
            var sb = new StringBuilder(part);
            while (Current.Kind == TokenKind.Plus && Peek(1).Kind == TokenKind.Identifier)
            {
                Advance();
                sb.Append('+').Append(Advance().Text);
            }

            return sb.ToString();
        }

        private string ParseQualifiedTypeArg()
        {
            var sb = new StringBuilder(ParseTypeSegmentToken());
            while (Current.Kind == TokenKind.Dot && Peek(1).Kind == TokenKind.Identifier)
            {
                // Stop before '.' so member access like comp:CompPowerTrader.Props isn't consumed as part of the type name.
                break;
            }

            return sb.ToString();
        }

        private string ParseSelectorToken()
        {
            if (Current.Kind is TokenKind.String or TokenKind.Number or TokenKind.Identifier)
                return Advance().Text;

            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Expected selector argument at position {Current.Position} in '{raw}'.");
        }

        private List<ExprNode> ParseArgumentList()
        {
            var args = new List<ExprNode>();
            if (Match(TokenKind.RParen))
                return args;

            while (true)
            {
                args.Add(ParseArgument());
                if (Match(TokenKind.Comma))
                    continue;

                Expect(TokenKind.RParen, "')'");
                break;
            }

            return args;
        }

        private ExprNode ParseArgument()
        {
            if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Arrow)
            {
                var paramName = Advance().Text;
                Advance();
                var body = ParseExpression();
                return new LambdaNode(paramName, body);
            }

            if (Current.Kind == TokenKind.LParen
                && Peek(1).Kind == TokenKind.Identifier
                && Peek(2).Kind == TokenKind.RParen
                && Peek(3).Kind == TokenKind.Arrow)
            {
                Advance();
                var paramName = Advance().Text;
                Advance();
                Advance();
                var body = ParseExpression();
                return new LambdaNode(paramName, body);
            }

            return ParseExpression();
        }
    }
}
