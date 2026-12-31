namespace MmdKimodo.Core.Pmx;

/// <summary>File that a converted model refers to by <see cref="Path"/> (embedded images, generated toons).</summary>
public sealed record ConvertedTexture(string Path, byte[] Data);

/// <param name="Textures">Same order as <see cref="PmxModel.Textures"/>.</param>
public sealed record ConvertedModel(PmxModel Model, ConvertedTexture[] Textures)
{
    /// <summary>PMX units per meter for formats in meters (1 unit = 8 cm).</summary>
    public const float UnitsPerMeter = 12.5f;
}
