using System.Text.Json.Nodes;

namespace MmdKimodo.Tests;

/// <summary>
/// A tiny VRM: a T-pose humanoid skeleton 1.4 m high whose mesh is one
/// triangle per case under test. The 0.x and the 1.0 file describe the same
/// character (0.x faces -Z, so X and Z are negated).
/// </summary>
internal static class SampleVrm
{
    private static readonly (string Bone, string? Parent, float X, float Y, float Z)[] Bones =
    [
        ("hips", null, 0, 0.9f, 0),
        ("spine", "hips", 0, 1, 0),
        ("chest", "spine", 0, 1.1f, 0),
        ("neck", "chest", 0, 1.3f, 0),
        ("head", "neck", 0, 1.4f, 0),
        ("leftUpperArm", "chest", 0.1f, 1.25f, 0),
        ("leftLowerArm", "leftUpperArm", 0.3f, 1.25f, 0),
        ("leftHand", "leftLowerArm", 0.5f, 1.25f, 0),
        ("leftThumbMetacarpal", "leftHand", 0.52f, 1.25f, 0.02f),
        ("rightUpperArm", "chest", -0.1f, 1.25f, 0),
        ("rightLowerArm", "rightUpperArm", -0.3f, 1.25f, 0),
        ("rightHand", "rightLowerArm", -0.5f, 1.25f, 0),
        ("leftUpperLeg", "hips", 0.08f, 0.85f, 0),
        ("leftLowerLeg", "leftUpperLeg", 0.08f, 0.48f, 0),
        ("leftFoot", "leftLowerLeg", 0.08f, 0.08f, 0),
        ("rightUpperLeg", "hips", -0.08f, 0.85f, 0),
        ("rightLowerLeg", "rightUpperLeg", -0.08f, 0.48f, 0),
        ("rightFoot", "rightLowerLeg", -0.08f, 0.08f, 0),
    ];

    public static readonly byte[] Image = [1, 2, 3, 4];

    public static byte[] Build(bool v0, Action<JsonObject>? change = null)
    {
        float s = v0 ? -1 : 1;
        var b = new GlbBuilder();
        var nodes = new JsonArray { new JsonObject { ["name"] = "Root", ["children"] = new JsonArray(1) } };
        int NodeOf(string bone) => 1 + Array.FindIndex(Bones, x => x.Bone == bone);
        foreach (var (name, parent, x, y, z) in Bones)
        {
            var (_, _, px, py, pz) = parent is null ? default : Bones[NodeOf(parent) - 1];
            var node = Node($"J_{name}", (x - px) * s, y - py, (z - pz) * s);
            nodes.Add(node);
            if (parent is not null) AddChild(nodes, NodeOf(parent), nodes.Count - 1);
        }
        // Two hair bones and their tip, hanging behind the head.
        int hair = nodes.Count, mesh = hair + 3;
        nodes.Add(Node("Hair1", 0, 0, -0.1f * s, hair + 1));
        nodes.Add(Node("Hair2", 0, -0.1f, 0, hair + 2));
        nodes.Add(Node("HairTip", 0, -0.1f, 0));
        AddChild(nodes, NodeOf("head"), hair);
        nodes.Add(new JsonObject { ["name"] = "Body", ["mesh"] = 0, ["skin"] = 0 });
        b.Root["nodes"] = nodes;

        // Triangle: on the left upper arm's middle, on the hair, on the head.
        int[] joints = [NodeOf("leftUpperArm"), hair, NodeOf("head")];
        float[][] at = [[0.2f, 1.25f, 0], [0, 1.4f, -0.1f], [0, 1.5f, 0]];
        var inverse = joints.SelectMany(j =>
        {
            var (x, y, z) = j == hair ? (0, 1.4f, -0.1f) : (Bones[j - 1].X, Bones[j - 1].Y, Bones[j - 1].Z);
            return new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -x * s, -y, -z * s, 1 };
        }).ToArray();
        b.Root["skins"] = new JsonArray(new JsonObject { ["joints"] = Ints(joints), ["inverseBindMatrices"] = b.Floats("MAT4", inverse) });
        var primitive = new JsonObject
        {
            ["attributes"] = new JsonObject
            {
                ["POSITION"] = b.Floats("VEC3", at.SelectMany(p => new[] { p[0] * s, p[1], p[2] * s }).ToArray()),
                ["NORMAL"] = b.Floats("VEC3", 0, 0, s, 0, 0, s, 0, 0, s),
                ["TEXCOORD_0"] = b.Floats("VEC2", 0, 0, 1, 0, 0, 1),
                ["JOINTS_0"] = b.Bytes("VEC4", 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0),
                ["WEIGHTS_0"] = b.Floats("VEC4", 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0),
            },
            ["indices"] = b.Shorts("SCALAR", 0, 1, 2),
            ["targets"] = new JsonArray(
                new JsonObject { ["POSITION"] = b.Floats("VEC3", 0, 0, 0, 0, 0, 0, 0, 0.01f, 0.02f * s) },
                new JsonObject { ["POSITION"] = b.Floats("VEC3", 0, 0, 0, 0, 0, 0, 0, 0, 0) }),
            ["material"] = 0,
        };
        // The second primitive shares the vertices and uses the blended material.
        var second = primitive.DeepClone().AsObject();
        second["material"] = 1;
        b.Root["meshes"] = new JsonArray(new JsonObject
        {
            ["primitives"] = new JsonArray(second, primitive),
            ["extras"] = new JsonObject { ["targetNames"] = new JsonArray("Face.Fcl_MTH_A", "Face.Empty") },
        });
        b.Root["images"] = new JsonArray(new JsonObject { ["name"] = "Skin/01", ["mimeType"] = "image/png", ["bufferView"] = b.View(Image) });
        b.Root["textures"] = new JsonArray(new JsonObject { ["source"] = 0 });
        b.Root["materials"] = JsonNode.Parse(v0 ? """[{ "name": "Glass" }, { "name": "Skin" }]""" : """
            [
              { "name": "Glass", "alphaMode": "BLEND", "pbrMetallicRoughness": { "baseColorFactor": [1, 1, 1, 0.5] }, "extensions": { "KHR_materials_unlit": {} } },
              {
                "name": "Skin", "alphaMode": "MASK", "alphaCutoff": 0.4, "doubleSided": true,
                "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 } },
                "extensions": { "VRMC_materials_mtoon": {
                  "shadeColorFactor": [1, 0.21404114, 0.21404114], "shadingToonyFactor": 1, "shadingShiftFactor": 0,
                  "outlineWidthMode": "worldCoordinates", "outlineWidthFactor": 0.0008, "outlineColorFactor": [0, 0, 0] } }
              }
            ]
            """);
        // Listed so that the blended material comes first in the file.
        primitive["material"] = 1;
        second["material"] = 0;

