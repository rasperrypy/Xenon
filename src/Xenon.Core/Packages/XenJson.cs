using System;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xenon.Core.Packages;

/// <summary>Single JSON policy for every readable Xenon file.</summary>
public static class XenJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new XenPackageException($"Could not read {typeof(T).Name} from JSON.");

    public static JsonElement ToElement(object? value) =>
        JsonSerializer.SerializeToElement(value, Options);

    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        return document.RootElement.Clone();
    }

    public static JsonElement Clone(JsonElement element) => Parse(element.GetRawText());

    public static bool TryGetObject(JsonElement element, string property, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out value))
            return true;
        value = default;
        return false;
    }
}

/// <summary>Helpers for scalar values stored in an entry's dotted value map.</summary>
public static class XenValue
{
    public static JsonElement From(object? value)
    {
        if (value is JsonElement element) return XenJson.Clone(element);
        if (value is null) return XenJson.Parse("null");
        if (value is string s) return XenJson.ToElement(s);
        if (value is bool b) return XenJson.ToElement(b);
        if (value is float f) return XenJson.ToElement(f);
        if (value is double d) return XenJson.ToElement(d);
        if (value is decimal m) return XenJson.ToElement(m);
        if (value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint || value is long)
            return XenJson.ToElement(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (value is ulong ul) return XenJson.ToElement(ul);
        return XenJson.ToElement(Convert.ToString(value, CultureInfo.InvariantCulture));
    }

    public static object? ToObject(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };
    }

    public static string Format(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            _ => element.GetRawText()
        };
    }

    /// <summary>Parses text an owner typed into the editor, using the old value to choose its type.</summary>
    public static bool TryParse(string text, JsonElement hint, out JsonElement value, out string error)
    {
        text = text ?? string.Empty;
        error = string.Empty;
        var trimmed = text.Trim();

        if (hint.ValueKind == JsonValueKind.String)
        {
            value = XenValue.From(text);
            return true;
        }

        if (hint.ValueKind == JsonValueKind.True || hint.ValueKind == JsonValueKind.False)
        {
            if (bool.TryParse(trimmed, out var b)) { value = XenValue.From(b); return true; }
            error = "Enter true or false.";
            value = default;
            return false;
        }

        if (hint.ValueKind == JsonValueKind.Number)
        {
            if (hint.TryGetInt64(out _) && long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                value = XenValue.From(l);
                return true;
            }
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                value = XenValue.From(d);
                return true;
            }
            error = "Enter a number (use a dot for decimals).";
            value = default;
            return false;
        }

        if (bool.TryParse(trimmed, out var inferredBool)) { value = XenValue.From(inferredBool); return true; }
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inferredLong)) { value = XenValue.From(inferredLong); return true; }
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var inferredDouble) && trimmed.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0)
        {
            value = XenValue.From(inferredDouble);
            return true;
        }
        value = XenValue.From(text);
        return true;
    }

    public static bool ScalarEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind == b.ValueKind)
        {
            switch (a.ValueKind)
            {
                case JsonValueKind.String: return string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal);
                case JsonValueKind.Number:
                    if (a.TryGetInt64(out var al) && b.TryGetInt64(out var bl)) return al == bl;
                    return a.GetDouble().Equals(b.GetDouble());
                case JsonValueKind.True:
                case JsonValueKind.False:
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return true;
            }
        }
        return string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal);
    }
}
