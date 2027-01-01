using System.Numerics;
using System.Text.Json;
using MmdKimodo.Core.Gltf;

namespace MmdKimodo.Tests;

public class GltfMaterialTests
{
    private static GltfMaterial Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return GltfMaterialReader.ReadPbr(doc.RootElement, 0);
    }

    private static GltfMaterial Pbr(float metallic, float roughness) => Read($$"""
        { "pbrMetallicRoughness": { "baseColorFactor": [1, 0, 0, 1], "metallicFactor": {{metallic}}, "roughnessFactor": {{roughness}} } }
        """);

    [Theory]
    [InlineData(0.3f)]
    [InlineData(0.5f)]
    [InlineData(0.9f)]
    public void ExponentKeepsTheRoughness(float roughness)
    {
        // Same formula as specularityToRoughness in the viewer.
        double back = Math.Sqrt(Math.Sqrt(2 / (Pbr(0, roughness).Specularity + 2)));
        Assert.Equal(roughness, back, 0.001);
    }

    [Fact]
    public void HighlightDependsOnMetalnessAndRoughness()
    {
        var plastic = Pbr(0, 0.4f).Specular;
        Assert.Equal(plastic.X, plastic.Y); // non-metals reflect white
        Assert.True(plastic.X > Pbr(0, 0.7f).Specular.X);
        Assert.Equal(Vector3.Zero, Pbr(0, 1).Specular);
        Assert.Equal(new Vector3(1, 0, 0), Pbr(1, 0.4f).Specular); // metals reflect their color
        Assert.True(float.IsFinite(Pbr(1, 0).Specularity));
    }

    [Fact]
    public void ValuesInATextureAreAssumedToBeMedium()
    {
        var m = Read("""{ "pbrMetallicRoughness": { "metallicRoughnessTexture": { "index": 0 } } }""");
        Assert.Equal(Read("""{ "pbrMetallicRoughness": { "metallicFactor": 0, "roughnessFactor": 0.5 } }"""), m);
    }

    [Fact]
    public void UnlitMaterialsHaveNoShadingAndNoHighlight()
    {
        var m = Read("""{ "pbrMetallicRoughness": { "metallicFactor": 0, "roughnessFactor": 0.2 }, "extensions": { "KHR_materials_unlit": {} } }""");
        Assert.Null(m.ShadeColor);
        Assert.Equal(Vector3.Zero, m.Specular);
    }

    [Fact]
    public void ReadsTheTextureTransform()
    {
        // The example of KHR_texture_transform: the lower left quadrant, turned by 90 degrees.
        var m = Read("""
            { "pbrMetallicRoughness": { "baseColorTexture": { "index": 0, "texCoord": 1, "extensions": { "KHR_texture_transform":
              { "offset": [0, 1], "rotation": 1.57079632679, "scale": [0.5, 0.5] } } } } }
            """);
        Assert.Equal(1, m.TexCoord);
        Assert.True(Vector2.Distance(new Vector2(0, 1), Vector2.Transform(Vector2.Zero, m.UvTransform)) < 1e-5f);
        Assert.True(Vector2.Distance(new Vector2(0.5f, 0.5f), Vector2.Transform(Vector2.One, m.UvTransform)) < 1e-5f);
    }
}
