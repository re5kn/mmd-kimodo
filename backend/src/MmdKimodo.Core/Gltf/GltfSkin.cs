using System.Numerics;
using System.Text.Json;

namespace MmdKimodo.Core.Gltf;

/// <summary>Reads the skins (joints and vertex weights) of a glTF file.</summary>
internal static class GltfSkin
{
    /// <summary>Joint indices and weights (4 per vertex) of each JOINTS_n / WEIGHTS_n pair.</summary>
    public static IEnumerable<(int[] Joints, float[] Weights)> ReadWeights(GlbDocument gltf, JsonElement primitive)
    {
        var attributes = primitive.Prop("attributes");
        for (int set = 0; attributes.Int($"JOINTS_{set}") is >= 0 and var ja && attributes.Int($"WEIGHTS_{set}") is >= 0 and var wa; set++)
            yield return (gltf.ReadInts(ja, 4), gltf.ReadFloats(wa, 4));
    }

    /// <summary>The nodes of a skin's joints, and the matrix each applies to its vertices in the pose <paramref name="world"/>.</summary>
    public static (int[] Nodes, Matrix4x4[] Matrices) ReadJoints(GlbDocument gltf, int index, Matrix4x4[] world)
    {
        var skin = gltf.Root.Items("skins")[index];
        var joints = skin.Items("joints").Select(j => j.GetInt32()).ToArray();
        var inverse = skin.Int("inverseBindMatrices") is >= 0 and var ib ? gltf.ReadFloats(ib, 16) : null;
        return (joints, joints.Select((j, k) => (inverse is null ? Matrix4x4.Identity : MatrixAt(inverse, k)) * world[j]).ToArray());
    }

    private static Matrix4x4 MatrixAt(float[] a, int i)
    {
        var m = a.AsSpan(i * 16, 16);
        return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    }
}
