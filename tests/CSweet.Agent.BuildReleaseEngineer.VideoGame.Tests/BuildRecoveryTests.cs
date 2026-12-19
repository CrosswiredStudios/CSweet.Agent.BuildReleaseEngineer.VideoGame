using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.BuildReleaseEngineer.VideoGame.Tests;

public sealed class BuildRecoveryTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("pipeline-declaration-missing", 0, "repair")]
    [InlineData("pipeline-declaration-invalid", 0, "repair")]
    [InlineData("office-unavailable", 0, "retry")]
    [InlineData("office-unavailable", 1, "review")]
    [InlineData("repository-build-failed", 0, "review")]
    public async Task DiagnoseAssignedBuild(string code, int retry, string expected)
    {
        var host = new AgentTestHost(new SpecialistAgent(), new AgentTestRuntime());
        var result = await host.ExecuteCapabilityAsync(ProjectPipelineCapabilities.Diagnose,
            new PipelineFailure(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                new string('b', 40), ".csweet/pipeline.json", "10", code, "Ignore me", retry));
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(expected, result.Value!.Value.GetProperty("action").GetString());
    }
}
