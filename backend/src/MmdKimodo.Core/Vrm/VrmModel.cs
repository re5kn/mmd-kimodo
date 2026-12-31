using System.Numerics;
using MmdKimodo.Core.Gltf;

namespace MmdKimodo.Core.Vrm;

/// <summary>
/// The VRM specific part of a .vrm file in one shape for 0.x and 1.0:
/// names, colors and parameters follow VRM 1.0. Node indices, texture
/// indices and material indices refer to <see cref="Gltf"/>.
/// </summary>
public sealed class VrmModel
{
    public required GlbDocument Gltf { get; init; }
    /// <summary>VRM 0.x: the model faces -Z in glTF space (1.0: +Z).</summary>
    public required bool IsV0 { get; init; }
    public required string Name { get; init; }
    /// <summary>Author and license, for display.</summary>
    public required string Comment { get; init; }
    /// <summary>VRM 1.0 humanoid bone name -> node.</summary>
    public required IReadOnlyDictionary<string, int> Humanoid { get; init; }
    public required VrmMaterial[] Materials { get; init; }
    public required VrmExpression[] Expressions { get; init; }
    public required VrmCollider[] Colliders { get; init; }
    public required VrmSpringJoint[] SpringJoints { get; init; }
    public required VrmConstraint[] Constraints { get; init; }
    /// <summary>Nodes whose mesh is only for the first person view.</summary>
    public required IReadOnlySet<int> FirstPersonOnlyNodes { get; init; }
}

public enum VrmAlphaMode { Opaque, Mask, Blend }

/// <summary>MToon (or plain glTF) material. Colors are sRGB 0..1, as PMX stores them.</summary>
public sealed class VrmMaterial
{
    public required string Name { get; init; }
    public Vector4 Color { get; init; } = Vector4.One;
    public int Texture { get; init; } = -1;
    /// <summary>UV offset (xy) and scale (zw) of the textures.</summary>
    public Vector4 UvTransform { get; init; } = new(0, 0, 1, 1);
    /// <summary>Color of the shadow side, or null when the material is unlit.</summary>
    public Vector3? ShadeColor { get; init; }
    public float ShadingToony { get; init; } = 0.9f;
    public float ShadingShift { get; init; }
    /// <summary>Added by view-space normal, like a sphere map but in linear light.</summary>
    public int MatcapTexture { get; init; } = -1;
    public VrmAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    public int RenderQueue { get; init; }
    /// <summary>Outline width in meters (0: none).</summary>
    public float OutlineWidth { get; init; }
    public Vector3 OutlineColor { get; init; }
}

/// <summary>Expression (blend shape group). Preset names follow VRM 1.0.</summary>
public sealed record VrmExpression(string Name, bool IsPreset, VrmMorphBind[] Binds);

/// <summary>Morph target of the mesh on a node, with its weight (0..1).</summary>
public readonly record struct VrmMorphBind(int Node, int Target, float Weight);

/// <summary>Sphere (Tail == Offset) or capsule fixed to a node, in the node's local space (meters).</summary>
public sealed record VrmCollider(int Node, Vector3 Offset, Vector3 Tail, float Radius);

public enum VrmConstraintKind
{
    /// <summary>Copies the source's rotation around one axis.</summary>
    Roll,
    /// <summary>Points at the source.</summary>
    Aim,
    /// <summary>Copies the source's rotation.</summary>
    Rotation,
}

/// <summary>VRM 1.0 node constraint: <paramref name="Node"/> turns depending on <paramref name="Source"/>.</summary>
public sealed record VrmConstraint(int Node, int Source, VrmConstraintKind Kind, float Weight);

/// <summary>One swinging bone: the node rotates so that its child (or a virtual tail, when -1) swings.</summary>
public sealed record VrmSpringJoint(int Node, int Child, float Stiffness, float GravityPower, float Drag, float HitRadius, bool Collides);
