using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace MmdKimodo.Core.Gltf;

public sealed class GltfNode
{
    public required string Name { get; init; }
    public int Parent { get; internal set; } = -1;
    public int[] Children { get; init; } = [];
    public int Mesh { get; init; } = -1;
    public int Skin { get; init; } = -1;
    /// <summary>Row-vector convention (System.Numerics): v' = v * Local.</summary>
    public Matrix4x4 Local { get; init; } = Matrix4x4.Identity;
}

/// <summary>
/// Binary glTF 2.0 file (.glb / .vrm): the JSON document, its nodes and
/// access to the embedded buffer. External buffers and compressed meshes
/// (Draco, meshopt) are not supported.
/// </summary>
public sealed class GlbDocument
{
    private const uint Magic = 0x46546C67; // "glTF"
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinChunk = 0x004E4942;
    /// <summary>Limit for accessors that are not backed by data (all zeros / sparse).</summary>
    private const int MaxEmptyElements = 10_000_000;

    private readonly byte[] _data;
    private readonly int _binStart, _binLength;
    private readonly JsonElement[] _accessors, _views;

    public JsonElement Root { get; }
    public GltfNode[] Nodes { get; }
    /// <summary>Node indices, parents before children.</summary>
    public int[] NodeOrder { get; }

    private GlbDocument(byte[] data, JsonElement root, int binStart, int binLength)
    {
        _data = data;
        _binStart = binStart;
        _binLength = binLength;
        Root = root;
        _accessors = root.Items("accessors");
        _views = root.Items("bufferViews");
        Nodes = root.Items("nodes").Select(ReadNode).ToArray();
        NodeOrder = LinkNodes(Nodes);
    }

    public static GlbDocument Read(byte[] data)
    {
        if (data.Length < 20 || U32(data, 0) != Magic) throw new InvalidDataException("Not a binary glTF file.");
        if (U32(data, 4) != 2) throw new InvalidDataException($"Unsupported glTF version {U32(data, 4)}.");
        ReadOnlyMemory<byte>? json = null;
        int binStart = 0, binLength = 0;
        for (long pos = 12; pos + 8 <= data.Length;)
        {
            uint length = U32(data, (int)pos), type = U32(data, (int)pos + 4);
            long start = pos + 8;
            if (start + length > data.Length) throw new InvalidDataException("Unexpected end of file.");
            if (type == JsonChunk && json is null) json = data.AsMemory((int)start, (int)length);
            else if (type == BinChunk && binLength == 0) (binStart, binLength) = ((int)start, (int)length);
            pos = start + length;
        }
        if (json is null) throw new InvalidDataException("The glTF file has no JSON chunk.");
        using var doc = JsonDocument.Parse(json.Value);
        return new GlbDocument(data, doc.RootElement.Clone(), binStart, binLength);
    }

    /// <summary>Exceptions that wrong indices or value types in the file's JSON lead to.</summary>
    internal static bool IsMalformed(Exception e) => e is JsonException or InvalidOperationException or IndexOutOfRangeException
        or ArgumentException or FormatException or OverflowException or KeyNotFoundException;

    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    private static GltfNode ReadNode(JsonElement e, int index)
    {
        Matrix4x4 local;
        if (e.Items("matrix") is { Length: 16 } mj)
        {
            // Column-major for column vectors is the same memory layout as row-major for row vectors.
            var m = mj.Select(v => v.GetSingle()).ToArray();
            local = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        }
        else
        {
            var r = ((JsonElement?)e).Floats("rotation", 0, 0, 0, 1);
            var q = new Quaternion(r[0], r[1], r[2], r[3]);
            q = q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
            local = Matrix4x4.CreateScale(e.Vec3("scale", Vector3.One))
                * Matrix4x4.CreateFromQuaternion(q)
                * Matrix4x4.CreateTranslation(e.Vec3("translation"));
        }
        return new GltfNode
        {
            Name = e.Str("name") is { Length: > 0 } n ? n : $"node_{index}",
            Children = e.Items("children").Select(c => c.GetInt32()).ToArray(),
            Mesh = e.Int("mesh"),
            Skin = e.Int("skin"),
            Local = local,
        };
    }

