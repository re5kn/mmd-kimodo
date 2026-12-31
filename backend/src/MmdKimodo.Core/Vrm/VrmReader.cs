using System.Numerics;
using System.Text.Json;
using MmdKimodo.Core.Gltf;

namespace MmdKimodo.Core.Vrm;

/// <summary>Reads VRM 0.x ("VRM" extension) and VRM 1.0 ("VRMC_*" extensions) files.</summary>
public static class VrmReader
{
    public static VrmModel Read(string path) => Read(File.ReadAllBytes(path));

    public static VrmModel Read(byte[] data)
    {
        try
        {
            var gltf = GlbDocument.Read(data);
            var ext = gltf.Root.Prop("extensions");
            if (ext.Prop("VRMC_vrm") is { } v1) return ReadV1(gltf, v1, ext.Prop("VRMC_springBone"));
            if (ext.Prop("VRM") is { } v0) return ReadV0(gltf, v0);
            throw new InvalidDataException("No VRM data (humanoid information) in the file.");
        }
        catch (Exception e) when (IsMalformed(e))
        {
            throw new InvalidDataException($"Broken VRM file: {e.Message}", e);
        }
    }

    /// <summary>Exceptions that wrong indices or value types in the file's JSON lead to.</summary>
    internal static bool IsMalformed(Exception e) => e is JsonException or InvalidOperationException or IndexOutOfRangeException
        or ArgumentException or FormatException or OverflowException or KeyNotFoundException;

    // ---- VRM 1.0

    private static VrmModel ReadV1(GlbDocument gltf, JsonElement vrm, JsonElement? spring)
    {
        var meta = vrm.Prop("meta");
        var humanoid = new Dictionary<string, int>();
        foreach (var p in vrm.Prop("humanoid").Prop("humanBones")?.EnumerateObject().ToArray() ?? [])
            AddHumanBone(gltf, humanoid, p.Name, p.Value.Int("node"));

        var expressions = new List<VrmExpression>();
        foreach (var (group, preset) in new[] { ("preset", true), ("custom", false) })
        {
            foreach (var p in vrm.Prop("expressions").Prop(group)?.EnumerateObject().ToArray() ?? [])
            {
                expressions.Add(new VrmExpression(p.Name, preset, p.Value.Items("morphTargetBinds")
                    .Select(b => new VrmMorphBind(b.Int("node"), b.Int("index"), b.Float("weight", 1))).ToArray()));
            }
        }

        var colliders = new List<VrmCollider>();
        foreach (var c in spring.Items("colliders"))
        {
            var shape = c.Prop("shape");
            if (shape.Prop("sphere") is { } s)
            {
                var offset = s.Vec3("offset");
                colliders.Add(new VrmCollider(c.Int("node"), offset, offset, s.Float("radius", 0)));
            }
            else if (shape.Prop("capsule") is { } k)
            {
                colliders.Add(new VrmCollider(c.Int("node"), k.Vec3("offset"), k.Vec3("tail"), k.Float("radius", 0)));
            }
        }

        var joints = new List<VrmSpringJoint>();
        foreach (var s in spring.Items("springs"))
        {
            bool collides = s.Items("colliderGroups").Length > 0;
            var js = s.Items("joints");
            // The last joint only marks the tail of the one before it.
            for (int i = 0; i + 1 < js.Length; i++)
            {
                var j = js[i];
                joints.Add(new VrmSpringJoint(j.Int("node"), js[i + 1].Int("node"), j.Float("stiffness", 1),
                    j.Float("gravityPower", 0), j.Float("dragForce", 0.5f), j.Float("hitRadius", 0), collides));
            }
        }

        return new VrmModel
        {
            Gltf = gltf,
            IsV0 = false,
            Name = meta.Str("name") ?? "",
            Comment = JoinLines(
                Line("作者", string.Join(", ", meta.Items("authors").Select(a => a.GetString()))),
                Line("バージョン", meta.Str("version")),
                Line("ライセンス", meta.Str("licenseUrl")),
                Line("その他のライセンス", meta.Str("otherLicenseUrl"))),
            Humanoid = CheckHumanoid(humanoid),
            Materials = gltf.Root.Items("materials").Select((m, i) => ReadGltfMaterial(m, i)).ToArray(),
            Expressions = expressions.ToArray(),
            Colliders = colliders.ToArray(),
            SpringJoints = UniqueNodes(joints),
            Constraints = ReadConstraints(gltf),
            FirstPersonOnlyNodes = vrm.Prop("firstPerson").Items("meshAnnotations")
                .Where(a => a.Str("type") == "firstPersonOnly").Select(a => a.Int("node")).ToHashSet(),
        };
    }

