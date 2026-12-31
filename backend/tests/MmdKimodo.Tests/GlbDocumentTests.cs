using System.Numerics;
using System.Text.Json.Nodes;
using MmdKimodo.Core.Gltf;

namespace MmdKimodo.Tests;

public class GlbDocumentTests
{
    [Fact]
    public void ReadsAccessors()
    {
        var b = new GlbBuilder();
        int floats = b.Floats("VEC3", 1, 2, 3, 4, 5, 6);
        int weights = b.Add(new JsonObject
        {
            ["bufferView"] = b.View([255, 0, 51, 0]), ["componentType"] = 5121, ["normalized"] = true, ["count"] = 1, ["type"] = "VEC4",
        });
        // Interleaved: every second pair of shorts belongs to something else.
        int view = b.View([1, 0, 2, 0, 99, 0, 99, 0, 3, 0, 4, 0]);
        int strided = b.Add(new JsonObject { ["bufferView"] = view, ["componentType"] = 5123, ["count"] = 2, ["type"] = "VEC2" });
        // Zeros with one replaced element, as exporters write morph targets.
        int sparse = b.Add(new JsonObject
        {
            ["componentType"] = 5126, ["count"] = 3, ["type"] = "SCALAR",
            ["sparse"] = new JsonObject
            {
                ["count"] = 1,
                ["indices"] = new JsonObject { ["bufferView"] = b.View([1]), ["componentType"] = 5121 },
                ["values"] = new JsonObject { ["bufferView"] = b.View(BitConverter.GetBytes(7f)) },
            },
        });
        var built = b.Build();
        // byteStride is a property of the view, set it in the finished JSON.
        var g = GlbDocument.Read(Patch(built, "\"byteLength\":12}", "\"byteLength\":12,\"byteStride\":8}"));

        Assert.Equal([1, 2, 3, 4, 5, 6], g.ReadFloats(floats, 3));
        Assert.Equal([1, 0, 0.2f, 0], g.ReadFloats(weights, 4));
        Assert.Equal([1, 2, 3, 4], g.ReadInts(strided, 2));
        Assert.Equal([0, 7, 0], g.ReadFloats(sparse, 1));
        Assert.Throws<InvalidDataException>(() => g.ReadFloats(floats, 2));
    }

    [Fact]
    public void ComputesWorldMatrices()
    {
        var b = new GlbBuilder();
        b.Root["nodes"] = JsonNode.Parse("""
            [
              { "translation": [0, 1, 0] },
              { "name": "root", "children": [0], "translation": [1, 0, 0], "rotation": [0, 0, 0.70710678, 0.70710678], "scale": [2, 2, 2] }
            ]
            """);
        var g = GlbDocument.Read(b.Build());
        Assert.Equal([1, 0], g.NodeOrder);
        // (0,1,0) scaled by 2, turned 90° around Z, then moved.
        Assert.True(Vector3.Distance(new Vector3(-1, 0, 0), g.WorldMatrices()[0].Translation) < 1e-5f);
    }

    [Theory]
    [InlineData("""[{ "children": [1] }, { "children": [0] }]""")]
    [InlineData("""[{ "children": [2] }, { "children": [2] }, {}]""")]
    public void RejectsBrokenHierarchies(string nodes)
    {
        var b = new GlbBuilder();
        b.Root["nodes"] = JsonNode.Parse(nodes);
        Assert.Throws<InvalidDataException>(() => GlbDocument.Read(b.Build()));
    }

    [Fact]
    public void RejectsOutOfRangeAccessorsAndOtherFiles()
    {
        var b = new GlbBuilder();
        int a = b.Add(new JsonObject { ["bufferView"] = b.View(new byte[8]), ["componentType"] = 5126, ["count"] = 3, ["type"] = "SCALAR" });
        var data = b.Build();
        Assert.Throws<InvalidDataException>(() => GlbDocument.Read(data).ReadFloats(a, 1));
        Assert.Throws<InvalidDataException>(() => GlbDocument.Read(data[..^4]));
        Assert.Throws<InvalidDataException>(() => GlbDocument.Read(new byte[100]));
    }

    /// <summary>Replaces text in the JSON chunk (rebuilding the file around it).</summary>
    private static byte[] Patch(byte[] glb, string from, string to)
    {
        int length = BitConverter.ToInt32(glb, 12);
        var json = System.Text.Encoding.UTF8.GetString(glb, 20, length).Replace(from, to).TrimEnd();
        json = json.PadRight((json.Length + 3) / 4 * 4);
        byte[] o = [.. glb[..12], .. BitConverter.GetBytes(json.Length), .. glb[16..20], .. System.Text.Encoding.UTF8.GetBytes(json), .. glb[(20 + length)..]];
        BitConverter.GetBytes(o.Length).CopyTo(o, 8);
        return o;
    }
}
