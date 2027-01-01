using System.Numerics;
using System.Text.Json;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Gltf;

/// <summary>
/// Turns a GLB into the PMX equivalent of a prop: one solid piece that hangs
/// on a single bone at the file's origin. Animations and morph targets are
/// ignored, skinned meshes are kept in the pose the file shows.
/// </summary>
public sealed class GlbConverter
{
    /// <summary>MMD's usual name for the only bone of an accessory.</summary>
    public const string BoneName = "センター";

    private readonly GlbDocument _gltf;
    private readonly JsonElement[] _meshes;
    /// <summary>The file's materials, and the default one for primitives without any.</summary>
    private readonly GltfMaterial[] _materials;
    private readonly Matrix4x4[] _world;
    private readonly List<PmxVertex> _vertices = [];
    private readonly SortedDictionary<int, List<int>> _faces = [];

    private GlbConverter(GlbDocument gltf)
    {
        _gltf = gltf;
        _meshes = gltf.Root.Items("meshes");
        _materials = gltf.Root.Items("materials").Select(GltfMaterialReader.ReadPbr)
            .Append(GltfMaterialReader.ReadPbr(default, gltf.Root.Items("materials").Length)).ToArray();
        _world = gltf.WorldMatrices();
    }

    /// <param name="name">Model name, usually the file name: glTF files have no title of their own.</param>
    public static ConvertedModel Convert(byte[] data, string name)
    {
        try
        {
            return new GlbConverter(GlbDocument.Read(data)).Convert(name);
        }
        catch (Exception e) when (GlbDocument.IsMalformed(e))
        {
            throw new InvalidDataException($"Broken GLB file: {e.Message}", e);
        }
    }

    private ConvertedModel Convert(string name)
    {
        foreach (int i in SceneNodes())
        {
            if (_gltf.Nodes[i].Mesh is >= 0 and var mesh)
                foreach (var p in _meshes[mesh].Items("primitives")) AddPrimitive(i, p);
        }
        if (_vertices.Count == 0) throw new InvalidDataException("The model has no faces.");

        var builder = new GltfMaterialBuilder(_gltf, _materials);
        var used = _faces.OrderBy(f => _materials[f.Key].DrawOrder).ThenBy(f => f.Key).ToArray();
        var materials = used.Select(f => builder.Build(f.Key, f.Value.Count)).ToArray();
        return new ConvertedModel(new PmxModel
        {
            Version = 2,
            Name = name,
            Comment = Credits(),
            Vertices = _vertices.ToArray(),
            Indices = used.SelectMany(f => f.Value).ToArray(),
            Textures = builder.Textures.Select(t => t.Path).ToArray(),
            Materials = materials,
            Bones = [new PmxBone
            {
                Name = BoneName,
                NameEn = "center",
                Flags = PmxBoneFlags.Rotatable | PmxBoneFlags.Movable | PmxBoneFlags.Visible | PmxBoneFlags.Operable,
                TailOffset = Vector3.UnitY,
            }],
        }, builder.Textures);
    }

    /// <summary>Copyright, and the author and license that Sketchfab writes into its files.</summary>
    private string Credits()
    {
        var asset = _gltf.Root.Prop("asset");
        var extras = asset.Prop("extras");
        return string.Join('\n', new[]
        {
            ("著作権", asset.Str("copyright")), ("作品名", extras.Str("title")), ("作者", extras.Str("author")),
            ("ライセンス", extras.Str("license")), ("配布元", extras.Str("source")),
        }.Where(l => !string.IsNullOrWhiteSpace(l.Item2)).Select(l => $"{l.Item1}: {l.Item2}"));
    }

    /// <summary>Nodes of the scene to show; other scenes are alternatives and not drawn.</summary>
    private IEnumerable<int> SceneNodes()
    {
        var scenes = _gltf.Root.Items("scenes");
        if (scenes.Length == 0) return _gltf.NodeOrder;
        var visible = new bool[_gltf.Nodes.Length];
        foreach (var n in scenes[_gltf.Root.Int("scene", 0)].Items("nodes")) visible[n.GetInt32()] = true;
        foreach (int i in _gltf.NodeOrder)
            if (_gltf.Nodes[i].Parent is >= 0 and var parent) visible[i] |= visible[parent];
        return _gltf.NodeOrder.Where(i => visible[i]);
    }

    /// <summary>glTF (right-handed, front +Z) to PMX (left-handed, front -Z).</summary>
    private static Vector3 ToPmx(Vector3 v) => v with { Z = -v.Z };

