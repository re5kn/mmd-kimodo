using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace MmdKimodo.Tests;

/// <summary>Builds small .glb files for tests.</summary>
internal sealed class GlbBuilder
{
    private readonly List<byte> _bin = [];
    private readonly JsonArray _views = [], _accessors = [];

    public JsonObject Root { get; } = new() { ["asset"] = new JsonObject { ["version"] = "2.0" } };

    public int View(byte[] data)
    {
        while (_bin.Count % 4 != 0) _bin.Add(0);
        _views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = _bin.Count, ["byteLength"] = data.Length });
        _bin.AddRange(data);
        return _views.Count - 1;
    }

    public int Floats(string type, params float[] v) => Accessor(type, 5126, v.Length, v.SelectMany(BitConverter.GetBytes).ToArray());

    public int Bytes(string type, params byte[] v) => Accessor(type, 5121, v.Length, v);

    public int Shorts(string type, params ushort[] v) => Accessor(type, 5123, v.Length, v.SelectMany(BitConverter.GetBytes).ToArray());

    private int Accessor(string type, int componentType, int values, byte[] data)
    {
        int components = type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "MAT4" => 16, _ => 4 };
        return Add(new JsonObject { ["bufferView"] = View(data), ["componentType"] = componentType, ["count"] = values / components, ["type"] = type });
    }

    public int Add(JsonObject accessor)
    {
        _accessors.Add(accessor);
        return _accessors.Count - 1;
    }

    public byte[] Build()
    {
        Root["bufferViews"] = _views.DeepClone();
        Root["accessors"] = _accessors.DeepClone();
        Root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = _bin.Count });
        var json = Encoding.UTF8.GetBytes(Root.ToJsonString());
        json = [.. json, .. Enumerable.Repeat((byte)' ', (4 - json.Length % 4) % 4)];
        byte[] bin = [.. _bin, .. new byte[(4 - _bin.Count % 4) % 4]];
        var o = new byte[12 + 8 + json.Length + 8 + bin.Length];
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(at), v);
        U32(0, 0x46546C67);
        U32(4, 2);
        U32(8, (uint)o.Length);
        U32(12, (uint)json.Length);
        U32(16, 0x4E4F534A);
        json.CopyTo(o, 20);
        U32(20 + json.Length, (uint)bin.Length);
        U32(24 + json.Length, 0x004E4942);
        bin.CopyTo(o, 28 + json.Length);
        return o;
    }
}