    private static VrmConstraint[] ReadConstraints(GlbDocument gltf)
    {
        var list = new List<VrmConstraint>();
        var nodes = gltf.Root.Items("nodes");
        for (int i = 0; i < nodes.Length; i++)
        {
            var c = nodes[i].Prop("extensions").Prop("VRMC_node_constraint").Prop("constraint");
            foreach (var (key, kind) in new[] { ("roll", VrmConstraintKind.Roll), ("aim", VrmConstraintKind.Aim), ("rotation", VrmConstraintKind.Rotation) })
            {
                if (c.Prop(key) is { } k && k.Int("source") is >= 0 and var source && source < nodes.Length)
                    list.Add(new VrmConstraint(i, source, kind, Math.Clamp(k.Float("weight", 1), 0, 1)));
            }
        }
        return list.ToArray();
    }

    /// <summary>glTF material, with the VRM 1.0 MToon extension when present.</summary>
    private static VrmMaterial ReadGltfMaterial(JsonElement m, int index)
    {
        var pbr = m.Prop("pbrMetallicRoughness");
        var ext = m.Prop("extensions");
        var mtoon = ext.Prop("VRMC_materials_mtoon");
        var texture = pbr.Prop("baseColorTexture");
        var transform = texture.Prop("extensions").Prop("KHR_texture_transform");
        var offset = transform.Floats("offset", 0, 0);
        var scale = transform.Floats("scale", 1, 1);
        var c = pbr.Floats("baseColorFactor", 1, 1, 1, 1);
        var color = new Vector4(ToSrgb(new Vector3(c[0], c[1], c[2])), c[3]);
        bool unlit = mtoon is null && ext.Prop("KHR_materials_unlit") is not null;
        return new VrmMaterial
        {
            Name = MaterialName(m, index),
            Color = color,
            Texture = texture.Int("index"),
            UvTransform = new Vector4(offset[0], offset[1], scale[0], scale[1]),
            ShadeColor = unlit ? null
                : mtoon is not null ? ToSrgb(mtoon.Vec3("shadeColorFactor"))
                // Plain glTF materials have no shade color: a neutral, soft shadow.
                : 0.75f * new Vector3(color.X, color.Y, color.Z),
            ShadingToony = mtoon is null ? 0.5f : mtoon.Float("shadingToonyFactor", 0.9f),
            ShadingShift = mtoon.Float("shadingShiftFactor", 0),
            MatcapTexture = mtoon.Vec3("matcapFactor", Vector3.One) == Vector3.Zero ? -1 : mtoon.Prop("matcapTexture").Int("index"),
            AlphaMode = m.Str("alphaMode") switch { "MASK" => VrmAlphaMode.Mask, "BLEND" => VrmAlphaMode.Blend, _ => VrmAlphaMode.Opaque },
            AlphaCutoff = m.Float("alphaCutoff", 0.5f),
            DoubleSided = m.Bool("doubleSided"),
            RenderQueue = mtoon.Int("renderQueueOffsetNumber", 0),
            OutlineWidth = mtoon.Str("outlineWidthMode") is null or "none" ? 0 : mtoon.Float("outlineWidthFactor", 0),
            OutlineColor = ToSrgb(mtoon.Vec3("outlineColorFactor")),
        };
    }

    // ---- VRM 0.x