    private void AddPrimitive(int nodeIndex, JsonElement primitive)
    {
        if (primitive.Prop("extensions").Prop("KHR_draco_mesh_compression") is not null)
            throw new InvalidDataException("Draco-compressed models are not supported.");
        int materialIndex = primitive.Int("material") is >= 0 and var mi ? mi : _materials.Length - 1;
        var material = _materials[materialIndex];
        var attributes = primitive.Prop("attributes");
        var positions = _gltf.ReadFloats(attributes.Int("POSITION"), 3);
        int count = positions.Length / 3;
        var normals = attributes.Int("NORMAL") is >= 0 and var na ? _gltf.ReadFloats(na, 3) : null;
        var uvs = attributes.Int($"TEXCOORD_{material.TexCoord}") is >= 0 and var ta ? _gltf.ReadFloats(ta, 2) : null;
        var matrices = VertexMatrices(nodeIndex, primitive, count);

        var corners = Triangles(primitive.Int("mode", 4),
            primitive.Int("indices") is >= 0 and var ia ? _gltf.ReadInts(ia, 1) : Enumerable.Range(0, count).ToArray());
        if (corners.Count == 0) return;
        if (!_faces.TryGetValue(materialIndex, out var faces)) _faces[materialIndex] = faces = [];

        int Add(int i, Vector3 worldNormal)
        {
            var normal = ToPmx(worldNormal);
            _vertices.Add(new PmxVertex
            {
                Position = ToPmx(Vector3.Transform(At(positions, i), matrices(i))) * ConvertedModel.UnitsPerMeter,
                Normal = normal.LengthSquared() > 1e-20f ? Vector3.Normalize(normal) : Vector3.UnitY,
                Uv = uvs is null ? Vector2.Zero : Vector2.Transform(new Vector2(uvs[i * 2], uvs[i * 2 + 1]), material.UvTransform),
                WeightType = PmxWeightType.Bdef1,
                Bone0 = 0,
                Bone1 = -1,
                Bone2 = -1,
                Bone3 = -1,
                Weight0 = 1,
                EdgeScale = 1,
            });
            return _vertices.Count - 1;
        }

        // Only the vertices that the faces use: primitives often share one large buffer.
        var added = new int[count];
        Array.Fill(added, -1);
        int Shared(int i)
        {
            if (added[i] >= 0) return added[i];
            // Normals stay perpendicular under uneven scaling with the inverse transpose.
            var matrix = matrices(i);
            var turn = Matrix4x4.Invert(matrix, out var inverse) ? Matrix4x4.Transpose(inverse) : matrix;
            return added[i] = Add(i, Vector3.TransformNormal(At(normals!, i), turn));
        }

        for (int t = 0; t < corners.Count; t += 3)
        {
            var (a, b, c) = (corners[t], corners[t + 1], corners[t + 2]);
            // A mirroring node turns the winding around.
            if (matrices(a).GetDeterminant() < 0) (b, c) = (c, b);
            // PMX space is mirrored once more, hence the order a, c, b.
            if (normals is not null)
            {
                faces.AddRange([Shared(a), Shared(c), Shared(b)]);
                continue;
            }
            // Without normals glTF asks for flat faces, which cannot share vertices.
            var pa = Vector3.Transform(At(positions, a), matrices(a));
            var flat = Vector3.Cross(Vector3.Transform(At(positions, b), matrices(b)) - pa, Vector3.Transform(At(positions, c), matrices(c)) - pa);
            faces.AddRange([Add(a, flat), Add(c, flat), Add(b, flat)]);
        }
    }

    /// <summary>Triangle corners of a primitive; points and lines have none.</summary>
    private static List<int> Triangles(int mode, int[] indices)
    {
        var o = new List<int>(indices.Length);
        switch (mode)
        {
            case 4:
                o.AddRange(indices.Take(indices.Length / 3 * 3));
                break;
            case 5: // strip: every second triangle is wound the other way
                for (int i = 0; i + 2 < indices.Length; i++) o.AddRange([indices[i], indices[i + 1 + i % 2], indices[i + 2 - i % 2]]);
                break;
            case 6: // fan
                for (int i = 1; i + 1 < indices.Length; i++) o.AddRange([indices[i], indices[i + 1], indices[0]]);
                break;
        }
        return o;
    }

    /// <summary>Per vertex: the matrix to world space (of the node, or of the skin's joints as posed in the file).</summary>
    private Func<int, Matrix4x4> VertexMatrices(int nodeIndex, JsonElement primitive, int count)
    {
        int skin = _gltf.Nodes[nodeIndex].Skin;
        var sets = skin >= 0 ? GltfSkin.ReadWeights(_gltf, primitive).ToArray() : [];
        if (sets.Length == 0)
        {
            var node = _world[nodeIndex];
            return _ => node;
        }
        var (_, joints) = GltfSkin.ReadJoints(_gltf, skin, _world);
        var blended = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            float total = 0;
            foreach (var (ids, weights) in sets)
            {
                for (int k = i * 4; k < i * 4 + 4; k++)
                {
                    if (!(weights[k] > 0)) continue;
                    blended[i] += joints[ids[k]] * weights[k];
                    total += weights[k];
                }
            }
            blended[i] = total > 0 ? blended[i] * (1 / total) : joints[0];
        }
        return i => blended[i];
    }

    private static Vector3 At(float[] a, int i) => new(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
}
