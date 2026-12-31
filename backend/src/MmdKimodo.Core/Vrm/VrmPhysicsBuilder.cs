using System.Numerics;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Vrm;

/// <summary>
/// Approximates VRM spring bones with PMX rigid bodies and spring joints:
/// one capsule per swinging bone, jointed to the previous one, plus bodies
/// that follow the bones for the colliders. Units: PMX space.
/// </summary>
internal sealed class VrmPhysicsBuilder(
    VrmModel vrm,
    Matrix4x4[] world,
    int[] boneOfNode,
    Func<int, Vector3> bonePosition,
    Func<Vector3, Vector3> toPmx)
{
    private const byte ColliderGroup = 0, SwingGroup = 1;
    /// <summary>Acceleration (units/s²) that stiffness 1 or gravity power 1 stands for; sets how fast bones swing back.</summary>
    private const float ForceScale = 160;
    /// <summary>Gravity of the viewer's physics engines (units/s²), as in MMD.</summary>
    private const float EngineGravity = 98;
    /// <summary>VRM 0.x gives the last bone of a chain a 7 cm tail.</summary>
    private const float VirtualTail = 0.07f * VrmConverter.UnitsPerMeter;
    private const float MinRadius = 0.05f;
    private const float SwingLimit = 60 * MathF.PI / 180, TwistLimit = 10 * MathF.PI / 180;

    private sealed class Segment
    {
        public required VrmSpringJoint Joint { get; init; }
        public required Vector3 Start { get; init; }
        public required Vector3 End { get; init; }
        public required float Radius { get; init; }
        public Segment? Parent { get; set; }
        /// <summary>Σ distance from this joint to the center of each body it carries (all masses are 1).</summary>
        public float Load { get; set; }
        public int Body { get; set; }
        public float Length => Vector3.Distance(Start, End);
    }

    private readonly List<PmxRigidBody> _bodies = [];
    private readonly List<PmxJoint> _joints = [];

    public (PmxRigidBody[] Bodies, PmxJoint[] Joints) Build()
    {
        var segments = Segments();
        if (segments.Count == 0) return ([], []);
        var colliders = AddColliders();
        var anchors = new Dictionary<int, int>();
        foreach (var s in segments)
        {
            int node = s.Joint.Node, bone = boneOfNode[node];
            var name = vrm.Gltf.Nodes[node].Name;
            // Bodies that start inside a collider (hair roots in the head) would be pushed out forever.
            bool collides = s.Joint.Collides
                && !colliders.Any(c => SegmentDistance(s.Start, s.End, c.A, c.B) < s.Radius + c.Radius);
            s.Body = _bodies.Count;
            _bodies.Add(Capsule(name, bone, s.Start, s.End, s.Radius) with
            {
                Group = SwingGroup,
                CollisionMask = (ushort)(collides ? 1 << ColliderGroup : 0),
                Mode = PmxRigidBodyMode.DynamicBoneAligned,
                Mass = 1,
                LinearDamping = Damping(s.Joint.Drag),
                AngularDamping = Damping(s.Joint.Drag),
                GravityScale = s.Joint.GravityPower * ForceScale / EngineGravity,
            });
            int parentNode = vrm.Gltf.Nodes[node].Parent;
            int parentBody = s.Parent?.Body ?? Anchor(anchors, parentNode >= 0 ? boneOfNode[parentNode] : 0);
            float spring = MathF.Max(s.Joint.Stiffness, 0.02f) * ForceScale * s.Load;
            _joints.Add(new PmxJoint
            {
                Name = name,
                RigidBodyA = parentBody,
                RigidBodyB = s.Body,
                Position = s.Start,
                Rotation = AlignY(s.End - s.Start),
                AngularLowerLimit = new Vector3(-SwingLimit, -TwistLimit, -SwingLimit),
                AngularUpperLimit = new Vector3(SwingLimit, TwistLimit, SwingLimit),
                SpringAngular = new Vector3(spring),
            });
        }
        return (_bodies.ToArray(), _joints.ToArray());
    }

    /// <summary>Swinging bones, parents before children.</summary>
    private List<Segment> Segments()
    {
        var byNode = vrm.SpringJoints.ToDictionary(j => j.Node);
        var segments = new Dictionary<int, Segment>();
        var ordered = new List<Segment>();
        foreach (int node in vrm.Gltf.NodeOrder)
        {
            // Bodies must not drive the human bones that motions move.
            if (!byNode.TryGetValue(node, out var joint) || vrm.Humanoid.Values.Contains(node)) continue;
            var start = bonePosition(boneOfNode[node]);
            Vector3 end;
            if (joint.Child >= 0) end = bonePosition(boneOfNode[joint.Child]);
            else
            {
                int parent = vrm.Gltf.Nodes[node].Parent;
                var along = parent >= 0 ? start - bonePosition(boneOfNode[parent]) : -Vector3.UnitY;
                end = start + (along.Length() > 1e-4f ? Vector3.Normalize(along) : -Vector3.UnitY) * VirtualTail;
            }
            if (Vector3.Distance(start, end) < 1e-3f) continue;
            var s = new Segment
            {
                Joint = joint,
                Start = start,
                End = end,
                Radius = MathF.Max(joint.HitRadius * VrmConverter.UnitsPerMeter, MinRadius),
            };
            for (int p = vrm.Gltf.Nodes[node].Parent; p >= 0 && s.Parent is null; p = vrm.Gltf.Nodes[p].Parent)
            {
                if (vrm.Humanoid.Values.Contains(p)) break;
                s.Parent = segments.GetValueOrDefault(p);
            }
            segments[node] = s;
            ordered.Add(s);
        }
        foreach (var s in ordered)
        {
            var center = (s.Start + s.End) / 2;
            for (var p = s; p is not null; p = p.Parent) p.Load += Vector3.Distance(p.Start, center);
        }
        return ordered;
    }

    private List<(Vector3 A, Vector3 B, float Radius)> AddColliders()
    {
        var shapes = new List<(Vector3, Vector3, float)>();
        foreach (var c in vrm.Colliders)
        {
            if (c.Radius <= 0) continue;
            int bone = boneOfNode[c.Node];
            var a = toPmx(Vector3.Transform(c.Offset, world[c.Node]));
            var b = toPmx(Vector3.Transform(c.Tail, world[c.Node]));
            float radius = c.Radius * VrmConverter.UnitsPerMeter;
            _bodies.Add(Capsule($"{vrm.Gltf.Nodes[c.Node].Name}_collider", bone, a, b, radius) with
            {
                Group = ColliderGroup,
                CollisionMask = 1 << SwingGroup,
            });
            shapes.Add((a, b, radius));
        }
        return shapes;
    }

    /// <summary>A body that follows <paramref name="bone"/> for chains to hang from; touches nothing.</summary>
    private int Anchor(Dictionary<int, int> anchors, int bone)
    {
        if (anchors.TryGetValue(bone, out int body)) return body;
        var p = bonePosition(bone);
        _bodies.Add(Capsule($"anchor_{bone}", bone, p, p, 0.1f));
        return anchors[bone] = _bodies.Count - 1;
    }

    /// <summary>Body between two points: a capsule, or a sphere when they coincide.</summary>
    private static PmxRigidBody Capsule(string name, int bone, Vector3 a, Vector3 b, float radius)
    {
        float length = Vector3.Distance(a, b);
        bool sphere = length < 1e-3f;
        return new PmxRigidBody
        {
            Name = name,
            Bone = bone,
            Shape = sphere ? PmxRigidBodyShape.Sphere : PmxRigidBodyShape.Capsule,
            Size = new Vector3(radius, sphere ? 0 : length, 0),
            Position = (a + b) / 2,
            Rotation = sphere ? Vector3.Zero : AlignY(b - a),
            Friction = 0.5f,
        };
    }

    /// <summary>Euler angles (PMX order: Y, X, Z) that turn the Y axis to <paramref name="direction"/>.</summary>
    internal static Vector3 AlignY(Vector3 direction)
    {
        var d = Vector3.Normalize(direction);
        return new Vector3(MathF.Acos(Math.Clamp(d.Y, -1, 1)), MathF.Atan2(d.X, d.Z), 0);
    }

    /// <summary>VRM's drag is the speed lost per frame, Bullet's damping the share lost per second.</summary>
    private static float Damping(float drag) => 1 - MathF.Pow(10, -(1 + 6 * Math.Clamp(drag, 0, 1)));

    /// <summary>Shortest distance between two line segments.</summary>
    internal static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = d1.LengthSquared(), e = d2.LengthSquared(), f = Vector3.Dot(d2, r), c = Vector3.Dot(d1, r), b = Vector3.Dot(d1, d2);
        float s = 0, t = 0;
        const float eps = 1e-9f;
        if (a > eps && e > eps)
        {
            float denom = a * e - b * b;
            s = denom > eps ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
            t = (b * s + f) / e;
            if (t < 0) (t, s) = (0, Math.Clamp(-c / a, 0, 1));
            else if (t > 1) (t, s) = (1, Math.Clamp((b - c) / a, 0, 1));
        }
        else if (a > eps) s = Math.Clamp(-c / a, 0, 1);
        else if (e > eps) t = Math.Clamp(f / e, 0, 1);
        return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
    }
}
