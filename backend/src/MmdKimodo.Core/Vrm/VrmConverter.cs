using System.Numerics;
using MmdKimodo.Core.Gltf;
using MmdKimodo.Core.Humanoid;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Vrm;

/// <summary>File that a converted model refers to by <see cref="Path"/> (embedded images, generated toons).</summary>
public sealed record ConvertedTexture(string Path, byte[] Data);

/// <param name="Textures">Same order as <see cref="PmxModel.Textures"/>.</param>
public sealed record ConvertedModel(PmxModel Model, ConvertedTexture[] Textures);

/// <summary>
/// Turns a VRM into the PMX equivalent, so the viewer, VMD playback and
/// Kimodo treat it like any MMD model: PMX space and size, MMD bone names
/// and IK, A-pose rest, Japanese morph names.
/// </summary>
public sealed class VrmConverter
{
    /// <summary>PMX units per meter (1 unit = 8 cm).</summary>
    public const float UnitsPerMeter = 12.5f;

    /// <summary>How far MMD's rest pose lowers the arms from horizontal (radians). VMD arm rotations assume it.</summary>
    public const float ArmAngle = 35 * MathF.PI / 180;

    private readonly VrmModel _vrm;
    private readonly GlbDocument _gltf;
    /// <summary>Rest pose of the nodes in glTF space, arms lowered.</summary>
    private readonly Matrix4x4[] _world;
    private readonly MmdSkeletonBuilder _skeleton;
    /// <summary>Node -> bone, or -1 when nothing needs the node.</summary>
    private readonly int[] _boneOfNode;
    /// <summary>Parent of each node, after <see cref="FollowAimedLimbs"/>.</summary>
    private readonly int[] _parent;

    private VrmConverter(VrmModel vrm)
    {
        _vrm = vrm;
        _gltf = vrm.Gltf;
        _world = _gltf.WorldMatrices();
        _parent = _gltf.Nodes.Select(n => n.Parent).ToArray();
        FollowAimedLimbs();
        LowerArm("left");
        LowerArm("right");
        _skeleton = new MmdSkeletonBuilder(vrm.Humanoid.ToDictionary(h => h.Key, h => NodePosition(h.Value)));
        _boneOfNode = MapNodes();
    }

    public static ConvertedModel Convert(VrmModel vrm)
    {
        try
        {
            return new VrmConverter(vrm).Convert();
        }
        catch (Exception e) when (VrmReader.IsMalformed(e))
        {
            throw new InvalidDataException($"Broken VRM file: {e.Message}", e);
        }
    }

    private ConvertedModel Convert()
    {
        var mesh = new VrmMeshBuilder(_vrm, _world, _boneOfNode, _skeleton, ToPmx, DirectionToPmx).Build();
        var materials = new VrmMaterialBuilder(_vrm);
        var pmxMaterials = mesh.Materials.Select(m => materials.Build(m.Material, m.Indices.Count)).ToArray();
        var (bodies, joints) = new VrmPhysicsBuilder(_vrm, _world, _boneOfNode, _skeleton.PositionOf, ToPmx).Build();
        return new ConvertedModel(new PmxModel
        {
            Version = 2,
            Name = _vrm.Name,
            Comment = _vrm.Comment,
            Vertices = mesh.Vertices,
            Indices = mesh.Materials.SelectMany(m => m.Indices).ToArray(),
            Textures = materials.Textures.Select(t => t.Path).ToArray(),
            Materials = pmxMaterials,
            Bones = _skeleton.Build(),
            Morphs = mesh.Morphs,
            RigidBodies = bodies,
            Joints = joints,
        }, materials.Textures);
    }

    // ---- space

    /// <summary>
    /// glTF (right-handed, meters) to PMX (left-handed, facing -Z). VRM 1.0
    /// faces +Z, so Z is mirrored; 0.x faces -Z already, so X is.
    /// </summary>
    private Vector3 DirectionToPmx(Vector3 v) => _vrm.IsV0 ? v with { X = -v.X } : v with { Z = -v.Z };

    private Vector3 ToPmx(Vector3 v) => DirectionToPmx(v) * UnitsPerMeter;

    private Vector3 NodePosition(int node) => ToPmx(_world[node].Translation);

    // ---- skeleton

    /// <summary>Turns a T-pose arm down to MMD's A-pose, with everything attached to it.</summary>
    private void LowerArm(string side)
    {
        int upper = _vrm.Humanoid[$"{side}UpperArm"];
        var pivot = _world[upper].Translation;
        var dir = _world[_vrm.Humanoid[$"{side}LowerArm"]].Translation - pivot;
        float current = MathF.Atan2(-dir.Y, MathF.Abs(dir.X));
        // Already lowered (an A-pose export): keep the model's own angle.
        if (current > ArmAngle * 0.6f) return;
        float angle = (current - ArmAngle) * MathF.Sign(dir.X);
        var turn = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationZ(angle) * Matrix4x4.CreateTranslation(pivot);
        for (int i = 0; i < _world.Length; i++)
        {
            if (IsBelow(i, upper)) _world[i] *= turn;
        }
    }

