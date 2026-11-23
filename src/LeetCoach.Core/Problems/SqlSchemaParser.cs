namespace LeetCoach.Core.Problems;

public sealed partial class SqlSchema
{
    private sealed record Token(string Text, bool IsName, bool IsBracketed, int Line);

    /// <summary>The schema's tokens, without whitespace and comments. An unclosed comment or name throws a <see cref="SchemaSyntaxException"/>.</summary>
    private static List<Token> Tokenize(string source)
    {
        var tokens = new List<Token>();
        var line = 1;
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '\n')
            {
                line++;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (IsAt(source, i, "--"))
            {
                i = LineCommentEnd(source, i);
            }
            else if (IsAt(source, i, "/*"))
            {
                var end = BlockCommentEnd(source, i, line);
                line += source.AsSpan(i, end - i).Count('\n');
                i = end;
            }
            else if (c == '[')
            {
                var end = BracketedNameEnd(source, i, line);
                tokens.Add(new Token(source[(i + 1)..end], IsName: true, IsBracketed: true, line));
                i = end + 1;
            }
            else if (IsWordStart(c))
            {
                var end = SpanEnd(source, i, IsWordPart);
                tokens.Add(new Token(source[i..end], IsName: true, IsBracketed: false, line));
                i = end;
            }
            else if (char.IsAsciiDigit(c))
            {
                var end = SpanEnd(source, i, char.IsAsciiDigit);
                tokens.Add(new Token(source[i..end], IsName: false, IsBracketed: false, line));
                i = end;
            }
            else
            {
                // Punctuation, and anything else as a token of its own, for the parser to refuse in context (e.g. CHECK (x > 0) as CHECK).
                tokens.Add(new Token(c.ToString(), IsName: false, IsBracketed: false, line));
                i++;
            }
        }