    private static int[] LinkNodes(GltfNode[] nodes)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            foreach (int c in nodes[i].Children)
            {
                if (nodes[c].Parent >= 0) throw new InvalidDataException($"Node {c} has more than one parent.");
                nodes[c].Parent = i;
            }
        }
        var order = new List<int>(nodes.Length);
        var stack = new Stack<int>(Enumerable.Range(0, nodes.Length).Where(i => nodes[i].Parent < 0).Reverse());
        while (stack.TryPop(out int i))
        {
            order.Add(i);
            foreach (int c in nodes[i].Children.Reverse()) stack.Push(c);
        }
        // Nodes on a cycle have no root above them.
        if (order.Count != nodes.Length) throw new InvalidDataException("The node hierarchy contains a cycle.");
        return order.ToArray();
    }

    /// <summary>World matrices of the rest pose (row-vector convention).</summary>
    public Matrix4x4[] WorldMatrices()
    {
        var world = new Matrix4x4[Nodes.Length];
        foreach (int i in NodeOrder)
        {
            var n = Nodes[i];
            world[i] = n.Parent >= 0 ? n.Local * world[n.Parent] : n.Local;
        }
        return world;
    }

    private ReadOnlySpan<byte> View(int index, out int stride)
    {
        var v = _views[index];
        if (v.Prop("extensions").Prop("EXT_meshopt_compression") is not null)
            throw new InvalidDataException("Meshopt-compressed models are not supported.");
        if (v.Int("buffer", 0) != 0) throw new InvalidDataException("External glTF buffers are not supported.");
        long offset = v.Int("byteOffset", 0), length = v.Int("byteLength", 0);
        if (offset < 0 || length < 0 || offset + length > _binLength) throw new InvalidDataException($"Buffer view {index} is out of range.");
        stride = v.Int("byteStride", 0);
        return _data.AsSpan(_binStart + (int)offset, (int)length);
    }

    /// <summary>Bytes of a buffer view (embedded images).</summary>
    public byte[] ViewBytes(int index) => View(index, out _).ToArray();

    private static int ComponentSize(int type) => type switch
    {
        5120 or 5121 => 1,
        5122 or 5123 => 2,
        5125 or 5126 => 4,
        _ => throw new InvalidDataException($"Unknown accessor component type {type}."),
    };

    private static int ComponentCount(string? type) => type switch
    {
        "SCALAR" => 1,
        "VEC2" => 2,
        "VEC3" => 3,
        "VEC4" or "MAT2" => 4,
        "MAT3" => 9,
        "MAT4" => 16,
        _ => throw new InvalidDataException($"Unknown accessor type '{type}'."),
    };

    /// <summary>Accessor values as floats; normalized integers become 0..1 / -1..1.</summary>
    public float[] ReadFloats(int accessor, int components) => ReadAccessor(accessor, components, ReadFloat);

    /// <summary>Accessor values as integers (vertex indices, joints).</summary>
    public int[] ReadInts(int accessor, int components) => ReadAccessor(accessor, components, ReadInt);

    private delegate T Element<T>(ReadOnlySpan<byte> s, int componentType, bool normalized);

    private T[] ReadAccessor<T>(int index, int components, Element<T> read)
    {
        var a = _accessors[index];
        int count = a.Int("count", 0), type = a.Int("componentType"), size = ComponentSize(type);
        bool normalized = a.Bool("normalized");
        int actual = ComponentCount(a.Str("type"));
        if (actual != components) throw new InvalidDataException($"Accessor {index} has {actual} components, expected {components}.");
        T[] o;
        if (a.Int("bufferView") is >= 0 and var view)
        {
            var bytes = View(view, out int stride);
            o = ReadPacked(bytes, a.Int("byteOffset", 0), stride, count, components, type, size, normalized, read, index);
        }
        else
        {
            if (count is < 0 or > MaxEmptyElements) throw new InvalidDataException($"Accessor {index} is too large.");
            o = new T[count * components];
        }
        if (a.Prop("sparse") is { } sparse)
        {
            int n = sparse.Int("count", 0);
            var (ij, vj) = (sparse.Prop("indices"), sparse.Prop("values"));
            int it = ij.Int("componentType");
            var ids = ReadPacked(View(ij.Int("bufferView"), out _), ij.Int("byteOffset", 0), 0, n, 1, it, ComponentSize(it), false, ReadInt, index);
            var values = ReadPacked(View(vj.Int("bufferView"), out _), vj.Int("byteOffset", 0), 0, n, components, type, size, normalized, read, index);
            for (int i = 0; i < n; i++) Array.Copy(values, i * components, o, checked(ids[i] * components), components);
        }
        return o;
    }

    private static T[] ReadPacked<T>(ReadOnlySpan<byte> bytes, int offset, int stride, int count, int components,
        int type, int size, bool normalized, Element<T> read, int accessor)
    {
        int element = size * components;
        if (stride == 0) stride = element;
        if (count < 0 || offset < 0 || stride < element || (count > 0 && offset + (long)stride * (count - 1) + element > bytes.Length))
            throw new InvalidDataException($"Accessor {accessor} is out of range.");
        var o = new T[count * components];
        for (int i = 0; i < count; i++)
        {
            for (int k = 0; k < components; k++)
                o[i * components + k] = read(bytes.Slice(offset + i * stride + k * size, size), type, normalized);
        }
        return o;
    }

    private static float ReadFloat(ReadOnlySpan<byte> s, int type, bool normalized)
    {
        if (type == 5126) return BinaryPrimitives.ReadSingleLittleEndian(s);
        float v = ReadInt(s, type, false);
        if (!normalized) return v;
        return type switch
        {
            5120 => Math.Max(v / 127f, -1),
            5121 => v / 255f,
            5122 => Math.Max(v / 32767f, -1),
            5123 => v / 65535f,
            _ => v,
        };
    }

    private static int ReadInt(ReadOnlySpan<byte> s, int type, bool normalized) => type switch
    {
        5120 => (sbyte)s[0],
        5121 => s[0],
        5122 => BinaryPrimitives.ReadInt16LittleEndian(s),
        5123 => BinaryPrimitives.ReadUInt16LittleEndian(s),
        5125 => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(s)),
        _ => throw new InvalidDataException("Integer accessor expected."),
    };
}