    private static VrmModel ReadV0(GlbDocument gltf, JsonElement vrm)
    {
        var meta = vrm.Prop("meta");
        var humanoid = new Dictionary<string, int>();
        foreach (var b in vrm.Prop("humanoid").Items("humanBones"))
            AddHumanBone(gltf, humanoid, V1BoneName(b.Str("bone") ?? ""), b.Int("node"));

        var nodesByMesh = Enumerable.Range(0, gltf.Nodes.Length).ToLookup(i => gltf.Nodes[i].Mesh);
        var expressions = vrm.Prop("blendShapeMaster").Items("blendShapeGroups").Select(g =>
        {
            var preset = V1ExpressionName(g.Str("presetName"));
            // UniVRM 0.x has no "surprised" preset; it is a custom shape by convention.
            if (preset is null && string.Equals(g.Str("name"), "surprised", StringComparison.OrdinalIgnoreCase)) preset = "surprised";
            var binds = g.Items("binds").SelectMany(b => nodesByMesh[b.Int("mesh", -2)]
                .Select(node => new VrmMorphBind(node, b.Int("index"), b.Float("weight", 100) / 100))).ToArray();
            return new VrmExpression(preset ?? g.Str("name") ?? "", preset is not null, binds);
        }).ToArray();

        var secondary = vrm.Prop("secondaryAnimation");
        var colliders = secondary.Items("colliderGroups").SelectMany(g => g.Items("colliders").Select(c =>
        {
            // Collider offsets are written with the opposite Z sign of glTF space.
            var offset = ((JsonElement?)c).XyzObject("offset") * new Vector3(1, 1, -1);
            return new VrmCollider(g.Int("node"), offset, offset, c.Float("radius", 0));
        })).ToArray();

        var joints = new List<VrmSpringJoint>();
        foreach (var g in secondary.Items("boneGroups"))
        {
            bool collides = g.Items("colliderGroups").Length > 0;
            // Every node below the listed ones swings with the group's settings.
            var stack = new Stack<int>(g.Items("bones").Select(b => b.GetInt32()).Reverse());
            while (stack.TryPop(out int node))
            {
                var children = gltf.Nodes[node].Children;
                joints.Add(new VrmSpringJoint(node, children.Length > 0 ? children[0] : -1,
                    // The misspelled key is part of the VRM 0.x format.
                    g.Float("stiffiness", 1), g.Float("gravityPower", 0), g.Float("dragForce", 0.4f), g.Float("hitRadius", 0), collides));
                foreach (int c in children.Reverse()) stack.Push(c);
            }
        }

        var properties = vrm.Items("materialProperties");
        return new VrmModel
        {
            Gltf = gltf,
            IsV0 = true,
            Name = meta.Str("title") ?? "",
            Comment = JoinLines(
                Line("作者", meta.Str("author")),
                Line("バージョン", meta.Str("version")),
                Line("ライセンス", meta.Str("licenseName")),
                Line("ライセンスURL", meta.Str("otherLicenseUrl")),
                Line("その他の許諾条件", meta.Str("otherPermissionUrl"))),
            Humanoid = CheckHumanoid(humanoid),
            Materials = gltf.Root.Items("materials").Select((m, i) =>
                i < properties.Length ? ReadV0Material(m, properties[i], i) : ReadGltfMaterial(m, i)).ToArray(),
            Expressions = expressions,
            Colliders = colliders,
            SpringJoints = UniqueNodes(joints),
            Constraints = [],
            FirstPersonOnlyNodes = vrm.Prop("firstPerson").Items("meshAnnotations")
                .Where(a => a.Str("firstPersonFlag") == "FirstPersonOnly").SelectMany(a => nodesByMesh[a.Int("mesh", -2)]).ToHashSet(),
        };
    }

