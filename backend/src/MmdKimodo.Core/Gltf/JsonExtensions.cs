using System.Numerics;
using System.Text.Json;

namespace MmdKimodo.Core.Gltf;

/// <summary>Lenient access to optional glTF / VRM properties (missing or null = default).</summary>
internal static class JsonExtensions
{
    public static JsonElement? Prop(this JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static JsonElement? Prop(this JsonElement? e, string name) => e?.Prop(name);

    /// <summary>Elements of an array property, or nothing.</summary>
    public static JsonElement[] Items(this JsonElement? e, string name)
        => e.Prop(name) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToArray() : [];

    public static JsonElement[] Items(this JsonElement e, string name) => ((JsonElement?)e).Items(name);

    public static int Int(this JsonElement? e, string name, int fallback = -1)
        => e.Prop(name) is { ValueKind: JsonValueKind.Number } v ? (v.TryGetInt32(out var i) ? i : (int)v.GetDouble()) : fallback;

    public static int Int(this JsonElement e, string name, int fallback = -1) => ((JsonElement?)e).Int(name, fallback);

    public static float Float(this JsonElement? e, string name, float fallback)
        => e.Prop(name) is { ValueKind: JsonValueKind.Number } v && float.IsFinite(v.GetSingle()) ? v.GetSingle() : fallback;

    public static float Float(this JsonElement e, string name, float fallback) => ((JsonElement?)e).Float(name, fallback);

    public static string? Str(this JsonElement? e, string name)
        => e.Prop(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static string? Str(this JsonElement e, string name) => ((JsonElement?)e).Str(name);

    public static bool Bool(this JsonElement? e, string name)
        => e.Prop(name) is { ValueKind: JsonValueKind.True };

    public static bool Bool(this JsonElement e, string name) => ((JsonElement?)e).Bool(name);

    /// <summary>Number array property, padded with <paramref name="fallback"/>'s values.</summary>
    public static float[] Floats(this JsonElement? e, string name, params float[] fallback)
    {
        var o = (float[])fallback.Clone();
        var a = e.Items(name);
        for (int i = 0; i < Math.Min(a.Length, o.Length); i++) o[i] = a[i].GetSingle();
        return o;
    }

    public static Vector3 Vec3(this JsonElement? e, string name, Vector3 fallback = default)
    {
        var a = e.Floats(name, fallback.X, fallback.Y, fallback.Z);
        return new Vector3(a[0], a[1], a[2]);
    }

    public static Vector3 Vec3(this JsonElement e, string name, Vector3 fallback = default) => ((JsonElement?)e).Vec3(name, fallback);

    /// <summary>VRM 0.x vector: an { x, y, z } object.</summary>
    public static Vector3 XyzObject(this JsonElement? e, string name, Vector3 fallback = default)
        => e.Prop(name) is { } o ? new Vector3(o.Float("x", 0), o.Float("y", 0), o.Float("z", 0)) : fallback;
}
