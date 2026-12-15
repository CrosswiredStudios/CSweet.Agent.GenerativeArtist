using CSweet.Agent.SDK;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public sealed class ManifestTests
{
    [Fact]
    public async Task Manifest_IsValidAndMatchesAgent()
    {
        var root = RepositoryRoot();
        var path = Path.Combine(root, "csweet-plugin.json");

        var manifest = await AgentManifestLoader.LoadAsync(path, CancellationToken.None);
        var agent = new GenerativeArtistAgent();

        Assert.Equal("com.csweet.generative-artist",manifest.Id);
        Assert.Equal("CSweet.Agent.GenerativeArtist.ComfyUI",typeof(GenerativeArtistAgent).Assembly.GetName().Name);
        Assert.Equal("src/CSweet.Agent.GenerativeArtist.ComfyUI/CSweet.Agent.GenerativeArtist.ComfyUI.csproj",manifest.Runtime.ProjectPath);
        Assert.Equal(agent.AgentId, manifest.Id);
        Assert.Equal(agent.Version, manifest.Version);
        Assert.Contains(GenerativeArtistAgent.CreateCapability, manifest.Capabilities);
        Assert.Contains(GenerativeArtistAgent.StoryboardCapability, manifest.Capabilities);
        Assert.True(File.Exists(Path.Combine(
            root,
            manifest.Runtime.ProjectPath!.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public async Task Manifest_DeclaresArtistFamily_AndMediaGrants()
    {
        var manifest = await AgentManifestLoader.LoadAsync(Path.Combine(RepositoryRoot(), "csweet-plugin.json"), CancellationToken.None);

        Assert.Equal(["artist"], manifest.RolePolicy!.DeclaredRoleKeys);
        Assert.False(manifest.RolePolicy.RequiresProject);
        Assert.Contains("work.execution.run", manifest.Capabilities);
        Assert.Contains(manifest.Requires, x => x.Name == CommunicationCapabilities.MessageSend);
        Assert.True(RoleTaxonomy.SatisfiesRole(manifest.RolePolicy.DeclaredRoleKeys, "game-artist"));
        Assert.Contains(GenerativeArtistAgent.ResultCapability, manifest.Capabilities);
        foreach (var grant in new[]
                 {
                     PlatformCapabilities.MediaProviderCatalogRead, PlatformCapabilities.MediaJobRequest,
                     PlatformCapabilities.MediaJobRead, PlatformCapabilities.MediaJobCancel, PlatformCapabilities.MediaAssetReference
                 })
            Assert.Contains(manifest.Requires, x => x.Name == grant);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               (!File.Exists(Path.Combine(directory.FullName, "csweet-plugin.json")) ||
                !Directory.Exists(Path.Combine(directory.FullName, "src"))))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
