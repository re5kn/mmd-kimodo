using System.Numerics;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Humanoid;

/// <summary>
/// Builds the standard MMD skeleton (Japanese bone names, twist bones, leg
/// IK) from the joint positions of a humanoid model, so VMD motions and
/// Kimodo work on models that are not PMX. Joints are named as in VRM 1.0
/// ("leftUpperArm") and given in PMX space, arms already in MMD's A-pose.
/// </summary>
public sealed class MmdSkeletonBuilder
{
    /// <summary>MMD bone before its indices are final (tails are linked at the end).</summary>
    private sealed record Entry(string Name, string NameEn, Vector3 Position, int Parent, PmxBoneFlags Flags)
    {
        public int Tail { get; set; } = -1;
        public int AppendParent { get; init; } = -1;
        public float AppendRatio { get; init; }
        public Vector3? FixedAxis { get; init; }
        public PmxIk? Ik { get; init; }
    }

    private const PmxBoneFlags Rotate = PmxBoneFlags.Rotatable | PmxBoneFlags.Visible | PmxBoneFlags.Operable;
    private const PmxBoneFlags Move = Rotate | PmxBoneFlags.Movable;

    private readonly IReadOnlyDictionary<string, Vector3> _joints;
    private readonly List<Entry> _bones = [];
    private readonly Dictionary<string, int> _byName = [];
    private readonly Dictionary<string, int> _human = [];

    /// <summary>Humanoid joint name -> bone that carries its skin.</summary>
    public IReadOnlyDictionary<string, int> HumanBones => _human;
    /// <summary>Bone for everything above the hips (the model's root nodes).</summary>
    public int Center => _byName["センター"];

    public MmdSkeletonBuilder(IReadOnlyDictionary<string, Vector3> joints)
    {
        _joints = joints;
        AddTorso();
        AddArm("left", "左");
        AddArm("right", "右");
        AddLeg("left", "左");
        AddLeg("right", "右");
        AddLegIk("左");
        AddLegIk("右");
    }

    public int IndexOf(string name) => _byName.GetValueOrDefault(name, -1);

    public Vector3 PositionOf(int bone) => _bones[bone].Position;

    /// <summary>
    /// Adds a bone of the model itself (hair, skirt ...). Taken names get a number.
    /// With <paramref name="copyFrom"/> it also turns with that bone, by <paramref name="ratio"/>.
    /// </summary>
    public int AddExtra(string name, Vector3 position, int parent, int copyFrom = -1, float ratio = 0)
    {
        var unique = name;
        for (int n = 2; _byName.ContainsKey(unique); n++) unique = $"{name}_{n}";
        return Add(new Entry(unique, name, position, parent, Rotate | (copyFrom >= 0 ? PmxBoneFlags.AppendRotate : 0))
        {
            AppendParent = copyFrom,
            AppendRatio = ratio,
        });
    }

    /// <summary>Shows bone <paramref name="bone"/> as pointing to <paramref name="tail"/>.</summary>
    public void SetTail(int bone, int tail)
    {
        if (_bones[bone].Tail < 0) _bones[bone].Tail = tail;
    }

    public PmxBone[] Build() => _bones.Select(b => new PmxBone
    {
        Name = b.Name,
        NameEn = b.NameEn,
        Position = b.Position,
        Parent = b.Parent,
        Flags = b.Flags | (b.Tail >= 0 ? PmxBoneFlags.TailIsBone : 0),
        TailBone = b.Tail,
        AppendParent = b.AppendParent,
        AppendRatio = b.AppendRatio,
        FixedAxis = b.FixedAxis,
        Ik = b.Ik,
    }).ToArray();

    /// <summary>
    /// How much of an upper arm / forearm vertex's weight goes to the twist
    /// bone: none at the start of the segment, all at its end. Null when the
    /// bone has no twist bone.
    /// </summary>
    public (int TwistBone, float Ratio)? TwistShare(int bone, Vector3 vertex)
    {
        if (!_twists.TryGetValue(bone, out var t)) return null;
        var axis = t.End - _bones[bone].Position;
        float ratio = Vector3.Dot(vertex - _bones[bone].Position, axis) / MathF.Max(axis.LengthSquared(), 1e-9f);
        return (t.Bone, Math.Clamp(ratio, 0, 1));
    }

    /// <summary>The twist bone of an upper arm or forearm, otherwise the bone itself.</summary>
    public int TwistOf(int bone) => _twists.TryGetValue(bone, out var t) ? t.Bone : bone;

    private readonly Dictionary<int, (int Bone, Vector3 End)> _twists = [];

    private int Add(string name, string nameEn, Vector3 position, int parent, PmxBoneFlags flags)
        => Add(new Entry(name, nameEn, position, parent, flags));

    private int Add(Entry e)
    {
        _bones.Add(e);
        _byName[e.Name] = _bones.Count - 1;
        return _bones.Count - 1;
    }

    /// <summary>Adds the bone of a humanoid joint and returns it, or <paramref name="parent"/> when the model lacks the joint.</summary>
    private int AddHuman(string joint, string name, int parent, PmxBoneFlags flags = Rotate)
    {
        if (!_joints.TryGetValue(joint, out var p)) return parent;
        int i = Add(name, joint, p, parent, flags);
        _human[joint] = i;
        SetTail(parent, i);
        return i;
    }