    private bool IsBelow(int node, int ancestor)
    {
        while (node >= 0 && node != ancestor) node = _parent[node];
        return node >= 0;
    }

    /// <summary>
    /// Helper bones that aim at an elbow or a knee from beside the limb (sleeves, shoulders)
    /// swing exactly like the limb without its twist. The MMD 腕 is that bone, since the twist
    /// is on 腕捩, so they simply become its children.
    /// </summary>
    private void FollowAimedLimbs()
    {
        var limbs = new[] { ("UpperArm", "LowerArm"), ("LowerArm", "Hand"), ("UpperLeg", "LowerLeg"), ("LowerLeg", "Foot") }
            .SelectMany(l => new[] { "left", "right" }.Select(s => (From: _vrm.Humanoid[s + l.Item1], To: _vrm.Humanoid[s + l.Item2])))
            .ToDictionary(l => l.To, l => l.From);
        foreach (var c in _vrm.Constraints)
        {
            if (c.Kind == VrmConstraintKind.Aim && limbs.TryGetValue(c.Source, out int limb)
                && c.Node != limb && _parent[c.Node] == _parent[limb]) _parent[c.Node] = limb;
        }
    }

    /// <summary>Gives every node that skins, holds a mesh, swings or collides a bone.</summary>
    private int[] MapNodes()
    {
        var nodes = _gltf.Nodes;
        var map = new int[nodes.Length];
        Array.Fill(map, -1);
        foreach (var (joint, node) in _vrm.Humanoid)
        {
            if (_skeleton.HumanBones.TryGetValue(joint, out int bone)) map[node] = bone;
        }
        for (int i = _parent[_vrm.Humanoid["hips"]]; i >= 0; i = _parent[i]) map[i] = _skeleton.Center;

        var needed = new bool[nodes.Length];
        void Need(int node)
        {
            for (int i = node; i >= 0 && map[i] < 0 && !needed[i]; i = _parent[i]) needed[i] = true;
        }
        foreach (int joint in UsedJoints()) Need(joint);
        for (int i = 0; i < nodes.Length; i++)
        {
            if (nodes[i].Mesh >= 0 && nodes[i].Skin < 0) Need(i);
        }
        foreach (var s in _vrm.SpringJoints)
        {
            Need(s.Node);
            if (s.Child >= 0) Need(s.Child);
        }
        foreach (var c in _vrm.Colliders) Need(c.Node);

        var copies = _vrm.Constraints.Where(c => c.Kind != VrmConstraintKind.Aim).DistinctBy(c => c.Node).ToDictionary(c => c.Node);
        void AddBone(int i)
        {
            if (map[i] >= 0) return;
            // A moved node (FollowAimedLimbs) can come before its new parent's other children.
            if (_parent[i] >= 0) AddBone(_parent[i]);
            int parent = _parent[i] >= 0 ? map[_parent[i]] : _skeleton.Center;
            var position = NodePosition(i);
            int source = copies.TryGetValue(i, out var copy) ? SourceBone(copy, map) : -1;
            if (source >= 0)
            {
                map[i] = _skeleton.AddExtra(nodes[i].Name, position, parent, source, copy!.Weight);
                return;
            }
            // Parts near the end of an arm segment turn with its twist bone.
            if (_skeleton.TwistShare(parent, position) is { Ratio: > 0.5f } twist) parent = twist.TwistBone;
            map[i] = _skeleton.AddExtra(nodes[i].Name, position, parent);
        }
        foreach (int i in _gltf.NodeOrder)
        {
            if (needed[i]) AddBone(i);
        }
        foreach (var s in _vrm.SpringJoints)
        {
            if (s.Child >= 0) _skeleton.SetTail(map[s.Node], map[s.Child]);
        }
        return map;
    }

    /// <summary>The bone whose rotation a constraint copies, or -1. Arm twist is on the MMD twist bones.</summary>
    private int SourceBone(VrmConstraint c, int[] map)
    {
        int bone = map[c.Source];
        if (c.Kind != VrmConstraintKind.Roll) return bone;
        foreach (var side in new[] { "left", "right" })
        {
            if (c.Source == _vrm.Humanoid[$"{side}UpperArm"]) return _skeleton.TwistOf(bone);
            if (c.Source == _vrm.Humanoid[$"{side}Hand"]) return _skeleton.TwistOf(_skeleton.HumanBones[$"{side}LowerArm"]);
        }
        return bone;
    }

    /// <summary>Joint nodes that at least one vertex is weighted to.</summary>
    private IEnumerable<int> UsedJoints()
    {
        var skins = _gltf.Root.Items("skins");
        var used = new HashSet<int>();
        foreach (var node in _gltf.Nodes.Where(n => n.Mesh >= 0 && n.Skin >= 0))
        {
            var joints = skins[node.Skin].Items("joints").Select(j => j.GetInt32()).ToArray();
            foreach (var p in _gltf.Root.Items("meshes")[node.Mesh].Items("primitives"))
            {
                foreach (var (ids, weights) in VrmMeshBuilder.ReadSkin(_gltf, p))
                {
                    for (int i = 0; i < ids.Length; i++) if (weights[i] > 0) used.Add(joints[ids[i]]);
                }
            }
        }
        return used;
    }
}
