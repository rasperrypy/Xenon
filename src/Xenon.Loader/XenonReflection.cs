using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Xenon.Core.Packages;

namespace Xenon.Loader;

/// <summary>Reflection helpers. The loader never links against Assembly-CSharp; every game type is looked up by name.</summary>
internal static class XenonReflection
{
    private static readonly object TypeGate = new();
    private static readonly Dictionary<string, Type?> TypeCache = new(StringComparer.Ordinal);

    public static Type? Type(string name)
    {
        lock (TypeGate)
        {
            if (TypeCache.TryGetValue(name, out var cached)) return cached;
            Type? found = null;
            try { found = AccessTools.TypeByName(name); }
            catch { /* not loaded yet */ }
            TypeCache[name] = found;
            return found;
        }
    }

    public static void ClearTypeCache()
    {
        lock (TypeGate) TypeCache.Clear();
    }

    public static FieldInfo? FindField(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
            if (field != null) return field;
        }
        return null;
    }

    public static PropertyInfo? FindProperty(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var property = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
            if (property != null && property.GetIndexParameters().Length == 0) return property;
        }
        return null;
    }

    public static object? GetMember(object? target, string name)
    {
        if (target == null) return null;
        var type = target.GetType();
        var field = FindField(type, name);
        if (field != null)
        {
            try { return field.GetValue(target); } catch { return null; }
        }
        var property = FindProperty(type, name);
        if (property != null)
        {
            try { return property.GetValue(target, null); } catch { return null; }
        }
        return null;
    }

    public static bool TrySetMember(object target, string name, object? value)
    {
        var type = target.GetType();
        var field = FindField(type, name);
        if (field != null)
        {
            try { field.SetValue(target, value); return true; } catch { return false; }
        }
        var property = FindProperty(type, name);
        if (property != null && property.CanWrite)
        {
            try { property.SetValue(target, value, null); return true; } catch { return false; }
        }
        return false;
    }

    public static object? GetStaticMember(Type type, string name)
    {
        var field = type.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
        if (field != null)
        {
            try { return field.GetValue(null); } catch { return null; }
        }
        var property = type.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
        if (property != null)
        {
            try { return property.GetValue(null, null); } catch { return null; }
        }
        return null;
    }

    public static bool TrySetStaticMember(Type type, string name, object? value)
    {
        var field = type.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
        if (field != null)
        {
            try { field.SetValue(null, value); return true; } catch { return false; }
        }
        var property = type.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
        if (property != null && property.CanWrite)
        {
            try { property.SetValue(null, value, null); return true; } catch { return false; }
        }
        return false;
    }

    public static object? InvokeMember(object? target, string name, params object?[] args)
    {
        if (target == null) return null;
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;
            var methods = target.GetType().GetMethods(flags).Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) && m.GetParameters().Length == args.Length).ToList();
            foreach (var method in methods)
            {
                try { return method.Invoke(target, args); } catch { /* try next overload */ }
            }
        }
        catch { /* ignore */ }
        return null;
    }

    public static string StringMember(object? target, string name) => GetMember(target, name) as string ?? string.Empty;

    public static bool TrySetPath(object root, string path, JsonElement value, out string error)
    {
        error = string.Empty;
        if (root == null) { error = "Target object is null."; return false; }
        var segments = (path ?? string.Empty).Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) { error = "Field path is empty."; return false; }
        return TrySetRecursive(root, segments, 0, value, out error);
    }

    private static bool TrySetRecursive(object current, string[] segments, int index, JsonElement value, out string error)
    {
        error = string.Empty;
        var type = current.GetType();
        var name = segments[index];
        var field = FindField(type, name);
        var property = field == null ? FindProperty(type, name) : null;
        if (field == null && property == null)
        {
            error = $"Field '{name}' was not found on {type.Name}.";
            return false;
        }

        var memberType = field != null ? field.FieldType : property!.PropertyType;
        if (index == segments.Length - 1)
        {
            if (!TryConvert(value, memberType, out var converted, out error)) return false;
            try
            {
                if (field != null) field.SetValue(current, converted);
                else property!.SetValue(current, converted, null);
                return true;
            }
            catch (Exception ex)
            {
                error = $"{type.Name}.{name}: {ex.InnerException?.Message ?? ex.Message}";
                return false;
            }
        }

        object? child;
        try { child = field != null ? field.GetValue(current) : property!.GetValue(current, null); }
        catch (Exception ex) { error = $"{type.Name}.{name}: {ex.Message}"; return false; }
        if (child == null) { error = $"{type.Name}.{name} is null."; return false; }

        if (!TrySetRecursive(child, segments, index + 1, value, out error)) return false;
        if (child.GetType().IsValueType)
        {
            try
            {
                if (field != null) field.SetValue(current, child);
                else property!.SetValue(current, child, null);
            }
            catch (Exception ex)
            {
                error = $"{type.Name}.{name}: {ex.InnerException?.Message ?? ex.Message}";
                return false;
            }
        }
        return true;
    }

    public static bool TryConvert(JsonElement value, Type targetType, out object? result, out string error)
    {
        result = null;
        error = string.Empty;
        try
        {
            var underlying = Nullable.GetUnderlyingType(targetType);
            if (underlying != null) targetType = underlying;

            if (targetType == typeof(string))
            {
                result = value.ValueKind == JsonValueKind.String ? value.GetString() : XenValue.Format(value);
                return true;
            }
            if (targetType == typeof(bool))
            {
                switch (value.ValueKind)
                {
                    case JsonValueKind.True: result = true; return true;
                    case JsonValueKind.False: result = false; return true;
                    case JsonValueKind.Number: result = value.GetDouble() != 0; return true;
                    case JsonValueKind.String:
                        if (bool.TryParse(value.GetString(), out var b)) { result = b; return true; }
                        break;
                }
                error = "Expected true or false.";
                return false;
            }
            if (targetType.IsEnum)
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    result = Enum.Parse(targetType, value.GetString()!, true);
                    return true;
                }
                if (value.ValueKind == JsonValueKind.Number)
                {
                    if (value.TryGetInt64(out var l)) { result = Enum.ToObject(targetType, l); return true; }
                    result = Enum.ToObject(targetType, (long)Math.Round(value.GetDouble()));
                    return true;
                }
                error = "Expected a number or enum name.";
                return false;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                if (targetType == typeof(float)) { result = (float)value.GetDouble(); return true; }
                if (targetType == typeof(double)) { result = value.GetDouble(); return true; }
                if (targetType == typeof(decimal)) { result = value.GetDecimal(); return true; }
                if (targetType == typeof(long)) { result = value.TryGetInt64(out var l) ? l : (long)Math.Round(value.GetDouble()); return true; }
                if (targetType == typeof(ulong)) { result = value.TryGetUInt64(out var ul) ? ul : (ulong)Math.Round(value.GetDouble()); return true; }
                if (targetType == typeof(int)) { result = value.TryGetInt32(out var i) ? i : (int)Math.Round(value.GetDouble()); return true; }
                if (targetType == typeof(uint)) { result = value.TryGetUInt32(out var ui) ? ui : (uint)Math.Round(value.GetDouble()); return true; }
                if (targetType == typeof(short)) { result = (short)(value.TryGetInt32(out var s) ? s : Math.Round(value.GetDouble())); return true; }
                if (targetType == typeof(ushort)) { result = (ushort)(value.TryGetUInt32(out var us) ? us : Math.Round(value.GetDouble())); return true; }
                if (targetType == typeof(byte)) { result = (byte)(value.TryGetInt32(out var by) ? by : Math.Round(value.GetDouble())); return true; }
                if (targetType == typeof(sbyte)) { result = (sbyte)(value.TryGetInt32(out var sb) ? sb : Math.Round(value.GetDouble())); return true; }
                if (targetType == typeof(char)) { result = (char)(value.TryGetInt32(out var c) ? c : Math.Round(value.GetDouble())); return true; }
                result = Convert.ChangeType(value.GetDouble(), targetType, CultureInfo.InvariantCulture);
                return true;
            }

            if (value.ValueKind == JsonValueKind.String && targetType != typeof(object))
            {
                var text = value.GetString() ?? string.Empty;
                if (targetType == typeof(float) && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) { result = f; return true; }
                if (targetType == typeof(double) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) { result = d; return true; }
                if (targetType == typeof(int) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) { result = i; return true; }
                if (targetType == typeof(long) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) { result = l; return true; }
            }

            if (value.ValueKind == JsonValueKind.Null) { result = targetType.IsValueType ? Activator.CreateInstance(targetType) : null; return true; }
            result = XenValue.ToObject(value);
            if (result != null && !targetType.IsInstanceOfType(result))
            {
                result = Convert.ChangeType(result, targetType, CultureInfo.InvariantCulture);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"Cannot convert '{value}' to {targetType.Name}: {ex.Message}";
            return false;
        }
    }

    public static IEnumerable<object> Enumerate(object? list)
    {
        if (list == null) yield break;
        if (list is string) yield break;
        if (list is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
                if (item != null) yield return item;
        }
    }

    public static bool IsReferenceOrValueEqual(object? a, object? b)
    {
        if (a == null || b == null) return false;
        if (a is UnityEngine.Object ua && b is UnityEngine.Object ub) return ReferenceEquals(ua, ub);
        return a.Equals(b);
    }
}
