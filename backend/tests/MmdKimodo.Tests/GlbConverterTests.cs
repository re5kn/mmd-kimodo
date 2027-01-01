using System.Numerics;
using System.Text.Json.Nodes;
using MmdKimodo.Core.Gltf;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Tests;

public class GlbConverterTests
{
    private static readonly byte[] Image = [1, 2, 3, 4];

    /// <summary>One triangle in the XY plane facing +Z, on a node 1 m to the right.</summary>
    private static byte[] Sample(Action<JsonObject, GlbBuilder>? change = null)
    {
        var b = new GlbBuilder();
        b.Root["nodes"] = JsonNode.Parse("""[{ "mesh": 0, "translation": [1, 0, 0] }]""");
        b.Root["images"] = new JsonArray(new JsonObject { ["name"] = "wood", ["mimeType"] = "image/png", ["bufferView"] = b.View(Image) });
        b.Root["textures"] = new JsonArray(new JsonObject { ["source"] = 0 });
        b.Root["materials"] = JsonNode.Parse("""
            [
              { "name": "Glass", "alphaMode": "BLEND", "pbrMetallicRoughness": { "baseColorFactor": [1, 1, 1, 0.5] } },
              { "name": "Wood", "doubleSided": true, "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 }, "metallicFactor": 0, "roughnessFactor": 0.5 } }
            ]
            """);
        b.Root["meshes"] = new JsonArray(new JsonObject
        {
            ["primitives"] = new JsonArray(new JsonObject
            {
                ["attributes"] = new JsonObject
                {
                    // The first vertex is not used by the face.
                    ["POSITION"] = b.Floats("VEC3", 9, 9, 9, 0, 0, 0.5f, 1, 0, 0.5f, 0, 1, 0.5f),
                    ["NORMAL"] = b.Floats("VEC3", 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1),
                    ["TEXCOORD_0"] = b.Floats("VEC2", 0, 0, 0, 1, 1, 1, 0, 0),
                },
                ["indices"] = b.Shorts("SCALAR", 1, 2, 3),
                ["material"] = 1,
            }),
        });
        change?.Invoke(b.Root, b);
        return b.Build();
    }

    private static ConvertedModel Convert(Action<JsonObject, GlbBuilder>? change = null) => GlbConverter.Convert(Sample(change), "hammer");

    private static JsonNode Primitive(JsonObject root) => root["meshes"]![0]!["primitives"]![0]!;

    private static void Near(Vector3 expected, Vector3 actual)
        => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");

    /// <summary>Normal that the winding of a face gives. PMX faces are clockwise in its left-handed space.</summary>
    private static Vector3 FaceNormal(PmxModel m, int face)
    {
        var p = m.Indices.Skip(face * 3).Take(3).Select(i => m.Vertices[i].Position).ToArray();
        return Vector3.Normalize(Vector3.Cross(p[1] - p[0], p[2] - p[0]));
    }

    [Fact]
    public void BecomesOnePieceOnOneBone()
    {
        var m = Convert().Model;
        Assert.Equal("hammer", m.Name);
        var bone = Assert.Single(m.Bones);
        Assert.Equal((GlbConverter.BoneName, Vector3.Zero, -1), (bone.Name, bone.Position, bone.Parent));
        Assert.Equal(3, m.Vertices.Length);
        Assert.All(m.Vertices, v => Assert.Equal((PmxWeightType.Bdef1, 0, 1f), (v.WeightType, v.Bone0, v.Weight0)));

        // 1 m = 12.5 units; glTF's front (+Z) is PMX's front (-Z).
        Near(new Vector3(12.5f, 0, -6.25f), m.Vertices[0].Position);
        Assert.Contains(m.Vertices, v => Vector3.Distance(v.Position, new Vector3(25, 0, -6.25f)) < 1e-3f && v.Uv == Vector2.One);
        Assert.All(m.Vertices, v => Near(-Vector3.UnitZ, v.Normal));
        Near(-Vector3.UnitZ, FaceNormal(m, 0));
    }

    [Fact]
    public void ConvertsMaterialsAndEmbeddedTextures()
    {
        var (m, textures) = Convert((root, _) =>
        {
            var glass = Primitive(root).DeepClone();
            glass["material"] = 0;
            var plain = Primitive(root).DeepClone().AsObject();
            plain.Remove("material");
            root["meshes"]![0]!["primitives"]!.AsArray().Insert(0, glass);
            root["meshes"]![0]!["primitives"]!.AsArray().Add(plain);
        });
        Assert.Equal(["Wood", "material_2", "Glass"], m.Materials.Select(x => x.Name));
        Assert.Equal(m.Indices.Length, m.Materials.Sum(x => x.IndexCount));

        var wood = m.Materials[0];
        Assert.True(wood.Flags.HasFlag(PmxMaterialFlags.DoubleSided));
        Assert.False(wood.Flags.HasFlag(PmxMaterialFlags.Edge));
        Assert.Equal(0, wood.AlphaCutoff);
        Assert.Equal("00_wood.png", m.Textures[wood.TextureIndex]);
        Assert.Equal(Image, textures[wood.TextureIndex].Data);
        Assert.Equal(30, wood.Specularity, 0.1);
        Assert.True(wood.Specular.X > 0);

        Assert.Equal(0.5f, m.Materials[2].Diffuse.W);
        Assert.Null(m.Materials[2].AlphaCutoff);
    }

