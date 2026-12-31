using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MmdKimodo.Api.Services;

namespace MmdKimodo.Tests;

public class UploadStoreTests
{
    [Theory]
    [InlineData("a/b/c.png", "a/b/c.png")]
    [InlineData("a\\b\\c.png", "a/b/c.png")]
    [InlineData("./a//b/../c.png", "a/c.png")]
    [InlineData("../x.png", null)]
    [InlineData("a/../../x.png", null)]
    [InlineData("C:/x.png", null)]
    [InlineData("", null)]
    public void SanitizesPaths(string input, string? expected)
    {
        Assert.Equal(expected, UploadStore.SanitizeRelativePath(input));
    }

    [Fact]
    public void ListsCharactersBeforeProps()
    {
        var upload = new UploadStore.Upload { Id = "x", Dir = "x" };
        foreach (var f in new[] { "cup.GLB", "readme.txt", "model/b.pmx", "model/a.vrm" }) upload.Files[f.ToLowerInvariant()] = f;
        Assert.Equal(["model/a.vrm", "model/b.pmx", "cup.GLB"], upload.ModelCandidates);
    }

    [Fact]
    public async Task KeepsTheUploadsInUse()
    {
        var root = Directory.CreateTempSubdirectory("mmd-kimodo-test").FullName;
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Root"] = root, ["Storage:MaxUploads"] = "2",
            }).Build();
            var store = new UploadStore(config, NullLogger<UploadStore>.Instance);
            Task<UploadStore.Upload> Add(params string[] inUse)
                => store.CreateAsync([("a.pmx", new FormFile(new MemoryStream([1]), 0, 1, "files", "a.pmx"))], inUse, CancellationToken.None);

            var main = await Add();
            var unused = await Add(main.Id);
            var props = new List<string>();
            for (int i = 0; i < 10; i++) props.Add((await Add([main.Id, .. props])).Id);

            Assert.Null(store.Get(unused.Id));
            Assert.False(Directory.Exists(unused.Dir));
            Assert.All([main.Id, .. props], id => Assert.NotNull(store.GetFilePath(store.Get(id)!, "a.pmx")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