        return tokens;
    }

    private static bool IsAt(string source, int i, string text) => source.AsSpan(i).StartsWith(text, StringComparison.Ordinal);

    private static bool IsWordStart(char c) => char.IsAsciiLetter(c) || c == '_';

    private static bool IsWordPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>The end of the characters from <paramref name="start"/> that are all <paramref name="part"/>.</summary>
    private static int SpanEnd(string source, int start, Func<char, bool> part)
    {
        var i = start;
        while (i < source.Length && part(source[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>Where a <c>--</c> comment ends: at the next line break, which still counts as one.</summary>
    private static int LineCommentEnd(string source, int start)
    {
        var end = source.IndexOf('\n', start);
        return end < 0 ? source.Length : end;
    }

    /// <summary>Just past the <c>*/</c> that closes the <c>/*</c> at <paramref name="start"/>.</summary>
    private static int BlockCommentEnd(string source, int start, int line)
    {
        var end = source.IndexOf("*/", start + 2, StringComparison.Ordinal);
        return end < 0 ? throw new SchemaSyntaxException($"Line {line}: a /* comment is never closed.") : end + 2;
    }

    /// <summary>The <c>]</c> that closes the <c>[</c> at <paramref name="start"/>.</summary>
    private static int BracketedNameEnd(string source, int start, int line)
    {
        var end = source.IndexOf(']', start + 1);
        return end < 0 ? throw new SchemaSyntaxException($"Line {line}: a [name] is never closed.") : end;
    }

    private sealed class SchemaSyntaxException(string message) : Exception(message);

    /// <summary>A recursive-descent reader over the tokens. Every mistake throws a <see cref="SchemaSyntaxException"/> with its line.</summary>
    private sealed partial class Parser(List<Token> tokens)
    {
        private const string NoCheck = "CHECK constraints aren't supported: describe the rule in the statement and keep the Test Cases to it.";

        private int _position;

        public bool AtEnd => _position >= tokens.Count;

        private Token? Current => AtEnd ? null : tokens[_position];

        private int Line => Current?.Line ?? (tokens.Count == 0 ? 1 : tokens[^1].Line);

        public SqlTable CreateTable()
        {
            var name = TableName();
            Expect("(", $"Expected '(' after CREATE TABLE {name}.");
            var columns = new List<SqlColumn>();
            var primaryKey = new List<string>();
            var uniqueKeys = new List<IReadOnlyList<string>>();
            var foreignKeys = new List<SqlForeignKey>();
            do
            {
                if (!TryTableConstraint(primaryKey, uniqueKeys, foreignKeys, name))
                {
                    columns.Add(Column(primaryKey, uniqueKeys, foreignKeys, name));
                }
            }
            while (TryTake(","));

            Expect(")", $"Expected ',' or ')' in CREATE TABLE {name}.");

            // A primary key's columns are NOT NULL, as SQL Server makes them.
            var keyed = columns.Select(c => primaryKey.Any(k => SameName(k, c.Name)) ? c with { IsNullable = false } : c).ToList();
            return new SqlTable(name, keyed, primaryKey, uniqueKeys, foreignKeys);
        }

        public bool IsNext(string text) => Current is { IsName: false } token && token.Text == text;

        public bool IsKeyword(string keyword) => Current is { } token && Is(token, keyword);

        public void Unexpected() =>
            throw Error("unexpected text after the CREATE TABLE statement. A schema holds only CREATE TABLE statements.");

        public bool TryTake(string text)
        {
            if (Current is { IsName: false } token && token.Text == text)
            {
                _position++;
                return true;
            }

            return false;
        }

        /// <summary>A statement's <c>CREATE TABLE name</c>, refusing anything else a script might hold and schema-qualified names.</summary>
        private string TableName()
        {
            if (Current is { IsName: false } stray && stray.Text is not ("(" or ")" or "," or "."))
            {
                throw Error($"unexpected '{stray.Text}'. A schema holds only CREATE TABLE statements.");
            }

            Expect("CREATE", "Each statement must be CREATE TABLE.");
            Expect("TABLE", "Each statement must be CREATE TABLE.");
            var name = Name("a table name");
            if (TryTake("."))
            {
                throw Error($"Write the table name on its own ('{Name("a table name")}'), without a schema such as '{name}.'.");
            }

            return name;
        }

        /// <summary>Reads one table constraint, optionally named, into the keys; false when the next item is a column instead.</summary>
        private bool TryTableConstraint(List<string> primaryKey, List<IReadOnlyList<string>> uniqueKeys, List<SqlForeignKey> foreignKeys, string table)
        {
            var constraintName = TryTakeKeyword("CONSTRAINT") ? Name("a constraint name") : null;
            if (TryTakeKeyword("PRIMARY"))
            {
                Expect("KEY", "Expected KEY after PRIMARY.");
                SetPrimaryKey(primaryKey, NameList(), table);
            }
            else if (TryTakeKeyword("UNIQUE"))
            {
                uniqueKeys.Add(NameList());
            }
            else if (TryTakeKeyword("FOREIGN"))
            {
                Expect("KEY", "Expected KEY after FOREIGN.");
                var from = NameList();
                Expect("REFERENCES", "Expected REFERENCES after FOREIGN KEY (…).");
                var target = Name("the referenced table");
                foreignKeys.Add(new SqlForeignKey(from, target, NameList()));
            }
            else if (TryTakeKeyword("CHECK"))
            {
                throw Error(NoCheck);
            }
            else if (constraintName is not null)
            {
                throw Error($"Expected PRIMARY KEY, UNIQUE or FOREIGN KEY after CONSTRAINT {constraintName}.");
            }
            else
            {
                return false;
            }

            return true;
        }

        private SqlColumn Column(List<string> primaryKey, List<IReadOnlyList<string>> uniqueKeys, List<SqlForeignKey> foreignKeys, string table)
        {
            var name = Name("a column name");
            var column = Type(name);
            bool? nullable = null;
            while (Current is { IsName: true, IsBracketed: false })
            {
                if (TryTakeKeyword("CONSTRAINT"))
                {
                    Name("a constraint name");
                }

                if (TryNullability() is { } value)
                {
                    nullable = SetNullability(nullable, value, name);
                }
                else if (!TryColumnKey(primaryKey, uniqueKeys, foreignKeys, name, table))
                {
                    RefuseUnsupportedOption();
                    break;
                }
            }

            if (nullable is true && primaryKey.Any(k => SameName(k, name)))
            {
                throw Error($"Column '{name}' is NULL but part of the primary key.");
            }

            return column with { IsNullable = nullable ?? true };
        }

        /// <summary>A column's <c>NULL</c> (true) or <c>NOT NULL</c> (false), or null when neither comes next.</summary>
        private bool? TryNullability()
        {
            if (TryTakeKeyword("NOT"))
            {
                Expect("NULL", "Expected NULL after NOT.");
                return false;
            }

            return TryTakeKeyword("NULL") ? true : null;
        }

        /// <summary>Reads a column's <c>PRIMARY KEY</c>, <c>UNIQUE</c> or <c>REFERENCES t(c)</c> into the keys; false when none comes next.</summary>
        private bool TryColumnKey(List<string> primaryKey, List<IReadOnlyList<string>> uniqueKeys, List<SqlForeignKey> foreignKeys, string column, string table)
        {
            if (TryTakeKeyword("PRIMARY"))
            {
                Expect("KEY", "Expected KEY after PRIMARY.");
                SetPrimaryKey(primaryKey, [column], table);
            }
            else if (TryTakeKeyword("UNIQUE"))
            {
                uniqueKeys.Add([column]);
            }
            else if (TryTakeKeyword("REFERENCES"))
            {
                var target = Name("the referenced table");
                foreignKeys.Add(new SqlForeignKey([column], target, NameList()));
            }
            else
            {
                return false;
            }

            return true;
        }

        /// <summary>Refuses the column options SQL Server has but a schema may not use, each with its reason.</summary>
        private void RefuseUnsupportedOption()
        {
            if (Current is { } other && (Is(other, "IDENTITY") || Is(other, "DEFAULT")))
            {
                throw Error($"{other.Text.ToUpperInvariant()} isn't supported: every Test Case gives every column's value.");
            }

            if (Current is { } check && Is(check, "CHECK"))
            {
                throw Error(NoCheck);
            }

            if (Current is { } collate && Is(collate, "COLLATE"))
            {
                throw Error("COLLATE isn't supported: every table uses the judge's case-insensitive collation.");
            }
        }

        private bool? SetNullability(bool? current, bool value, string column) =>
            current is { } set && set != value ? throw Error($"Column '{column}' is declared both NULL and NOT NULL.") : value;

        private void SetPrimaryKey(List<string> primaryKey, IReadOnlyList<string> columns, string table)
        {
            if (primaryKey.Count > 0)
            {
                throw Error($"Table '{table}' declares more than one primary key.");
            }

            primaryKey.AddRange(columns);
        }

        private List<string> NameList()
        {
            Expect("(", "Expected '(' before a list of columns.");
            var names = new List<string>();
            do
            {
                names.Add(Name("a column name"));
            }
            while (TryTake(","));

            Expect(")", "Expected ')' after a list of columns.");
            return names;
        }

        private string Name(string what)
        {
            if (Current is not { IsName: true } token)
            {
                throw Error($"Expected {what}.");
            }

            var name = token.Text;
            if (name.Length is 0 or > MaxNameLength
                || !(char.IsAsciiLetter(name[0]) || name[0] == '_')
                || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                throw Error($"'{name}' isn't a usable name: use letters, digits and underscores, starting with a letter, at most {MaxNameLength} characters.");
            }

            _position++;
            return name;
        }

        private void Expect(string text, string message)
        {
            if (char.IsAsciiLetter(text[0]) ? TryTakeKeyword(text) : TryTake(text))
            {
                return;
            }

            throw Error(message);
        }

        private bool TryTakeKeyword(string keyword)
        {
            if (Current is { } token && Is(token, keyword))
            {
                _position++;
                return true;
            }

            return false;
        }

        private static bool Is(Token token, string keyword) =>
            token is { IsName: true, IsBracketed: false } && string.Equals(token.Text, keyword, StringComparison.OrdinalIgnoreCase);

        private SchemaSyntaxException Error(string message) =>
            new($"Line {Line}: {message}" + (Current is { } token ? $" (at '{token.Text}')" : " (at the end)"));
    }
}