    /// <summary>Unity material properties (colors are sRGB there already).</summary>
    private static VrmMaterial ReadV0Material(JsonElement m, JsonElement p, int index)
    {
        var shader = p.Str("shader") ?? "";
        bool mtoon = shader == "VRM/MToon";
        if (!mtoon && !shader.StartsWith("VRM/Unlit", StringComparison.Ordinal)) return ReadGltfMaterial(m, index);
        var (f, v, t) = (p.Prop("floatProperties"), p.Prop("vectorProperties"), p.Prop("textureProperties"));
        var c = v.Floats("_Color", 1, 1, 1, 1);
        // Unity's texture origin is bottom-left: convert the offset to glTF's top-left.
        var st = v.Floats("_MainTex", 0, 0, 1, 1);
        // 0.x and 1.0 place the shading border differently (same conversion as UniVRM / three-vrm).
        float shift0 = f.Float("_ShadeShift", 0), toony0 = f.Float("_ShadeToony", 0.9f);
        float toony = toony0 + (1 - toony0) * (0.5f + 0.5f * shift0);
        int blend = mtoon ? f.Int("_BlendMode", 0) : shader switch
        {
            "VRM/UnlitCutout" => 1,
            "VRM/UnlitTransparent" or "VRM/UnlitTransparentZWrite" => 2,
            _ => 0,
        };
        return new VrmMaterial
        {
            Name = MaterialName(m, index),
            Color = new Vector4(c[0], c[1], c[2], c[3]),
            Texture = t.Int("_MainTex"),
            UvTransform = new Vector4(st[0], 1 - st[3] - st[1], st[2], st[3]),
            ShadeColor = mtoon ? v.Vec3("_ShadeColor", new Vector3(0.97f, 0.81f, 0.86f)) : null,
            ShadingToony = toony,
            ShadingShift = -shift0 - (1 - toony),
            MatcapTexture = t.Int("_SphereAdd"),
            AlphaMode = blend switch { 0 => VrmAlphaMode.Opaque, 1 => VrmAlphaMode.Mask, _ => VrmAlphaMode.Blend },
            AlphaCutoff = f.Float("_Cutoff", 0.5f),
            DoubleSided = mtoon ? f.Int("_CullMode", 2) == 0 : m.Bool("doubleSided"),
            RenderQueue = p.Int("renderQueue", 0),
            // Centimeters in 0.x.
            OutlineWidth = f.Int("_OutlineWidthMode", 0) == 0 ? 0 : f.Float("_OutlineWidth", 0) * 0.01f,
            OutlineColor = v.Vec3("_OutlineColor"),
        };
    }

    /// <summary>1.0 renamed the thumb bones: 0.x "proximal" is the metacarpal.</summary>
    private static string V1BoneName(string v0) => v0 switch
    {
        "leftThumbProximal" => "leftThumbMetacarpal",
        "leftThumbIntermediate" => "leftThumbProximal",
        "rightThumbProximal" => "rightThumbMetacarpal",
        "rightThumbIntermediate" => "rightThumbProximal",
        _ => v0,
    };

    private static string? V1ExpressionName(string? v0) => v0?.ToLowerInvariant() switch
    {
        "a" => "aa",
        "i" => "ih",
        "u" => "ou",
        "e" => "ee",
        "o" => "oh",
        "blink" => "blink",
        "blink_l" => "blinkLeft",
        "blink_r" => "blinkRight",
        "joy" => "happy",
        "angry" => "angry",
        "sorrow" => "sad",
        "fun" => "relaxed",
        "lookup" => "lookUp",
        "lookdown" => "lookDown",
        "lookleft" => "lookLeft",
        "lookright" => "lookRight",
        "neutral" => "neutral",
        _ => null,
    };

    // ---- shared

    private static readonly string[] RequiredBones =
    [
        "hips", "spine", "head",
        "leftUpperArm", "leftLowerArm", "leftHand", "rightUpperArm", "rightLowerArm", "rightHand",
        "leftUpperLeg", "leftLowerLeg", "leftFoot", "rightUpperLeg", "rightLowerLeg", "rightFoot",
    ];

    private static void AddHumanBone(GlbDocument gltf, Dictionary<string, int> humanoid, string name, int node)
    {
        if (node >= 0 && node < gltf.Nodes.Length) humanoid[name] = node;
    }

    private static Dictionary<string, int> CheckHumanoid(Dictionary<string, int> humanoid)
    {
        var missing = RequiredBones.Where(b => !humanoid.ContainsKey(b)).ToArray();
        if (missing.Length > 0) throw new InvalidDataException($"Required humanoid bones are missing: {string.Join(", ", missing)}.");
        return humanoid;
    }

    /// <summary>A node can swing only once; the first setting wins.</summary>
    private static VrmSpringJoint[] UniqueNodes(IEnumerable<VrmSpringJoint> joints)
        => joints.Where(j => j.Node >= 0).DistinctBy(j => j.Node).ToArray();

    private static string MaterialName(JsonElement m, int index) => m.Str("name") is { Length: > 0 } n ? n : $"material_{index}";

    private static Vector3 ToSrgb(Vector3 linear) => new(ToSrgb(linear.X), ToSrgb(linear.Y), ToSrgb(linear.Z));

    private static float ToSrgb(float v)
        => v <= 0 ? 0 : v >= 1 ? 1 : v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;

    private static string? Line(string label, string? value) => string.IsNullOrWhiteSpace(value) ? null : $"{label}: {value}";

    private static string JoinLines(params string?[] lines) => string.Join('\n', lines.Where(l => l is not null));
}
