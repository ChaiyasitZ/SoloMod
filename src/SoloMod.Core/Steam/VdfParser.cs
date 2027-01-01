using System.Text;

namespace SoloMod.Core.Steam;

/// <summary>Either a value or a group of named nodes. Names are compared without regard to case, as Steam does.</summary>
public sealed class VdfNode
{
    private static readonly IReadOnlyDictionary<string, VdfNode> NoChildren = new Dictionary<string, VdfNode>();

    internal VdfNode(string value) => (Value, Children) = (value, NoChildren);

    internal VdfNode(IReadOnlyDictionary<string, VdfNode> children) => Children = children;

    /// <summary>Null for a group.</summary>
    public string? Value { get; }

    public IReadOnlyDictionary<string, VdfNode> Children { get; }
}

/// <summary>Reads Valve's text format, which is used by libraryfolders.vdf and appmanifest_*.acf.</summary>
public static class VdfParser
{
    private enum TokenKind
    {
        Text,
        Open,
        Close,
        End,
    }

    /// <summary>Returns the group around everything in the file. Throws <see cref="FormatException"/> with the line.</summary>
    public static VdfNode Parse(string text)
    {
        var tokens = new Tokenizer(text);
        var root = NewGroup();
        var open = new Stack<Dictionary<string, VdfNode>>([root]);
        string? key = null;
        while (true)
        {
            (TokenKind kind, string value) = tokens.Next();
            switch (kind)
            {
                case TokenKind.Text when key is null:
                    key = value;
                    break;
                case TokenKind.Text:
                    open.Peek()[key] = new VdfNode(value);
                    key = null;
                    break;
                case TokenKind.Open when key is not null:
                    var group = NewGroup();
                    open.Peek()[key] = new VdfNode(group);
                    open.Push(group);
                    key = null;
                    break;
                case TokenKind.Close when key is null && open.Count > 1:
                    open.Pop();
                    break;
                case TokenKind.End when key is null && open.Count == 1:
                    return new VdfNode(root);
                default:
                    throw tokens.Error(kind == TokenKind.End ? "unexpected end of file" : "unexpected bracket");
            }
        }
    }

    private static Dictionary<string, VdfNode> NewGroup() => new(StringComparer.OrdinalIgnoreCase);

    private sealed class Tokenizer(string text)
    {
        private int _position;
        private int _line = 1;

        public FormatException Error(string problem) => new($"Invalid VDF in line {_line}: {problem}.");

        public (TokenKind Kind, string Value) Next()
        {
            SkipSpaceAndComments();
            if (_position == text.Length)
            {
                return (TokenKind.End, "");
            }

            switch (text[_position])
            {
                case '{':
                    _position++;
                    return (TokenKind.Open, "");
                case '}':
                    _position++;
                    return (TokenKind.Close, "");
                case '"':
                    _position++;
                    return (TokenKind.Text, ReadQuoted());
                default:
                    int start = _position;
                    while (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not ('{' or '}' or '"'))
                    {
                        _position++;
                    }

                    return (TokenKind.Text, text[start.._position]);
            }
        }

        private void SkipSpaceAndComments()
        {
            while (_position < text.Length)
            {
                if (text.AsSpan(_position).StartsWith("//"))
                {
                    int end = text.IndexOf('\n', _position);
                    _position = end < 0 ? text.Length : end;
                }
                else if (char.IsWhiteSpace(text[_position]))
                {
                    _line += text[_position] == '\n' ? 1 : 0;
                    _position++;
                }
                else
                {
                    return;
                }
            }
        }

        private string ReadQuoted()
        {
            var result = new StringBuilder();
            FormatException unclosed = Error("a quotation mark is never closed");
            for (; _position < text.Length; _position++)
            {
                char c = text[_position];
                if (c == '"')
                {
                    _position++;
                    return result.ToString();
                }

                if (c == '\\' && _position + 1 < text.Length && text[_position + 1] is '\\' or '"')
                {
                    c = text[++_position];
                }

                _line += c == '\n' ? 1 : 0;
                result.Append(c);
            }

            throw unclosed;
        }
    }
}