    [Fact]
    public void MirroredNodesKeepTheirOutside()
    {
        var m = Convert((root, _) => root["nodes"]![0]!["scale"] = new JsonArray(-1, 2, 1)).Model;
        Near(-Vector3.UnitZ, m.Vertices[0].Normal);
        Near(-Vector3.UnitZ, FaceNormal(m, 0));
    }

    [Fact]
    public void FacesWithoutNormalsAreFlat()
    {
        var m = Convert((root, b) =>
        {
            Primitive(root)["attributes"]!.AsObject().Remove("NORMAL");
            // A second face that shares an edge and is folded back.
            Primitive(root)["attributes"]!["POSITION"] = b.Floats("VEC3", 1, 0, -0.5f, 0, 0, 0.5f, 1, 0, 0.5f, 0, 1, 0.5f);
            Primitive(root)["indices"] = b.Shorts("SCALAR", 1, 2, 3, 2, 0, 3);
        }).Model;
        Assert.Equal(6, m.Vertices.Length);
        for (int i = 0; i < 6; i++) Near(FaceNormal(m, i / 3), m.Vertices[m.Indices[i]].Normal);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void StripsAndFansBecomeTriangles(int mode)
    {
        var m = Convert((root, b) =>
        {
            Primitive(root)["attributes"]!["POSITION"] = mode == 5
                ? b.Floats("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0)
                : b.Floats("VEC3", 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0);
            Primitive(root)["indices"] = b.Shorts("SCALAR", 0, 1, 2, 3);
            Primitive(root)["mode"] = mode;
        }).Model;
        Assert.Equal(6, m.Indices.Length);
        Near(-Vector3.UnitZ, FaceNormal(m, 0));
        Near(-Vector3.UnitZ, FaceNormal(m, 1));
    }

    [Fact]
    public void ShowsOnlyTheDefaultScene()
    {
        var m = Convert((root, _) =>
        {
            root["nodes"] = JsonNode.Parse("""[{ "mesh": 0 }, { "children": [2], "translation": [0, 1, 0] }, { "mesh": 0 }]""");
            root["scenes"] = JsonNode.Parse("""[{ "nodes": [0] }, { "nodes": [1] }]""");
            root["scene"] = 1;
        }).Model;
        Assert.Equal(3, m.Vertices.Length);
        Near(new Vector3(0, 12.5f, -6.25f), m.Vertices[0].Position);
    }

    [Fact]
    public void SkinnedMeshesKeepThePoseOfTheFile()
    {
        var m = Convert((root, b) =>
        {
            // The mesh is bound 2 m to the left of where its joint is now. Its own node does not count.
            root["nodes"]!.AsArray().Add(JsonNode.Parse("""{ "translation": [2, 0, 0] }"""));
            root["nodes"]![0]!["skin"] = 0;
            root["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray(1) });
            Primitive(root)["attributes"]!["JOINTS_0"] = b.Bytes("VEC4", new byte[16]);
            Primitive(root)["attributes"]!["WEIGHTS_0"] = b.Floats("VEC4", 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);
        }).Model;
        Near(new Vector3(25, 0, -6.25f), m.Vertices[0].Position);
        Assert.Single(m.Bones);
    }

    [Fact]
    public void KeepsTheCredits()
    {
        var m = Convert((root, _) => root["asset"] = JsonNode.Parse("""
            { "version": "2.0", "copyright": "2026 A", "extras": { "author": "B", "license": "CC-BY-4.0" } }
            """)).Model;
        Assert.Equal("著作権: 2026 A\n作者: B\nライセンス: CC-BY-4.0", m.Comment);
    }

    [Fact]
    public void RejectsBrokenAndCompressedFiles()
    {
        Assert.Throws<InvalidDataException>(() => Convert((root, _) => root.Remove("meshes")));
        Assert.Throws<InvalidDataException>(() => Convert((root, _) => root["nodes"] = new JsonArray()));
        Assert.Throws<InvalidDataException>(() => Convert((root, b) => Primitive(root)["indices"] = b.Shorts("SCALAR", 1, 2, 99)));
        Assert.Throws<InvalidDataException>(() => Convert((root, _) => Primitive(root)["material"] = 99));
        Assert.Contains("Draco", Assert.Throws<InvalidDataException>(() => Convert((root, _) =>
            Primitive(root)["extensions"] = JsonNode.Parse("""{ "KHR_draco_mesh_compression": {} }"""))).Message);
    }
}
