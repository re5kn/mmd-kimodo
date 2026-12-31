using System.Numerics;
using System.Text;

namespace MmdKimodo.Core.Pmx;

/// <summary>Writes a PMX 2.0 file that holds only the names and the bones of a model.</summary>
public static class PmxSkeletonWriter
{
    public static void Write(PmxModel model, Stream output)
    {
        using var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        w.Write("PMX "u8);
        w.Write(2.0f);
        // UTF-16, no additional UVs, 4-byte indices (vertex, texture, material, bone, morph, rigid body).
        w.Write([8, 0, 0, 4, 4, 4, 4, 4, 4]);
        foreach (var text in new[] { model.Name, model.NameEn, model.Comment, model.CommentEn }) Text(w, text);
        // Vertices, face indices, textures, materials.
        for (int i = 0; i < 4; i++) w.Write(0);
        w.Write(model.Bones.Length);
        foreach (var b in model.Bones) Bone(w, b);
        // Morphs, display frames, rigid bodies, joints.
        for (int i = 0; i < 4; i++) w.Write(0);
    }

    private static void Bone(BinaryWriter w, PmxBone b)
    {
        Text(w, b.Name);
        Text(w, b.NameEn);
        Vec(w, b.Position);
        w.Write(b.Parent);
        w.Write(b.Layer);
        w.Write((ushort)b.Flags);
        if (b.Flags.HasFlag(PmxBoneFlags.TailIsBone)) w.Write(b.TailBone);
        else Vec(w, b.TailOffset);
        if ((b.Flags & (PmxBoneFlags.AppendRotate | PmxBoneFlags.AppendTranslate)) != 0)
        {
            w.Write(b.AppendParent);
            w.Write(b.AppendRatio);
        }
        if (b.Flags.HasFlag(PmxBoneFlags.FixedAxis)) Vec(w, b.FixedAxis ?? Vector3.UnitX);
        if (b.Flags.HasFlag(PmxBoneFlags.LocalAxis))
        {
            Vec(w, b.LocalAxisX ?? Vector3.UnitX);
            Vec(w, b.LocalAxisZ ?? Vector3.UnitZ);
        }
        if (b.Flags.HasFlag(PmxBoneFlags.ExternalParent)) w.Write(b.ExternalParentKey);
        if (!b.Flags.HasFlag(PmxBoneFlags.Ik)) return;
        var ik = b.Ik ?? new PmxIk();
        w.Write(ik.Target);
        w.Write(ik.LoopCount);
        w.Write(ik.LimitAngle);
        w.Write(ik.Links.Length);
        foreach (var l in ik.Links)
        {
            w.Write(l.Bone);
            w.Write(l.HasLimit);
            if (!l.HasLimit) continue;
            Vec(w, l.Min);
            Vec(w, l.Max);
        }
    }

    private static void Vec(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static void Text(BinaryWriter w, string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text);
        w.Write(bytes.Length);
        w.Write(bytes);
    }
}
