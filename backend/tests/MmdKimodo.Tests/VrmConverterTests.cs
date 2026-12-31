using System.Numerics;
using System.Text.Json.Nodes;
using MmdKimodo.Core.Pmx;
using MmdKimodo.Core.Vrm;

namespace MmdKimodo.Tests;

/// <summary>VRM 0.x and 1.0 files of the same character must give the same PMX model.</summary>
public class VrmConverterTests
{
    private static ConvertedModel Convert(bool v0, Action<JsonObject>? change = null) => VrmConverter.Convert(VrmReader.Read(SampleVrm.Build(v0, change)));

    private static PmxBone Bone(PmxModel m, string name) => m.Bones.Single(b => b.Name == name);

    private static string? ParentName(PmxModel m, string name) => Bone(m, name).Parent is >= 0 and var p ? m.Bones[p].Name : null;

    private static void Near(Vector3 expected, Vector3 actual)
        => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildsTheMmdSkeletonInPmxSpace(bool v0)
    {
        var m = Convert(v0).Model;
        Assert.Equal("テスト", m.Name);
        Assert.StartsWith("作者: A, B", m.Comment);
        Assert.Equal(m.Bones.Length, m.Bones.Select(b => b.Name).Distinct().Count());
        Assert.All(m.Bones.Select((b, i) => (b, i)), x => Assert.True(x.b.Parent < x.i));

        // 1 unit = 8 cm; the left side is +X.
        Near(new Vector3(0, 17.5f, 0), Bone(m, "頭").Position);
        Near(new Vector3(1.25f, 15.625f, 0), Bone(m, "左腕").Position);
        Near(new Vector3(1, 1, 0), Bone(m, "左足首").Position);
        // Toes point to -Z.
        Assert.True(Bone(m, "左つま先").Position.Z < -1);

        // T-pose arms are lowered by 35 degrees, thumbs with them.
        var arm = Bone(m, "左ひじ").Position - Bone(m, "左腕").Position;
        Assert.Equal(-35, MathF.Atan2(arm.Y, arm.X) * 180 / MathF.PI, 0.01);
        arm = Bone(m, "右ひじ").Position - Bone(m, "右腕").Position;
        Assert.Equal(-35, MathF.Atan2(arm.Y, -arm.X) * 180 / MathF.PI, 0.01);
        Assert.Equal(-0.25f, Bone(m, "左親指０").Position.Z, 0.001);

        Assert.Equal("腰", ParentName(m, "上半身"));
        Assert.Equal("上半身", ParentName(m, "上半身2"));
        Assert.Equal("下半身", ParentName(m, "左足"));
        Assert.Equal("左腕捩", ParentName(m, "左ひじ"));
        Assert.Equal("頭", ParentName(m, "Hair1"));
        Assert.Equal("Hair1", ParentName(m, "Hair2"));

        var ik = Bone(m, "左足ＩＫ");
        Assert.Equal("左足首", m.Bones[ik.Ik!.Target].Name);
        Assert.Equal(["左ひざ", "左足"], ik.Ik.Links.Select(l => m.Bones[l.Bone].Name));
        Assert.Equal(Bone(m, "左足首").Position, ik.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PosesTheMeshAndSharesVertices(bool v0)
    {
        var m = Convert(v0).Model;
        Assert.Equal(3, m.Vertices.Length);
        Assert.Equal(6, m.Indices.Length);

        // Middle of the upper arm: follows the lowered arm, half of the weight goes to the twist bone.
        var arm = m.Vertices[0];
        Near((Bone(m, "左腕").Position + Bone(m, "左ひじ").Position) / 2, arm.Position);
        Assert.Equal(["左腕", "左腕捩"], new[] { m.Bones[arm.Bone0].Name, m.Bones[arm.Bone1].Name }.Order());
        Assert.Equal(0.5f, arm.Weight0, 0.001);
        Near(new Vector3(0, 0, -1), arm.Normal);

        Near(new Vector3(0, 17.5f, 1.25f), m.Vertices[1].Position);
        Assert.Equal("Hair1", m.Bones[m.Vertices[1].Bone0].Name);
        // Mirrored space: the winding is reversed.
        Assert.Equal([0, 2, 1], m.Indices[..3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpressionsBecomeGroupMorphs(bool v0)
    {
        var m = Convert(v0).Model;
        // まばたき binds only a target that moves nothing, so both are left out.
        Assert.Equal(["あ", "Fcl_MTH_A"], m.Morphs.Select(x => x.Name));
        Assert.Equal(3, m.Morphs[0].Panel);
        Assert.Equal(new PmxGroupMorphOffset(1, 0.5f), m.Morphs[0].GroupOffsets.Single());
        var offset = m.Morphs[1].VertexOffsets.Single();
        Assert.Equal(2, offset.Vertex);
        Near(new Vector3(0, 0.125f, -0.25f), offset.Offset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertsMaterials(bool v0)
    {
        var (m, textures) = Convert(v0);
        // Solid materials are drawn before blended ones, whatever the file's order.
        Assert.Equal(["Skin", "Glass"], m.Materials.Select(x => x.Name));

        var skin = m.Materials[0];
        Assert.Equal(Vector4.One, skin.Diffuse);
        Assert.Equal(0.4f, skin.AlphaCutoff!.Value, 0.001);
        Assert.True(skin.Flags.HasFlag(PmxMaterialFlags.DoubleSided | PmxMaterialFlags.Edge));
        Assert.Equal(0.8f, skin.EdgeSize, 0.001);
        Assert.Equal("00_Skin_01.png", m.Textures[skin.TextureIndex]);
        Assert.Equal(SampleVrm.Image, textures[skin.TextureIndex].Data);
        Assert.Equal(m.Textures, textures.Select(t => t.Path));

        // Toon: white where lit (top row, stored last), shade color / base color at the bottom.
        var toon = textures[skin.ToonIndex].Data;
        Assert.Equal("BM", System.Text.Encoding.ASCII.GetString(toon, 0, 2));
        Assert.Equal([128, 128, 255], toon[54..57]);
        Assert.Equal([255, 255, 255], toon[^3..]);

        var glass = m.Materials[1];
        Assert.Null(glass.AlphaCutoff);
        Assert.Equal(0.5f, glass.Diffuse.W);
        Assert.Equal(-1, glass.ToonIndex);
        Assert.Equal(0, glass.EdgeSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpringBonesBecomeRigidBodies(bool v0)
    {
        var m = Convert(v0).Model;
        var collider = m.RigidBodies.Single(b => b.Name == "J_head_collider");
        Assert.Equal(PmxRigidBodyMode.Static, collider.Mode);
        Near(new Vector3(0, 17.5f, -0.25f), collider.Position);
        Assert.Equal(0.625f, collider.Size.X, 0.001);

        var hair = m.RigidBodies.Where(b => b.Mode != PmxRigidBodyMode.Static).ToArray();
        Assert.Equal(["Hair1", "Hair2"], hair.Take(2).Select(b => b.Name));
        Near(new Vector3(0, 16.875f, 1.25f), hair[0].Position);
        Assert.All(hair, b => Assert.False((b.CollisionMask & (1 << b.Group)) != 0));
        Assert.Equal(0, hair[0].GravityScale);
        if (!v0) Assert.True(hair[1].GravityScale > 0);

        // Hair1 hangs from the head, Hair2 from Hair1.
        Assert.Equal("頭", m.Bones[m.RigidBodies[m.Joints[0].RigidBodyA].Bone].Name);
        Assert.Equal("Hair1", m.RigidBodies[m.Joints[1].RigidBodyA].Name);
        Near(new Vector3(0, 17.5f, 1.25f), m.Joints[0].Position);
        Assert.True(m.Joints[0].SpringAngular.X > m.Joints[1].SpringAngular.X);
    }

    [Fact]
    public void BodiesInsideAColliderDoNotCollide()
    {
        static bool Collides(ConvertedModel c) => c.Model.RigidBodies.Single(b => b.Name == "Hair1").CollisionMask != 0;
        Assert.True(Collides(Convert(false)));
        Assert.False(Collides(Convert(false, root =>
            root["extensions"]!["VRMC_springBone"]!["colliders"]![0]!["shape"]!["sphere"]!["radius"] = 0.2)));
    }

    [Fact]
    public void ConstraintsFollowTheArm()
    {
        var m = Convert(false, root =>
        {
            // Sleeve bones as VRoid makes them: beside the arm, aiming at the elbow, and one copying half its twist.
            var nodes = root["nodes"]!.AsArray();
            int chest = Index(nodes, "J_chest"), sleeve = nodes.Count;
            nodes[chest]!["children"]!.AsArray().Add(sleeve);
            nodes.Add(JsonNode.Parse($$$"""
                { "name": "Sleeve", "translation": [0.1, 0.15, 0], "children": [{{{sleeve + 1}}}],
                  "extensions": { "VRMC_node_constraint": { "constraint": { "aim": { "source": {{{Index(nodes, "J_leftLowerArm")}}}, "aimAxis": "PositiveX" } } } } }
                """));
            nodes.Add(JsonNode.Parse($$$"""
                { "name": "SleeveRoll", "translation": [0.1, 0, 0],
                  "extensions": { "VRMC_node_constraint": { "constraint": { "roll": { "source": {{{Index(nodes, "J_leftUpperArm")}}}, "rollAxis": "X", "weight": 0.5 } } } } }
                """));
            root["skins"]![0]!["joints"]![0] = sleeve + 1;
        }).Model;
        Assert.Equal("左腕", ParentName(m, "Sleeve"));
        var roll = Bone(m, "SleeveRoll");
        Near((Bone(m, "左腕").Position + Bone(m, "左ひじ").Position) / 2, roll.Position);
        Assert.True(roll.Flags.HasFlag(PmxBoneFlags.AppendRotate));
        Assert.Equal("左腕捩", m.Bones[roll.AppendParent].Name);
        Assert.Equal(0.5f, roll.AppendRatio);
    }

    private static int Index(JsonArray nodes, string name) => nodes.TakeWhile(n => (string?)n!["name"] != name).Count();

    [Fact]
    public void SkeletonSurvivesAsPmx()
    {
        var m = Convert(false).Model;
        using var ms = new MemoryStream();
        PmxSkeletonWriter.Write(m, ms);
        ms.Position = 0;
        var read = PmxReader.Read(ms);
        Assert.Equal(m.Name, read.Name);
        Assert.Empty(read.Vertices);
        Assert.Equal(m.Bones.Select(b => (b.Name, b.Position, b.Parent, b.Flags, b.TailBone, b.AppendParent)),
            read.Bones.Select(b => (b.Name, b.Position, b.Parent, b.Flags, b.TailBone, b.AppendParent)));
        Assert.Equal(m.Bones.Where(b => b.Ik is not null).Select(b => b.Ik!.Links.Length), read.Bones.Where(b => b.Ik is not null).Select(b => b.Ik!.Links.Length));
    }

    [Fact]
    public void RejectsBrokenFiles()
    {
        Assert.Contains("leftHand", Assert.Throws<InvalidDataException>(() => Convert(false, root =>
            root["extensions"]!["VRMC_vrm"]!["humanoid"]!["humanBones"]!.AsObject().Remove("leftHand"))).Message);
        Assert.Throws<InvalidDataException>(() => Convert(false, root => root.Remove("extensions")));
        Assert.Throws<InvalidDataException>(() => Convert(false, root => root["meshes"]![0]!["primitives"]![0]!["attributes"]!["POSITION"] = 999));
        Assert.Throws<InvalidDataException>(() => Convert(false, root => root["skins"]![0]!["joints"]![0] = 999));
        Assert.Throws<InvalidDataException>(() => Convert(false, root => root["extensions"]!["VRMC_springBone"]!["springs"]![0]!["joints"]![0]!["node"] = 999));
    }
}
