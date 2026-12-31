using MmdKimodo.Core.Gltf;
using MmdKimodo.Core.Pmx;

namespace MmdKimodo.Core.Vrm;

/// <summary>
/// VRM expressions as group morphs with MMD's standard names (あ, まばたき ...),
/// followed by the mesh's own morph targets as vertex morphs.
/// </summary>
internal sealed class VrmMorphBuilder(VrmModel vrm, IReadOnlyDictionary<(int Node, int Target), List<PmxVertexMorphOffset>> targets)
{
    private const byte Eyebrow = 1, Eye = 2, Mouth = 3, Other = 4;

    /// <summary>
    /// Expression presets. VMD motions key あ..お, まばたき and ウィンク. The full-face emotions
    /// get names of their own: MMD's 笑い / 怒り move only the eyes / the eyebrows.
    /// </summary>
    private static readonly Dictionary<string, (string Name, byte Panel)> Presets = new()
    {
        ["aa"] = ("あ", Mouth),
        ["ih"] = ("い", Mouth),
        ["ou"] = ("う", Mouth),
        ["ee"] = ("え", Mouth),
        ["oh"] = ("お", Mouth),
        ["blink"] = ("まばたき", Eye),
        ["blinkLeft"] = ("ウィンク", Eye),
        ["blinkRight"] = ("ウィンク右", Eye),
        ["lookUp"] = ("視線上", Eye),
        ["lookDown"] = ("視線下", Eye),
        ["lookLeft"] = ("視線左", Eye),
        ["lookRight"] = ("視線右", Eye),
        ["happy"] = ("喜び顔", Other),
        ["angry"] = ("怒り顔", Other),
        ["sad"] = ("悲しみ顔", Other),
        ["relaxed"] = ("楽しい顔", Other),
        ["surprised"] = ("驚き顔", Other),
        ["neutral"] = ("通常顔", Other),
    };

    /// <summary>Partial expressions of VRoid models that match a standard MMD morph.</summary>
    private static readonly Dictionary<string, string> VroidNames = new()
    {
        ["Fcl_BRW_Angry"] = "怒り",
        ["Fcl_BRW_Sorrow"] = "困る",
        ["Fcl_BRW_Joy"] = "にこり",
        ["Fcl_BRW_Surprised"] = "上",
        ["Fcl_EYE_Joy"] = "笑い",
        ["Fcl_EYE_Surprised"] = "びっくり",
    };

    private readonly HashSet<string> _names = [];

    public PmxMorph[] Build()
    {
        // Targets that move nothing are left out.
        var used = targets.Where(t => t.Value.Count > 0).Select(t => t.Key).ToArray();
        var slots = used.Select((key, i) => (key, i)).ToDictionary(t => t.key, t => t.i);
        var expressions = vrm.Expressions
            .Select(e => (Expression: e, Binds: e.Binds.Where(b => slots.ContainsKey((b.Node, b.Target))).ToArray()))
            .Where(e => e.Binds.Length > 0).ToArray();

        var morphs = new List<PmxMorph>();
        foreach (var (e, binds) in expressions)
        {
            var (name, panel) = e.IsPreset && Presets.TryGetValue(e.Name, out var p) ? p : (e.Name, Other);
            morphs.Add(new PmxMorph
            {
                Name = Unique(name),
                NameEn = e.Name,
                Panel = panel,
                Type = PmxMorphType.Group,
                GroupOffsets = binds.Select(b => new PmxGroupMorphOffset(expressions.Length + slots[(b.Node, b.Target)], b.Weight)).ToArray(),
            });
        }
        foreach (var (node, target) in used)
        {
            var name = TargetName(node, target);
            morphs.Add(new PmxMorph
            {
                Name = Unique(VroidNames.GetValueOrDefault(name, name)),
                NameEn = name,
                Panel = PanelOf(name),
                Type = PmxMorphType.Vertex,
                VertexOffsets = targets[(node, target)].ToArray(),
            });
        }
        return morphs.ToArray();
    }

    private string TargetName(int node, int target)
    {
        var mesh = vrm.Gltf.Root.Items("meshes")[vrm.Gltf.Nodes[node].Mesh];
        // Exporters put the names on the mesh or on its primitives.
        var names = mesh.Prop("extras").Items("targetNames");
        if (names.Length == 0) names = mesh.Items("primitives").Select(p => p.Prop("extras").Items("targetNames")).FirstOrDefault(n => n.Length > 0) ?? [];
        var name = target < names.Length ? names[target].GetString() : null;
        if (string.IsNullOrEmpty(name)) return $"{vrm.Gltf.Nodes[node].Name}_{target}";
        // VRoid: "Face_Blendshape.Fcl_BRW_Angry", "Face.M_F00_000_00_Fcl_BRW_Angry".
        int fcl = name.IndexOf("Fcl_", StringComparison.Ordinal);
        return fcl >= 0 ? name[fcl..] : name;
    }

    private static byte PanelOf(string name) => name switch
    {
        _ when name.StartsWith("Fcl_BRW_", StringComparison.Ordinal) => Eyebrow,
        _ when name.StartsWith("Fcl_EYE_", StringComparison.Ordinal) => Eye,
        _ when name.StartsWith("Fcl_MTH_", StringComparison.Ordinal) => Mouth,
        _ => Other,
    };

    private string Unique(string name)
    {
        var unique = name;
        for (int n = 2; !_names.Add(unique); n++) unique = $"{name}_{n}";
        return unique;
    }
}