    private void AddTorso()
    {
        var hips = _joints["hips"];
        var spine = _joints["spine"];
        int root = Add("全ての親", "root", Vector3.Zero, -1, Move);
        int center = Add("センター", "center", new Vector3(0, spine.Y * 0.65f, 0), root, Move);
        int groove = Add("グルーブ", "groove", new Vector3(0, spine.Y * 0.67f, 0), center, Move);
        int waist = Add("腰", "waist", hips, groove, Rotate);
        // MMD turns the upper and the lower body around the same point, the waist.
        int lower = Add("下半身", "hips", spine, waist, Rotate);
        _human["hips"] = lower;
        int torso = AddHuman("spine", "上半身", waist);
        torso = AddHuman("chest", "上半身2", torso);
        torso = AddHuman("upperChest", "上半身3", torso);
        _torso = torso;
        int neck = AddHuman("neck", "首", torso);
        int head = AddHuman("head", "頭", neck);
        AddHuman("jaw", "あご", head);
        AddEyes(head);
    }

    private int _torso;

    private void AddEyes(int head)
    {
        var eyes = new[] { ("leftEye", "左目"), ("rightEye", "右目") }.Where(e => _joints.ContainsKey(e.Item1)).ToArray();
        if (eyes.Length == 0) return;
        var mid = eyes.Aggregate(Vector3.Zero, (s, e) => s + _joints[e.Item1]) / eyes.Length;
        // 両目 turns both eyes at once.
        int both = Add("両目", "eyes", new Vector3(0, mid.Y + 5, mid.Z), head, Rotate);
        foreach (var (joint, name) in eyes)
        {
            _human[joint] = Add(new Entry(name, joint, _joints[joint], head, Rotate | PmxBoneFlags.AppendRotate)
            {
                AppendParent = both,
                AppendRatio = 1,
            });
        }
    }

    private void AddArm(string side, string jp)
    {
        int parent = AddHuman($"{side}Shoulder", $"{jp}肩", _torso);
        int upper = AddHuman($"{side}UpperArm", $"{jp}腕", parent);
        int upperTwist = AddTwist(upper, $"{jp}腕捩", $"{side}ArmTwist", _joints[$"{side}LowerArm"]);
        int lower = AddHuman($"{side}LowerArm", $"{jp}ひじ", upperTwist);
        SetTail(upper, lower);
        int lowerTwist = AddTwist(lower, $"{jp}手捩", $"{side}HandTwist", _joints[$"{side}Hand"]);
        int hand = AddHuman($"{side}Hand", $"{jp}手首", lowerTwist);
        SetTail(lower, hand);
        AddFinger(hand, side, "Thumb", $"{jp}親指", ["Metacarpal", "Proximal", "Distal"], "０１２");
        foreach (var (en, name) in new[] { ("Index", "人指"), ("Middle", "中指"), ("Ring", "薬指"), ("Little", "小指") })
            AddFinger(hand, side, en, jp + name, ["Proximal", "Intermediate", "Distal"], "１２３");
    }

    private void AddFinger(int hand, string side, string en, string name, string[] parts, string digits)
    {
        int parent = hand;
        for (int i = 0; i < parts.Length; i++) parent = AddHuman($"{side}{en}{parts[i]}", name + digits[i], parent);
    }

    private int AddTwist(int bone, string name, string nameEn, Vector3 end)
    {
        var start = _bones[bone].Position;
        int twist = Add(new Entry(name, nameEn, (start + end) / 2, bone, Rotate | PmxBoneFlags.FixedAxis)
        {
            FixedAxis = Vector3.Normalize(end - start),
        });
        _twists[bone] = (twist, end);
        return twist;
    }

    private void AddLeg(string side, string jp)
    {
        int upper = AddHuman($"{side}UpperLeg", $"{jp}足", _byName["下半身"]);
        int lower = AddHuman($"{side}LowerLeg", $"{jp}ひざ", upper);
        int foot = AddHuman($"{side}Foot", $"{jp}足首", lower);
        var ankle = _joints[$"{side}Foot"];
        bool hasToes = _joints.TryGetValue($"{side}Toes", out var toes);
        // The tip of the foot, on the floor. Humanoid "toes" are the toe joint, about 2/3 of the way.
        var forward = hasToes ? (toes - ankle) * 1.5f : new Vector3(0, 0, -1.8f);
        int tip = Add($"{jp}つま先", $"{side}ToeTip", new Vector3(ankle.X + forward.X, 0, ankle.Z + forward.Z), foot, Rotate);
        SetTail(foot, tip);
        if (hasToes) _human[$"{side}Toes"] = Add($"{jp}足先EX", $"{side}Toes", toes, foot, Rotate);
    }

    private void AddLegIk(string jp)
    {
        int foot = _byName[$"{jp}足首"], tip = _byName[$"{jp}つま先"];
        var ankle = _bones[foot].Position;
        int parent = Add($"{jp}足IK親", $"{_bones[foot].NameEn}IkParent", ankle with { Y = 0 }, _byName["全ての親"], Move);
        int footIk = Add(new Entry($"{jp}足ＩＫ", $"{_bones[foot].NameEn}Ik", ankle, parent, Move | PmxBoneFlags.Ik)
        {
            // The values most MMD models use; knees only bend backwards.
            Ik = new PmxIk
            {
                Target = foot,
                LoopCount = 40,
                LimitAngle = 2,
                Links =
                [
                    new PmxIkLink
                    {
                        Bone = _byName[$"{jp}ひざ"],
                        HasLimit = true,
                        Min = new Vector3(-MathF.PI, 0, 0),
                        Max = new Vector3(-0.5f * MathF.PI / 180, 0, 0),
                    },
                    new PmxIkLink { Bone = _byName[$"{jp}足"] },
                ],
            },
        });
        Add(new Entry($"{jp}つま先ＩＫ", $"{_bones[tip].NameEn}Ik", _bones[tip].Position, footIk, Move | PmxBoneFlags.Ik)
        {
            Ik = new PmxIk { Target = tip, LoopCount = 3, LimitAngle = 4, Links = [new PmxIkLink { Bone = foot }] },
        });
    }
}
