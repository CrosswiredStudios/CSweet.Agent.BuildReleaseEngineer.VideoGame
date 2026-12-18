using CSweet.Agent.SDK;
using CrosswiredStudios.VideoGame.AgentKit;

namespace CSweet.Agent.BuildReleaseEngineer.VideoGame.Tests;

public sealed class ManifestTests
{
    [Fact]
    public async Task Manifest_IsValidAndMatchesAgent()
    {
        var root = RepositoryRoot();
        var path = Path.Combine(root, "csweet-plugin.json");

        using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        string? Scope(string name) => Assert.Single(document.RootElement.GetProperty("requires").EnumerateArray(),
            item => item.GetProperty("name").GetString() == name).GetProperty("scope").GetString();
        Assert.Equal("organization", Scope("platform.pipeline.software.v1"));
        Assert.Equal("workstream", Scope("compute.provision.v1"));
        Assert.Equal("workstream", Scope("compute.execute.v1"));
        var manifest = await AgentManifestLoader.LoadAsync(path, CancellationToken.None);
        var agent = new SpecialistAgent();

        using var tokenManifest = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var tokenFields = tokenManifest.RootElement.GetProperty("configuration").EnumerateArray()
            .Where(field => field.GetProperty("key").GetString() is
                "maxContextWindowTokens" or "maxOutputTokens");
        Assert.All(tokenFields, field => Assert.False(field.TryGetProperty("maximum", out _)));

        Assert.Equal(agent.AgentId, manifest.Id);
        Assert.Equal(agent.Version, manifest.Version);
        Assert.Contains(agent.PrimaryCapability, manifest.Capabilities);
        Assert.Empty(VideoGameSpecialistConformance.ValidateManifest(
            path, agent.AgentId, agent.DeclaredRoleKey, agent.PrimaryCapability));
        Assert.True(VideoGameSpecialistConformance.StateKeysAreIsolated(
            agent.DeclaredRoleKey, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()));
        Assert.True(File.Exists(Path.Combine(
            root,
            manifest.Runtime.ProjectPath!.Replace('/', Path.DirectorySeparatorChar))));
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
