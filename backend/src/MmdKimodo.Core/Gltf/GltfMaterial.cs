using System.Numerics;
using System.Text.Json;

namespace MmdKimodo.Core.Gltf;

public enum GltfAlphaMode { Opaque, Mask, Blend }

/// <summary>Plain glTF or MToon (VRM) material. Colors are sRGB 0..1, as PMX stores them.</summary>
public sealed record GltfMaterial
{
    public required string Name { get; init; }
    public Vector4 Color { get; init; } = Vector4.One;
    public int Texture { get; init; } = -1;
    /// <summary>Applied to the texture coordinates.</summary>
    public Matrix3x2 UvTransform { get; init; } = Matrix3x2.Identity;
    /// <summary>Color of the shadow side, or null when the material is unlit.</summary>
    public Vector3? ShadeColor { get; init; }
    public float ShadingToony { get; init; } = 0.9f;
    public float ShadingShift { get; init; }
    /// <summary>Added by view-space normal, like a sphere map but in linear light.</summary>
    public int MatcapTexture { get; init; } = -1;
    public GltfAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    public int RenderQueue { get; init; }
    /// <summary>Outline width in meters (0: none).</summary>
    public float OutlineWidth { get; init; }
    public Vector3 OutlineColor { get; init; }

    /// <summary>MMD draws in material order: solid ones first, then blended ones by their render queue.</summary>
    public (int, int) DrawOrder => ((int)AlphaMode, AlphaMode == GltfAlphaMode.Blend ? RenderQueue : 0);
}

internal static class GltfMaterialReader
{
    /// <summary>glTF material, with the VRM 1.0 MToon extension when present.</summary>
    public static GltfMaterial Read(JsonElement m, int index)
    {
        var pbr = m.Prop("pbrMetallicRoughness");
        var ext = m.Prop("extensions");
        var mtoon = ext.Prop("VRMC_materials_mtoon");
        var texture = pbr.Prop("baseColorTexture");
        var transform = texture.Prop("extensions").Prop("KHR_texture_transform");
        var offset = transform.Floats("offset", 0, 0);
        var scale = transform.Floats("scale", 1, 1);
        var c = pbr.Floats("baseColorFactor", 1, 1, 1, 1);
        var color = new Vector4(ToSrgb(new Vector3(c[0], c[1], c[2])), c[3]);
        bool unlit = mtoon is null && ext.Prop("KHR_materials_unlit") is not null;
        return new GltfMaterial
        {
            Name = MaterialName(m, index),
            Color = color,
            Texture = texture.Int("index"),
            UvTransform = new Matrix3x2(scale[0], 0, 0, scale[1], offset[0], offset[1]),
            ShadeColor = unlit ? null
                : mtoon is not null ? ToSrgb(mtoon.Vec3("shadeColorFactor"))
                // Plain glTF materials have no shade color: a neutral, soft shadow.
                : 0.75f * new Vector3(color.X, color.Y, color.Z),
            ShadingToony = mtoon is null ? 0.5f : mtoon.Float("shadingToonyFactor", 0.9f),
            ShadingShift = mtoon.Float("shadingShiftFactor", 0),
            MatcapTexture = mtoon.Vec3("matcapFactor", Vector3.One) == Vector3.Zero ? -1 : mtoon.Prop("matcapTexture").Int("index"),
            AlphaMode = m.Str("alphaMode") switch { "MASK" => GltfAlphaMode.Mask, "BLEND" => GltfAlphaMode.Blend, _ => GltfAlphaMode.Opaque },
            AlphaCutoff = m.Float("alphaCutoff", 0.5f),
            DoubleSided = m.Bool("doubleSided"),
            RenderQueue = mtoon.Int("renderQueueOffsetNumber", 0),
            OutlineWidth = mtoon.Str("outlineWidthMode") is null or "none" ? 0 : mtoon.Float("outlineWidthFactor", 0),
            OutlineColor = ToSrgb(mtoon.Vec3("outlineColorFactor")),
        };
    }

    public static string MaterialName(JsonElement m, int index) => m.Str("name") is { Length: > 0 } n ? n : $"material_{index}";

    private static Vector3 ToSrgb(Vector3 linear) => new(ToSrgb(linear.X), ToSrgb(linear.Y), ToSrgb(linear.Z));

    private static float ToSrgb(float v)
        => v <= 0 ? 0 : v >= 1 ? 1 : v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;
}
