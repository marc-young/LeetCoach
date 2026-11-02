using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace LeetCoach.Harness;

/// <summary>
/// Converts a Problem's Provided Types (spec §12.4: positional records, compiled into the solution's assembly) to and
/// from JSON objects. A record is built through its positional constructor, matching JSON property names to constructor
/// parameters ignoring case, and written back as an object of its public properties in camelCase.
/// </summary>
internal static class ProvidedRecords
{
    private static readonly ConcurrentDictionary<Type, Shape?> Shapes = new();

    /// <summary>Whether the type is a record class: the compiler gives every one a <c>&lt;Clone&gt;$</c> method.</summary>
    public static bool IsRecord(Type type) => ShapeOf(type) is not null;

    public static object FromJson(JsonElement element, Type type)
    {
        var shape = ShapeOf(type) ?? throw new HarnessInputException($"{type.Name} isn't a record.");
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new HarnessInputException($"expected a {type.Name} object, but got {Preview(element)}.");
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            if (!values.TryAdd(property.Name, property.Value))
            {
                throw new HarnessInputException($"the {type.Name} has \"{property.Name}\" more than once.");
            }
        }

        var parameters = shape.Constructor.GetParameters();
        var arguments = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (!values.Remove(parameter.Name!, out var value))
            {
                throw new HarnessInputException($"the {type.Name} is missing \"{CamelCase(parameter.Name!)}\".");
            }

            try
            {
                arguments[i] = ValueConverter.FromJson(value, parameter.ParameterType);
            }
            catch (HarnessInputException ex)
            {
                throw new HarnessInputException($"{type.Name}.{CamelCase(parameter.Name!)}: {ex.Message}");
            }
        }

        if (values.Count > 0)
        {
            // Usually a typo in the Test Case; ignoring it would silently test something else.
            throw new HarnessInputException($"the {type.Name} has no member \"{values.Keys.First()}\".");
        }

        try
        {
            return shape.Constructor.Invoke(arguments);
        }
        catch (TargetInvocationException ex)
        {
            throw new HarnessInputException($"the {type.Name} couldn't be built: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    public static void Write(Utf8JsonWriter writer, object value, Action<Utf8JsonWriter, object?> writeMember)
    {
        var shape = ShapeOf(value.GetType()) ?? throw new HarnessOutputException($"Values of type {value.GetType().Name} can't be compared.");
        writer.WriteStartObject();
        foreach (var (name, property) in shape.Properties)
        {
            writer.WritePropertyName(name);
            writeMember(writer, property.GetValue(value));
        }

        writer.WriteEndObject();
    }

    private static Shape? ShapeOf(Type type) => Shapes.GetOrAdd(type, static t =>
    {
        if (!t.IsClass || t.IsAbstract || t.IsGenericTypeDefinition || t.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance) is null)
        {
            return null;
        }

        // The positional constructor: the widest public one that isn't the compiler's copy constructor.
        var constructor = t.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(c => c.GetParameters() is not [var only] || only.ParameterType != t)
            .MaxBy(c => c.GetParameters().Length);
        if (constructor is null)
        {
            return null;
        }

        var properties = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.GetMethod is { IsPublic: true })
            .Select(p => (CamelCase(p.Name), p))
            .ToList();
        return new Shape(constructor, properties);
    });

    private static string CamelCase(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    private static string Preview(JsonElement element)
    {
        var raw = element.GetRawText();
        return raw.Length > 40 ? raw[..40] + "…" : raw;
    }

    private sealed record Shape(ConstructorInfo Constructor, List<(string Name, PropertyInfo Property)> Properties);
}
