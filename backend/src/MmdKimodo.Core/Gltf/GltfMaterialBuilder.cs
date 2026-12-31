using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Gltf;

/// <summary>
/// glTF and MToon materials as PMX materials: the shade color and the position and
/// softness of the shading border become a toon image, the matcap a
/// sphere map. Embedded images are handed out as files.
/// </summary>
internal sealed class GltfMaterialBuilder(GlbDocument gltf, GltfMaterial[] materials)
{
    /// <summary>
    /// Ambient share of the base color. MMD's default light is 154/255 = 0.6, so
    /// diffuse × light + ambient gives exactly the source color on the lit side.
    /// </summary>
    private const float Ambient = 0.4f;
    private const int ToonHeight = 64;

    private readonly List<ConvertedTexture> _textures = [];
    private readonly Dictionary<int, int> _imageSlots = [];
    private readonly Dictionary<string, int> _toonSlots = [];

    public ConvertedTexture[] Textures => _textures.ToArray();

    public PmxMaterial Build(int material, int indexCount)
    {
        var m = materials[material];
        var color = new Vector3(m.Color.X, m.Color.Y, m.Color.Z);
        int matcap = TextureSlot(m.MatcapTexture);
        bool edge = m.OutlineWidth > 0;
        return new PmxMaterial
        {
            Name = m.Name,
            // Opaque and cut-out materials ignore the color's alpha as well.
            Diffuse = new Vector4(color, m.AlphaMode == GltfAlphaMode.Blend ? m.Color.W : 1),
            Ambient = color * Ambient,
            Specular = m.Specular,
            Specularity = m.Specularity,
            Flags = PmxMaterialFlags.GroundShadow | PmxMaterialFlags.SelfShadowMap | PmxMaterialFlags.SelfShadow
                | (m.DoubleSided ? PmxMaterialFlags.DoubleSided : 0) | (edge ? PmxMaterialFlags.Edge : 0),
            EdgeColor = new Vector4(m.OutlineColor, 1),
            // VRoid's usual 0.8 mm looks like MMD's usual edge size of just below 1.
            EdgeSize = edge ? Math.Clamp(m.OutlineWidth * 1000, 0.3f, 2) : 0,
            TextureIndex = TextureSlot(m.Texture),
            SphereTextureIndex = matcap,
            SphereMode = (byte)(matcap >= 0 ? 4 : 0),
            ToonIndex = ToonSlot(m, color),
            IndexCount = indexCount,
            AlphaCutoff = m.AlphaMode switch
            {
                GltfAlphaMode.Opaque => 0,
                GltfAlphaMode.Mask => Math.Clamp(m.AlphaCutoff, 0.004f, 1),
                _ => null,
            },
        };
    }

    /// <summary>glTF texture index -> PMX texture index (one per image).</summary>
    private int TextureSlot(int texture)
    {
        if (texture < 0) return -1;
        var t = gltf.Root.Items("textures")[texture];
        int source = t.Prop("extensions").Prop("EXT_texture_webp").Int("source", t.Int("source"));
        if (source < 0) return -1;
        if (_imageSlots.TryGetValue(source, out int slot)) return slot;
        var image = gltf.Root.Items("images")[source];
        int view = image.Int("bufferView");
        if (view < 0) return _imageSlots[source] = -1; // external images are not supported
        var ext = image.Str("mimeType") switch { "image/png" => "png", "image/jpeg" => "jpg", "image/webp" => "webp", _ => "bin" };
        return _imageSlots[source] = Add($"{source:00}_{SafeName(image.Str("name"))}.{ext}", gltf.ViewBytes(view));
    }

    private int Add(string path, byte[] data)
    {
        _textures.Add(new ConvertedTexture(path, data));
        return _textures.Count - 1;
    }

    /// <summary>Keeps the image's name (the viewer guesses hair, skin ... from it) without path characters.</summary>
    private static string SafeName(string? name)
    {
        var safe = new StringBuilder();
        foreach (char c in name ?? "") safe.Append(char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        return safe.Length > 60 ? safe.ToString(0, 60) : safe.ToString();
    }

    private int ToonSlot(GltfMaterial m, Vector3 color)
    {
        if (m.ShadeColor is not { } shade) return -1;
        // The toon image multiplies the lit color, so it holds shade / lit.
        var ratio = new Vector3(Ratio(shade.X, color.X), Ratio(shade.Y, color.Y), Ratio(shade.Z, color.Z));
        if (ratio == Vector3.One) return -1;
        var rows = new Vector3[ToonHeight];
        for (int y = 0; y < ToonHeight; y++)
        {
            // Top row: facing the light (N·L = 1), bottom row: facing away (-1).
            float nl = 1 - 2 * (y + 0.5f) / ToonHeight;
            rows[y] = Vector3.Lerp(ratio, Vector3.One, Shading(nl, m.ShadingShift, m.ShadingToony));
        }
        var bmp = Bmp(rows);
        var key = System.Convert.ToBase64String(bmp);
        if (_toonSlots.TryGetValue(key, out int slot)) return slot;
        return _toonSlots[key] = Add($"shade_{_toonSlots.Count:00}.bmp", bmp);
    }

    private static float Ratio(float shade, float lit) => lit > 1e-3f ? Math.Clamp(shade / lit, 0, 1) : 1;

    /// <summary>MToon 1.0: linearstep(-1 + toony, 1 - toony, N·L + shift).</summary>
    private static float Shading(float nl, float shift, float toony)
    {
        float half = MathF.Max(1 - toony, 1e-3f);
        return Math.Clamp((nl + shift + half) / (2 * half), 0, 1);
    }

    /// <summary>24-bit BMP, 4 pixels wide, one color per row (top first).</summary>
    private static byte[] Bmp(Vector3[] rows)
    {
        const int header = 54, width = 4, stride = width * 3;
        var b = new byte[header + stride * rows.Length];
        b[0] = (byte)'B';
        b[1] = (byte)'M';
        void I32(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);
        I32(2, b.Length);
        I32(10, header);
        I32(14, 40);
        I32(18, width);
        I32(22, rows.Length);
        b[26] = 1;
        b[28] = 24;
        I32(34, stride * rows.Length);
        for (int y = 0; y < rows.Length; y++)
        {
            var c = rows[rows.Length - 1 - y]; // rows are stored bottom-up
            for (int x = 0; x < width; x++)
            {
                int at = header + y * stride + x * 3;
                b[at] = Byte(c.Z);
                b[at + 1] = Byte(c.Y);
                b[at + 2] = Byte(c.X);
            }
        }
        return b;
    }

    private static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255);
}
