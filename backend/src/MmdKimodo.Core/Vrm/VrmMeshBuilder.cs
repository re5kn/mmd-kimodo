using System.Numerics;
using System.Text.Json;
using MmdKimodo.Core.Gltf;
using MmdKimodo.Core.Humanoid;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Vrm;

/// <summary>
/// Merges the VRM's meshes into one PMX vertex list, posed in the converter's
/// rest pose (PMX bones have no rest rotation, so the pose is baked in), and
/// collects its faces per material and its morphs.
/// </summary>
internal sealed class VrmMeshBuilder(
    VrmModel vrm,
    Matrix4x4[] world,
    int[] boneOfNode,
    MmdSkeletonBuilder skeleton,
    Func<Vector3, Vector3> toPmx,
    Func<Vector3, Vector3> directionToPmx)
{
    /// <summary>Offsets shorter than this (PMX units) are noise.</summary>
    private const float MinOffset = 1e-5f;

    public sealed record MaterialFaces(int Material, List<int> Indices);

    public sealed record Result(PmxVertex[] Vertices, MaterialFaces[] Materials, PmxMorph[] Morphs);

    private readonly GlbDocument _gltf = vrm.Gltf;
    private readonly List<PmxVertex> _vertices = [];
    private readonly Dictionary<int, List<int>> _faces = [];
    /// <summary>(node, target) -> offsets of all its primitives.</summary>
    private readonly SortedDictionary<(int Node, int Target), List<PmxVertexMorphOffset>> _targets = [];

    public Result Build()
    {
        var meshes = _gltf.Root.Items("meshes");
        for (int i = 0; i < _gltf.Nodes.Length; i++)
        {
            var node = _gltf.Nodes[i];
            if (node.Mesh < 0 || vrm.FirstPersonOnlyNodes.Contains(i)) continue;
            AddMesh(i, node, meshes[node.Mesh]);
        }
        if (_vertices.Count == 0) throw new InvalidDataException("The model has no mesh.");
        var materials = _faces.Where(f => f.Value.Count > 0).Select(f => new MaterialFaces(f.Key, f.Value)).OrderBy(DrawOrder).ToArray();
        return new Result(_vertices.ToArray(), materials, new VrmMorphBuilder(vrm, _targets).Build());
    }

    /// <summary>MMD draws in material order: solid ones first, then blended ones by their render queue.</summary>
    private (int, int, int) DrawOrder(MaterialFaces m)
    {
        var src = vrm.Materials[m.Material];
        return ((int)src.AlphaMode, src.AlphaMode == VrmAlphaMode.Blend ? src.RenderQueue : 0, m.Material);
    }

    private void AddMesh(int nodeIndex, GltfNode node, JsonElement mesh)
    {
        // Primitives of a mesh often share one vertex buffer; add it once.
        var added = new Dictionary<string, int>();
        foreach (var p in mesh.Items("primitives"))
        {
            if (p.Prop("extensions").Prop("KHR_draco_mesh_compression") is not null)
                throw new InvalidDataException("Draco-compressed models are not supported.");
            int mode = p.Int("mode", 4);
            if (mode != 4) continue; // points, lines and strips do not occur in VRM avatars
            int material = p.Int("material");
            if (material < 0 || material >= vrm.Materials.Length) throw new InvalidDataException("A mesh has no material.");
            var uv = vrm.Materials[material].UvTransform;
            var key = $"{p.Prop("attributes")}|{p.Prop("targets")}|{uv}";
            if (!added.TryGetValue(key, out int start))
            {
                added[key] = start = _vertices.Count;
                AddVertices(nodeIndex, node, p, uv);
            }
            int count = _vertices.Count - start;
            var indices = p.Int("indices") is >= 0 and var ia ? _gltf.ReadInts(ia, 1) : Enumerable.Range(0, count).ToArray();
            if (indices.Any(v => v >= count)) throw new InvalidDataException("A face refers to a missing vertex.");
            if (!_faces.TryGetValue(material, out var faces)) _faces[material] = faces = [];
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                // Mirroring one axis turns the winding around.
                faces.Add(start + indices[i]);
                faces.Add(start + indices[i + 2]);
                faces.Add(start + indices[i + 1]);
            }
        }
    }

    /// <summary>Joint indices and weights (4 per vertex) of each JOINTS_n / WEIGHTS_n pair.</summary>
    public static IEnumerable<(int[] Joints, float[] Weights)> ReadSkin(GlbDocument gltf, JsonElement primitive)
    {
        var attributes = primitive.Prop("attributes");
        for (int set = 0; attributes.Int($"JOINTS_{set}") is >= 0 and var ja && attributes.Int($"WEIGHTS_{set}") is >= 0 and var wa; set++)
            yield return (gltf.ReadInts(ja, 4), gltf.ReadFloats(wa, 4));
    }

    private void AddVertices(int nodeIndex, GltfNode node, JsonElement primitive, Vector4 uvTransform)
    {
        var attributes = primitive.Prop("attributes");
        var positions = _gltf.ReadFloats(attributes.Int("POSITION"), 3);
        int count = positions.Length / 3, start = _vertices.Count;
        var normals = attributes.Int("NORMAL") is >= 0 and var na ? _gltf.ReadFloats(na, 3) : new float[count * 3];
        var uvs = attributes.Int("TEXCOORD_0") is >= 0 and var ta ? _gltf.ReadFloats(ta, 2) : new float[count * 2];
        var pose = VertexPose(nodeIndex, node, primitive, count);

        var matrices = new Matrix4x4[count];
        var weights = new Dictionary<int, float>();
        for (int i = 0; i < count; i++)
        {
            var (matrix, influences) = pose(i);
            matrices[i] = matrix;
            var position = toPmx(Vector3.Transform(At(positions, i), matrix));
            var normal = directionToPmx(Vector3.TransformNormal(At(normals, i), matrix));
            var v = new PmxVertex
            {
                Position = position,
                Normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY,
                Uv = new Vector2(uvs[i * 2] * uvTransform.Z + uvTransform.X, uvs[i * 2 + 1] * uvTransform.W + uvTransform.Y),
                EdgeScale = 1,
            };
            weights.Clear();
            foreach (var (bone, weight) in influences)
            {
                float w = weight;
                if (skeleton.TwistShare(bone, position) is { } twist)
                {
                    weights[twist.TwistBone] = weights.GetValueOrDefault(twist.TwistBone) + w * twist.Ratio;
                    w *= 1 - twist.Ratio;
                }
                weights[bone] = weights.GetValueOrDefault(bone) + w;
            }
            SetWeights(ref v, weights);
            _vertices.Add(v);
        }

        var targets = primitive.Items("targets");
        for (int t = 0; t < targets.Length; t++)
        {
            if (targets[t].Int("POSITION") is not (>= 0 and var pa)) continue;
            var offsets = _gltf.ReadFloats(pa, 3);
            if (!_targets.TryGetValue((nodeIndex, t), out var list)) _targets[(nodeIndex, t)] = list = [];
            for (int i = 0; i < Math.Min(count, offsets.Length / 3); i++)
            {
                var raw = At(offsets, i);
                if (raw == Vector3.Zero) continue;
                var o = toPmx(Vector3.TransformNormal(raw, matrices[i]));
                if (o.Length() > MinOffset) list.Add(new PmxVertexMorphOffset(start + i, o));
            }
        }
    }

    /// <summary>Per vertex: the matrix to the rest pose, and the bones it follows.</summary>
    private Func<int, (Matrix4x4 Matrix, List<(int Bone, float Weight)> Influences)> VertexPose(
        int nodeIndex, GltfNode node, JsonElement primitive, int count)
    {
        var sets = node.Skin >= 0 ? ReadSkin(_gltf, primitive).ToArray() : [];
        if (sets.Length == 0)
        {
            // A rigid mesh, e.g. glasses attached to the head.
            int bone = boneOfNode[nodeIndex];
            var rigid = (world[nodeIndex], new List<(int, float)> { (bone >= 0 ? bone : skeleton.Center, 1f) });
            return _ => rigid;
        }
        var skin = _gltf.Root.Items("skins")[node.Skin];
        var joints = skin.Items("joints").Select(j => j.GetInt32()).ToArray();
        var inverse = skin.Int("inverseBindMatrices") is >= 0 and var ib ? _gltf.ReadFloats(ib, 16) : null;
        var matrices = joints.Select((j, k) => (inverse is null ? Matrix4x4.Identity : MatrixAt(inverse, k)) * world[j]).ToArray();
        return i =>
        {
            var sum = new Matrix4x4();
            float total = 0;
            var influences = new List<(int, float)>(4);
            foreach (var (ids, ws) in sets)
            {
                for (int k = i * 4; k < i * 4 + 4; k++)
                {
                    float w = ws[k];
                    if (!(w > 0)) continue;
                    sum += matrices[ids[k]] * w;
                    total += w;
                    influences.Add((boneOfNode[joints[ids[k]]], w));
                }
            }
            if (total <= 0) return (matrices[0], [(Math.Max(boneOfNode[joints[0]], 0), 1f)]);
            return (sum * (1 / total), influences);
        };
    }

    /// <summary>Keeps the four strongest bones, summing to 1.</summary>
    private static void SetWeights(ref PmxVertex v, Dictionary<int, float> weights)
    {
        var top = weights.Where(w => w.Value > 0).OrderByDescending(w => w.Value).Take(4).ToArray();
        float total = top.Sum(w => w.Value);
        (int Bone, float Weight) Slot(int k) => k < top.Length ? (top[k].Key, top[k].Value / total) : (-1, 0);
        (v.Bone0, v.Weight0) = Slot(0);
        (v.Bone1, v.Weight1) = Slot(1);
        (v.Bone2, v.Weight2) = Slot(2);
        (v.Bone3, v.Weight3) = Slot(3);
        v.WeightType = top.Length switch { 1 => PmxWeightType.Bdef1, 2 => PmxWeightType.Bdef2, _ => PmxWeightType.Bdef4 };
    }

    private static Vector3 At(float[] a, int i) => new(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);

    private static Matrix4x4 MatrixAt(float[] a, int i)
    {
        var m = a.AsSpan(i * 16, 16);
        return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    }
}
