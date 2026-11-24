using System.Globalization;

namespace LeetCoach.Core.Problems;

public sealed partial class SqlSchema
{
    /// <summary>The column types a schema may use (spec §13.4): which names are refused, and how each supported one is read.</summary>
    private sealed partial class Parser
    {
        private const string TypeList =
            "Use int, bigint, smallint, tinyint, decimal(p,s), float, real, varchar(n), nvarchar(n), date, datetime2, time or bit.";

        private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
        {
            "char", "nchar", "datetime", "smalldatetime", "datetimeoffset", "money", "smallmoney", "uniqueidentifier",
            "xml", "geography", "geometry", "hierarchyid", "sql_variant", "text", "ntext", "image", "binary", "varbinary",
            "rowversion", "timestamp", "json", "vector",
        };

        /// <summary>How each supported type, by its lower-case names, is read once its name has been taken.</summary>
        private static readonly Dictionary<string, Func<Parser, string, string, SqlColumn>> TypeReaders =
            new (string[] Names, Func<Parser, string, string, SqlColumn> Read)[]
            {
                (["tinyint", "smallint", "int", "bigint"], (_, column, type) => new SqlColumn(column, type, SqlColumnKind.WholeNumber, true, IntegerType: type)),
                (["integer"], (_, column, _) => new SqlColumn(column, "int", SqlColumnKind.WholeNumber, true, IntegerType: "int")),
                (["bit"], (_, column, _) => new SqlColumn(column, "bit", SqlColumnKind.Bit, true)),
                (["date"], (_, column, _) => new SqlColumn(column, "date", SqlColumnKind.Date, true)),
                (["real"], (_, column, _) => Real(column)),
                (["float"], (parser, column, _) => parser.Float(column)),
                (["decimal", "numeric", "dec"], (parser, column, _) => parser.Decimal(column)),
                (["varchar", "nvarchar"], (parser, column, type) => parser.Text(column, type)),
                (["datetime2", "time"], (parser, column, type) => parser.FractionalSeconds(column, type)),
            }
            .SelectMany(family => family.Names, (family, name) => (Name: name, family.Read))
            .ToDictionary(entry => entry.Name, entry => entry.Read, StringComparer.Ordinal);

        private SqlColumn Type(string column)
        {
            var token = Current ?? throw Error($"Expected a type for column '{column}'.");
            if (!token.IsName)
            {
                throw Error($"Expected a type for column '{column}'.");
            }

            // Past the type's name before reading its size, so a size or name error points at what follows it.
            _position++;
            var type = token.Text.ToLowerInvariant();
            if (TypeReaders.TryGetValue(type, out var read))
            {
                return read(this, column, type);
            }

            throw Error(Unsupported.Contains(type)
                ? $"Column '{column}' uses {type}, which isn't supported. {TypeList}"
                : $"Column '{column}' has an unknown type '{token.Text}'. {TypeList}");
        }

        private static SqlColumn Real(string column) => new(column, "real", SqlColumnKind.ApproximateNumber, true, Precision: 24);

        private SqlColumn Float(string column)
        {
            var bits = OptionalNumbers(1).FirstOrDefault(53);
            if (bits is < 1 or > 53)
            {
                throw Error($"float({bits}) for column '{column}': the precision must be between 1 and 53.");
            }

            // SQL Server stores float(1..24) as real and float(25..53) as float.
            return bits <= 24
                ? Real(column)
                : new SqlColumn(column, "float", SqlColumnKind.ApproximateNumber, true, Precision: 53);
        }

        private SqlColumn Decimal(string column)
        {
            var numbers = OptionalNumbers(2);
            var precision = numbers.Count > 0 ? numbers[0] : 18;
            var scale = numbers.Count > 1 ? numbers[1] : 0;
            if (precision is < 1 or > 38 || scale < 0 || scale > precision)
            {
                throw Error($"decimal({precision},{scale}) for column '{column}': the precision must be 1–38 and the scale 0–precision.");
            }

            return new SqlColumn(column, $"decimal({precision},{scale})", SqlColumnKind.ExactNumber, true, precision, scale);
        }

        private SqlColumn Text(string column, string type)
        {
            var unicode = type == "nvarchar";
            var limit = unicode ? 4_000 : 8_000;
            Expect("(", $"{type} needs a length for column '{column}', e.g. {type}(50).");
            int? length;
            if (TryTakeKeyword("MAX"))
            {
                length = null;
            }
            else
            {
                length = Number();
                if (length is < 1 || length > limit)
                {
                    throw Error($"{type}({length}) for column '{column}': the length must be 1–{limit:N0}, or max.");
                }
            }

            Expect(")", $"Expected ')' after the length of column '{column}'.");
            var typeName = $"{type}({(length is { } n ? n.ToString(CultureInfo.InvariantCulture) : "max")})";
            return new SqlColumn(column, typeName, SqlColumnKind.Text, true, MaxLength: length, IsUnicode: unicode);
        }

        /// <summary><c>datetime2</c> and <c>time</c>, with their optional fractional-second digits.</summary>
        private SqlColumn FractionalSeconds(string column, string type)
        {
            var digits = OptionalNumbers(1).FirstOrDefault(7);
            if (digits is < 0 or > 7)
            {
                throw Error($"{type}({digits}) for column '{column}': the fractional-second precision must be 0–7.");
            }

            return new SqlColumn(column, $"{type}({digits})", type == "time" ? SqlColumnKind.Time : SqlColumnKind.DateTime, true, Precision: digits);
        }

        /// <summary>An optional <c>(n)</c> or <c>(n, m)</c> after a type.</summary>
        private List<int> OptionalNumbers(int max)
        {
            var numbers = new List<int>();
            if (!TryTake("("))
            {
                return numbers;
            }

            do
            {
                if (numbers.Count == max)
                {
                    throw Error("Too many numbers in a type's parentheses.");
                }

                numbers.Add(Number());
            }
            while (TryTake(","));

            Expect(")", "Expected ')' after a type's size.");
            return numbers;
        }

        private int Number()
        {
            if (Current is { IsName: false } token && token.Text.All(char.IsAsciiDigit))
            {
                _position++;
                return int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : int.MaxValue;
            }

            throw Error("Expected a number.");
        }
    }
}
