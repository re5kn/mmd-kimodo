using MmdKimodo.Api.Dtos;
using MmdKimodo.Core.Gltf;
using MmdKimodo.Core.Pmx;
using MmdKimodo.Core.Vrm;

namespace MmdKimodo.Api.Services;

/// <summary>Loads an uploaded model file of any supported format as a PMX model for the viewer.</summary>
public static class ModelLoader
{
    public static bool IsPmx(string path) => path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase);

    public static bool IsVrm(string path) => path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase);

    /// <summary>GLB files are props, not characters.</summary>
    public static bool IsGlb(string path) => path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase);

    public static bool IsCharacterFile(string path) => IsPmx(path) || IsVrm(path);

    public static bool IsModelFile(string path) => IsCharacterFile(path) || IsGlb(path);

    public static ModelDto Load(UploadStore store, UploadStore.Upload upload, string path, string[] candidates)
    {
        var file = store.GetFilePath(upload, path)!;
        if (IsPmx(path))
        {
            return DtoMapper.ToDto(PmxReader.Read(file), upload.Id, path, candidates,
                tex => store.ResolveTexture(upload, path, tex) is { } rel ? FileUrl(upload, rel) : null);
        }

        // Embedded images become files next to the model, served like PMX textures.
        var (model, textures) = IsGlb(path)
            ? GlbConverter.Convert(File.ReadAllBytes(file), Path.GetFileNameWithoutExtension(path))
            : VrmConverter.Convert(VrmReader.Read(file));
        var folder = path + ".textures/";
        foreach (var t in textures) store.AddFile(upload, folder + t.Path, t.Data);
        return DtoMapper.ToDto(model, upload.Id, path, candidates, tex => FileUrl(upload, folder + tex));
    }

    /// <summary>
    /// The model as PMX data for Kimodo. Kimodo fits motions to the bones only, so a
    /// converted model is sent without its mesh.
    /// </summary>
    public static Stream OpenAsPmx(string file)
    {
        if (!IsVrm(file)) return File.OpenRead(file);
        var stream = new MemoryStream();
        PmxSkeletonWriter.Write(VrmConverter.Convert(VrmReader.Read(file)).Model, stream);
        stream.Position = 0;
        return stream;
    }

    private static string FileUrl(UploadStore.Upload upload, string relativePath)
        => $"/api/uploads/{upload.Id}/files/{string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString))}";
}
