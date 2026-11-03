using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace LeetCoach.Harness;

/// <summary>A Test Case's input can't be turned into arguments for the solution's method.</summary>
public sealed class HarnessInputException(string message) : Exception(message);

/// <summary>The solution returned something that can't be turned into JSON.</summary>
public sealed class HarnessOutputException(string message) : Exception(message);

/// <summary>Converts between Test Case JSON and the CLR values a solution takes and returns (spec §6.1).</summary>
public static class ValueConverter
{
    /// <summary>Linked lists and trees bigger than this are treated as broken (or cyclic).</summary>
    public const int MaxNodes = 2_000_000;

    public static object?[] ArgumentsFromJson(string inputJson, IReadOnlyList<ParameterInfo> parameters)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(inputJson);
        }
        catch (JsonException ex)
        {
            throw new HarnessInputException($"The input isn't valid JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new HarnessInputException("The input must be a JSON array with one value per parameter.");
            }

            if (root.GetArrayLength() != parameters.Count)
            {
                throw new HarnessInputException(
                    $"Expected {parameters.Count} argument(s) but the input has {root.GetArrayLength()}.");
            }

            var arguments = new object?[parameters.Count];
            var i = 0;
            foreach (var element in root.EnumerateArray())
            {
                var parameter = parameters[i];
                try
                {
                    // A sequence object (spec §12.5) is only for a parameter, not a value nested inside one.
                    arguments[i] = element.ValueKind == JsonValueKind.Object && SequenceObjects.IsSequenceType(parameter.ParameterType, out var itemType)
                        ? SequenceObjects.Build(element, itemType)
                        : FromJson(element, parameter.ParameterType);
                    if (arguments[i] is SequenceProbe probe)
                    {
                        probe.Name = parameter.Name ?? probe.Name;
                    }
                }
                catch (HarnessInputException ex)
                {
                    throw new HarnessInputException($"Argument '{parameter.Name}': {ex.Message}");
                }

                i++;
            }

            return arguments;
        }
    }

    public static object? FromJson(JsonElement element, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return element.ValueKind == JsonValueKind.Null ? null : FromJson(element, underlying);
        }

        if (type == typeof(int))
        {
            return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value)
                ? value
                : throw Mismatch("an int", element);
        }

        if (type == typeof(long))
        {
            return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var value)
                ? value
                : throw Mismatch("a long", element);
        }

        if (type == typeof(double))
        {
            return element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var value)
                ? value
                : throw Mismatch("a number", element);
        }

        if (type == typeof(decimal))
        {
            // Read from the JSON text, not through double, so 0.1 stays exactly 0.1 (spec §12.4).
            return element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var value)
                ? value
                : throw Mismatch("a decimal number", element);
        }

        if (type == typeof(bool))
        {
            return element.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Mismatch("true or false", element),
            };
        }

        if (type == typeof(char))
        {
            return element.ValueKind == JsonValueKind.String && element.GetString() is { Length: 1 } text
                ? text[0]
                : throw Mismatch("a single-character string", element);
        }

        if (type == typeof(string))
        {
            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null => null,
                _ => throw Mismatch("a string", element),
            };
        }

        if (element.ValueKind == JsonValueKind.Null && !type.IsValueType)
        {
            return null;
        }

        if (type == typeof(ListNode))
        {
            return BuildList(RequireArray(element));
        }

        if (type == typeof(TreeNode))
        {
            return BuildTree(RequireArray(element));
        }

        if (type.IsArray && type.GetElementType() is { } elementType)
        {
            var items = RequireArray(element);
            var array = Array.CreateInstance(elementType, items.GetArrayLength());
            var i = 0;
            foreach (var item in items.EnumerateArray())
            {
                array.SetValue(FromJson(item, elementType), i++);
            }

            return array;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            return BuildDictionary(element, type);
        }

        if (ProvidedRecords.IsRecord(type))
        {
            return ProvidedRecords.FromJson(element, type);
        }

        if (type.IsGenericType && type.GetGenericArguments() is [var itemType])
        {
            var listType = typeof(List<>).MakeGenericType(itemType);
            if (type.IsAssignableFrom(listType))
            {
                var list = (IList)Activator.CreateInstance(listType)!;
                foreach (var item in RequireArray(element).EnumerateArray())
                {
                    list.Add(FromJson(item, itemType));
                }

                return list;
            }
        }

        throw new HarnessInputException($"Parameters of type {type.Name} aren't supported.");
    }

    /// <summary>
    /// Whether a value of this type is fully built when the method returns: v1's scalars, arrays, lists, linked lists and
    /// trees. Anything else (an <c>IEnumerable&lt;T&gt;</c> above all, but also a record or dictionary that may hold one)
    /// can still run the solution's code while it is written out, so the harness writes it on the solution's thread,
    /// under the Time Limit (spec §12.4).
    /// </summary>
    public static bool IsBuiltOnReturn(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsPrimitive || type == typeof(string) || type == typeof(ListNode) || type == typeof(TreeNode) || type == typeof(void))
        {
            return true;
        }

        if (type.IsArray)
        {
            return type.GetElementType() is { } element && IsBuiltOnReturn(element);
        }

        return type.IsGenericType
            && type.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IList<>) || definition == typeof(List<>))
            && IsBuiltOnReturn(type.GetGenericArguments()[0]);
    }

    /// <summary>Serialises a value to JSON, failing if the result would exceed <paramref name="maxBytes"/>.</summary>
    public static string ToJson(object? value, int maxBytes)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { SkipValidation = false }))
        {
            Write(writer, value, maxBytes, depth: 0);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, object? value, int maxBytes, int depth)
    {
        if (writer.BytesCommitted + writer.BytesPending > maxBytes)
        {
            throw new HarnessOutputException($"The output is larger than {maxBytes / (1024 * 1024)} MB.");
        }

        if (depth > 64)
        {
            throw new HarnessOutputException("The output is nested too deeply.");
        }

        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case char character:
                writer.WriteStringValue(character.ToString());
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case int or long or short or byte or sbyte or ushort or uint:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong unsigned:
                writer.WriteNumberValue(unsigned);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case double or float:
                var real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsFinite(real))
                {
                    writer.WriteNumberValue(real);
                }
                else
                {
                    writer.WriteStringValue(real.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case ListNode head:
                WriteList(writer, head);
                break;
            case TreeNode root:
                WriteTree(writer, root);
                break;
            case IDictionary dictionary:
                WriteDictionary(writer, dictionary, maxBytes, depth);
                break;
            case not null when ProvidedRecords.IsRecord(value.GetType()):
                ProvidedRecords.Write(writer, value, (w, member) => Write(w, member, maxBytes, depth + 1));
                break;
            case IEnumerable items:
                writer.WriteStartArray();
                foreach (var item in items)
                {
                    Write(writer, item, maxBytes, depth + 1);
                }

                writer.WriteEndArray();
                break;
            default:
                throw new HarnessOutputException($"Values of type {value.GetType().Name} can't be compared.");
        }
    }

    /// <summary>
    /// A short description of a (possibly huge) generated argument: small values in full, large collections as
    /// their first few items and a count, e.g. <c>[3,10,6,…] (200,000 values)</c>.
    /// </summary>
    public static string Summarize(object? value, int maxItems = 12)
    {
        if (value is IEnumerable items and not string and not IDictionary)
        {
            var preview = new List<string>();
            var count = 0;
            foreach (var item in items)
            {
                if (count < maxItems)
                {
                    preview.Add(Summarize(item, maxItems: 3));
                }

                count++;
            }

            return count <= maxItems
                ? "[" + string.Join(",", preview) + "]"
                : "[" + string.Join(",", preview) + ",…] (" + count.ToString("N0", CultureInfo.InvariantCulture) + " values)";
        }

        try
        {
            return ToJson(value, 64 * 1024);
        }
        catch (HarnessOutputException)
        {
            // A huge linked list or tree: describing it isn't worth failing the case over.
            return "(too large to show)";
        }
    }

    private static void WriteList(Utf8JsonWriter writer, ListNode head)
    {
        var seen = new HashSet<ListNode>(ReferenceEqualityComparer.Instance);
        writer.WriteStartArray();
        for (var node = head; node is not null; node = node.next)
        {
            if (!seen.Add(node))
            {
                throw new HarnessOutputException("The returned linked list contains a cycle.");
            }

            if (seen.Count > MaxNodes)
            {
                throw new HarnessOutputException("The returned linked list is too long.");
            }

            writer.WriteNumberValue(node.val);
        }

        writer.WriteEndArray();
    }

    /// <summary>Writes a tree in LeetCode's level order, with null for missing children and trailing nulls trimmed.</summary>
    private static void WriteTree(Utf8JsonWriter writer, TreeNode root)
    {
        var seen = new HashSet<TreeNode>(ReferenceEqualityComparer.Instance);
        var order = new List<TreeNode?>();
        var queue = new Queue<TreeNode?>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            order.Add(node);
            if (node is null)
            {
                continue;
            }

            if (!seen.Add(node))
            {
                throw new HarnessOutputException("The returned tree contains a cycle or a shared node.");
            }

            if (seen.Count > MaxNodes)
            {
                throw new HarnessOutputException("The returned tree is too large.");
            }

            queue.Enqueue(node.left);
            queue.Enqueue(node.right);
        }

        var count = order.Count;
        while (count > 0 && order[count - 1] is null)
        {
            count--;
        }

        writer.WriteStartArray();
        for (var i = 0; i < count; i++)
        {
            if (order[i] is { } node)
            {
                writer.WriteNumberValue(node.val);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        writer.WriteEndArray();
    }

    /// <summary>Writes a dictionary as a JSON object, each key in its invariant string form (spec §12.4).</summary>
    private static void WriteDictionary(Utf8JsonWriter writer, IDictionary dictionary, int maxBytes, int depth)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in dictionary)
        {
            writer.WritePropertyName(KeyText(entry.Key));
            Write(writer, entry.Value, maxBytes, depth + 1);
        }

        writer.WriteEndObject();
    }

    private static string KeyText(object key) => key switch
    {
        string text => text,
        char character => character.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => key.ToString() ?? "",
    };

    /// <summary>Builds a <c>Dictionary&lt;K, V&gt;</c> from a JSON object, parsing each property name as a key.</summary>
    private static object BuildDictionary(JsonElement element, Type type)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Mismatch("an object", element);
        }

        var arguments = type.GetGenericArguments();
        var (keyType, valueType) = (arguments[0], arguments[1]);
        var dictionary = (IDictionary)Activator.CreateInstance(type)!;
        foreach (var property in element.EnumerateObject())
        {
            var key = ParseKey(property.Name, keyType);
            if (dictionary.Contains(key))
            {
                throw new HarnessInputException($"the key \"{property.Name}\" appears more than once.");
            }

            dictionary.Add(key, FromJson(property.Value, valueType));
        }

        return dictionary;
    }

    private static object ParseKey(string text, Type keyType)
    {
        if (keyType == typeof(string))
        {
            return text;
        }

        if (keyType == typeof(int) && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        if (keyType == typeof(long) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var big))
        {
            return big;
        }

        if (keyType == typeof(char) && text.Length == 1)
        {
            return text[0];
        }

        throw new HarnessInputException(keyType == typeof(int) || keyType == typeof(long) || keyType == typeof(char)
            ? $"the key \"{Shorten(text)}\" isn't {(keyType == typeof(char) ? "a single character" : "a whole number")}."
            : $"dictionaries with {keyType.Name} keys aren't supported.");
    }

    private static string Shorten(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private static ListNode? BuildList(JsonElement items)
    {
        ListNode? head = null;
        ListNode? tail = null;
        foreach (var item in items.EnumerateArray())
        {
            var node = new ListNode((int)FromJson(item, typeof(int))!);
            if (tail is null)
            {
                head = node;
            }
            else
            {
                tail.next = node;
            }

            tail = node;
        }

        return head;
    }

    private static TreeNode? BuildTree(JsonElement items)
    {
        var values = items.EnumerateArray().ToList();
        if (values.Count == 0 || values[0].ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var root = new TreeNode((int)FromJson(values[0], typeof(int))!);
        var parents = new Queue<TreeNode>();
        parents.Enqueue(root);
        var index = 1;
        while (parents.Count > 0 && index < values.Count)
        {
            var parent = parents.Dequeue();
            parent.left = NextChild(values, ref index, parents);
            parent.right = NextChild(values, ref index, parents);
        }

        return root;
    }

    private static TreeNode? NextChild(List<JsonElement> values, ref int index, Queue<TreeNode> parents)
    {
        if (index >= values.Count)
        {
            return null;
        }

        var value = values[index++];
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var child = new TreeNode((int)FromJson(value, typeof(int))!);
        parents.Enqueue(child);
        return child;
    }

    private static JsonElement RequireArray(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element : throw Mismatch("an array", element);

    internal static HarnessInputException Mismatch(string expected, JsonElement actual)
    {
        var raw = actual.GetRawText();
        if (raw.Length > 40)
        {
            raw = raw[..40] + "…";
        }

        return new HarnessInputException($"expected {expected}, but got {raw}.");
    }
}