        var human = Bones.Select(x => (x.Bone, Node: NodeOf(x.Bone)));
        if (v0)
        {
            b.Root["extensions"] = new JsonObject { ["VRM"] = V0(human, NodeOf("head"), hair) };
        }
        else
        {
            var bones = new JsonObject();
            foreach (var (name, node) in human) bones[name] = new JsonObject { ["node"] = node };
            b.Root["extensions"] = new JsonObject
            {
                ["VRMC_vrm"] = new JsonObject
                {
                    ["meta"] = JsonNode.Parse("""{ "name": "テスト", "authors": ["A", "B"], "licenseUrl": "https://vrm.dev/licenses/1.0/" }"""),
                    ["humanoid"] = new JsonObject { ["humanBones"] = bones },
                    ["expressions"] = JsonNode.Parse($$"""
                        { "preset": {
                            "aa": { "morphTargetBinds": [{ "node": {{mesh}}, "index": 0, "weight": 0.5 }] },
                            "blink": { "morphTargetBinds": [{ "node": {{mesh}}, "index": 1, "weight": 1 }] } } }
                        """),
                },
                ["VRMC_springBone"] = JsonNode.Parse($$"""
                    {
                      "colliders": [{ "node": {{NodeOf("head")}}, "shape": { "sphere": { "offset": [0, 0, 0.02], "radius": 0.05 } } }],
                      "colliderGroups": [{ "colliders": [0] }],
                      "springs": [{ "colliderGroups": [0], "joints": [
                        { "node": {{hair}}, "stiffness": 1, "hitRadius": 0.02, "dragForce": 0.4 },
                        { "node": {{hair + 1}}, "stiffness": 1, "hitRadius": 0.02, "dragForce": 0.4, "gravityPower": 0.5 },
                        { "node": {{hair + 2}} }] }]
                    }
                    """),
            };
        }
        change?.Invoke(b.Root);
        return b.Build();
    }

    private static JsonObject V0(IEnumerable<(string Bone, int Node)> human, int head, int hair) => new()
    {
        ["meta"] = JsonNode.Parse("""{ "title": "テスト", "author": "A, B" }"""),
        ["humanoid"] = new JsonObject
        {
            ["humanBones"] = new JsonArray(human.Select(h => (JsonNode)new JsonObject
            {
                ["bone"] = h.Bone == "leftThumbMetacarpal" ? "leftThumbProximal" : h.Bone, ["node"] = h.Node,
            }).ToArray()),
        },
        ["blendShapeMaster"] = JsonNode.Parse("""
            { "blendShapeGroups": [
              { "name": "A", "presetName": "a", "binds": [{ "mesh": 0, "index": 0, "weight": 50 }] },
              { "name": "Blink", "presetName": "blink", "binds": [{ "mesh": 0, "index": 1, "weight": 100 }] }] }
            """),
        ["secondaryAnimation"] = JsonNode.Parse($$"""
            {
              "boneGroups": [{ "stiffiness": 1, "dragForce": 0.4, "hitRadius": 0.02, "bones": [{{hair}}], "colliderGroups": [0] }],
              "colliderGroups": [{ "node": {{head}}, "colliders": [{ "offset": { "x": 0, "y": 0, "z": 0.02 }, "radius": 0.05 }] }]
            }
            """),
        ["materialProperties"] = JsonNode.Parse("""
            [
              { "name": "Glass", "shader": "VRM/UnlitTransparent", "renderQueue": 3000, "vectorProperties": { "_Color": [1, 1, 1, 0.5] } },
              {
                "name": "Skin", "shader": "VRM/MToon", "renderQueue": 2450,
                "floatProperties": { "_BlendMode": 1, "_Cutoff": 0.4, "_CullMode": 0, "_ShadeToony": 1, "_ShadeShift": 0, "_OutlineWidthMode": 1, "_OutlineWidth": 0.08 },
                "vectorProperties": { "_ShadeColor": [1, 0.5, 0.5, 1], "_OutlineColor": [0, 0, 0, 1] },
                "textureProperties": { "_MainTex": 0 }
              }
            ]
            """),
    };

    private static JsonObject Node(string name, float x, float y, float z, params int[] children)
    {
        var n = new JsonObject { ["name"] = name, ["translation"] = new JsonArray(x, y, z) };
        if (children.Length > 0) n["children"] = Ints(children);
        return n;
    }

    private static void AddChild(JsonArray nodes, int parent, int child)
    {
        var node = nodes[parent]!.AsObject();
        if (node["children"] is not JsonArray list) node["children"] = list = [];
        list.Add(child);
    }

    private static JsonArray Ints(int[] v) => new(v.Select(i => (JsonNode)i).ToArray());
}
