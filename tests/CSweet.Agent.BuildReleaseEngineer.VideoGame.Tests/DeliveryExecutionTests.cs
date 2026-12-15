using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.BuildReleaseEngineer.VideoGame.Tests;

public sealed class DeliveryExecutionTests
{
    [Theory, Trait("Category", "AgentHarness")]
    [InlineData("custom", true)]
    [InlineData("native", true)]
    [InlineData("wrong-provider", false)]
    [InlineData("unknown", false)]
    [InlineData("missing", false)]
    [InlineData("paused", false)]
    public async Task PlanningAssessmentProposesOnceAcrossRestart(string scenario, bool expected)
    {
        var config = JsonSerializer.SerializeToElement(new { mode = "release" });
        var definition = Guid.NewGuid();
        var provider = Guid.NewGuid();
        var target = scenario == "native" ? "desktop" : "web";
        var root = scenario == "native" ? null : "public";
        var request = new AssessProjectPipeline(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        {
            BuildTerms = ["vite", "phaser"],
            Selection = scenario == "unknown" ? null : new(new(definition,
                scenario == "wrong-provider" ? Guid.NewGuid() : provider, "team.recipe.v1", target, config), root)
        };
        var adapter = new EligibleToolchainAdapter(new(definition, "custom", 1, "Custom", "custom", "1", "digest",
            [new("team.recipe.v1", ["build"], [target], config, [], [])], config, config, [],
            root == null ? [] : ["web-static"], DateTimeOffset.UtcNow),
            new(definition, provider, Guid.NewGuid(), target, "image", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), true));
        var proposals = new List<PipelineDefinition>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read, (read, _) =>
                Task.FromResult(new ProjectPipelineSnapshot(read.WorkstreamId, proposals, [], null, null, null, 0)
                { Readiness = new(request.RepositoryId, scenario == "paused" ? "Paused" : "Assessing", "", null, request.AssessmentId) }))
            .RegisterCapability<ReadToolchainCatalogV2Request, IReadOnlyList<EligibleToolchainAdapter>>(
                DeliveryEvidenceCapabilityNames.ToolchainCatalogReadV2, (_, _) =>
                    Task.FromResult<IReadOnlyList<EligibleToolchainAdapter>>(scenario == "missing" ? [] : [adapter]))
            .RegisterCapability<ProposeProjectPipeline, PipelineDefinition>(ProjectPipelineCapabilities.Propose, (p, _) =>
            {
                Assert.Equal(request.AssessmentId, p.AssessmentId);
                Assert.Equal(request.RepositoryId, p.RepositoryId);
                Assert.Equal(root, p.WebRoot);
                Assert.Equal("team.recipe.v1", p.Build.RecipeKey);
                Assert.Equal(target, p.Build.TargetKey);
                Assert.True(JsonElement.DeepEquals(config, p.Build.Configuration));
                proposals.Add(new(p.RepositoryId, 1, "Proposed", p.Build, p.WebRoot));
                return Task.FromResult(proposals.Single());
            });
        for (var i = 0; i < 2; i++)
        {
            var host = new CSweet.Agent.Testing.AgentTestHost(new SpecialistAgent(), runtime);
            var result = await host.ExecuteCapabilityAsync(ProjectPipelineCapabilities.Assess, request);
            Assert.True(result.Succeeded, result.Error);
        }
        Assert.Equal(expected ? 1 : 0, proposals.Count);
    }

    [Theory, Trait("Category", "AgentHarness")]
    [InlineData(false)]
    [InlineData(false, 1)]
    [InlineData(true)]
    public async Task ReleaseBuildUsesEveryExactRepositoryAndReturnsDurablePendingIdentities(bool stale, int repositories = 2)
    {
        var installation = Guid.NewGuid(); var employee = Guid.NewGuid(); var planId = Guid.NewGuid(); var executionId = Guid.NewGuid(); var project = Guid.NewGuid(); var board = Guid.NewGuid();
        var candidate = new WorkDeliveryCandidate(new string('a', 64), 1,
            Enumerable.Range(0, repositories).Select(x => new WorkDeliveryRepositoryCandidate(Guid.NewGuid(), "release", "main", new string('b', 40), new string('c', 40), new string((char)('d' + x), 40))).ToArray(), []);
        var stage = JsonSerializer.Deserialize<WorkStageExecutionResponse>("{}")! with { AgentInstallationId = installation, StageKey = "build-readiness" };
        var execution = JsonSerializer.Deserialize<WorkDeliveryExecutionResponse>("{}")! with { Id = executionId, Scope = "Release", Candidate = candidate, Stages = [stage] };
        var specification = new WorkDeliveryBuildSpecification(Guid.NewGuid(), Guid.NewGuid(), "package", "desktop", JsonSerializer.SerializeToElement(new { }));
        var plan = JsonSerializer.Deserialize<WorkDeliveryPlanResponse>("{}")! with { Id = planId, WorkstreamId = project, Status = "Active", ScopeRevision = stale ? 2 : 1,
            Executions = [execution], Branches = candidate.Repositories.Select(x => new WorkDeliveryBranchBinding(x.RepositoryId, "Release", null, "release", "main") { Build = specification }).ToArray() };
        var requests = new List<RequestBuildV2Request>();
        var proposals = new List<ProposeProjectPipeline>();
        var runtime = new AgentTestRuntime()
            .RegisterCapability<ReadWorkDeliveryPlansRequest, IReadOnlyList<WorkDeliveryPlanResponse>>(WorkDeliveryCapabilities.Read, (request, _) => Task.FromResult<IReadOnlyList<WorkDeliveryPlanResponse>>([plan]))
            .RegisterCapability<ReadProjectPipeline, ProjectPipelineSnapshot>(ProjectPipelineCapabilities.Read,
                (r, _) => Task.FromResult(new ProjectPipelineSnapshot(r.WorkstreamId, [], [], null, null, null, 0)))
            .RegisterCapability<ProposeProjectPipeline, PipelineDefinition>(ProjectPipelineCapabilities.Propose,
                (r, _) =>
                {
                    proposals.Add(r);
                    return Task.FromResult(new PipelineDefinition(r.RepositoryId, 1, "Proposed", r.Build, r.WebRoot));
                })
            .RegisterCapability<RequestBuildV2Request, DeliveryBuildV2>(PlatformCapabilities.BuildRequest, (request, _) =>
            {
                requests.Add(request);
                return Task.FromResult(JsonSerializer.Deserialize<DeliveryBuildV2>("{}")! with { Id = Guid.NewGuid(), RepositoryId = request.RepositoryId,
                    SourceRevision = request.SourceRevision, Configuration = request.Configuration, Outputs = [], Status = "Queued" });
            });
        var assignment = new WorkExecutionAssignment(executionId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), project, board, null,
            "Release", planId, 1, null, null, 1, "Release", null, "build-readiness", 0, 1, DateTimeOffset.UtcNow.AddHours(1), "Build candidate", JsonSerializer.SerializeToElement(new { }),
            JsonSerializer.SerializeToElement(new { }), [], [], candidate) { OrganizationUserId = employee, AgentInstallationId = installation, PlanningRevision = 1,
                PermittedOutcomes = ["approved", "changes_requested", "awaiting-build"] };
        var host = new CSweet.Agent.Testing.AgentTestHost(new SpecialistAgent(), runtime,
            businessId: assignment.OrganizationId.ToString(), installationId: installation.ToString());
        var result = await host.ExecuteCapabilityAsync(WorkManagementCapabilityNames.ExecutionRun, assignment);
        if (!stale && repositories == 1)
        {
            var proposal = Assert.Single(proposals);
            Assert.Equal(project, proposal.WorkstreamId);
            Assert.Equal(candidate.Repositories.Single().RepositoryId, proposal.RepositoryId);
            Assert.Equal(specification.ToolchainDefinitionId, proposal.Build.ToolchainDefinitionId);
            Assert.Equal(0, proposal.ExpectedRevision);
        }
        else Assert.Empty(proposals);
        Assert.True(result.Succeeded, result.Error);
        var outcome = result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(outcome.Disposition == (stale ? "Blocked" : "Completed"), outcome.Summary);
        Assert.Equal(stale ? 0 : repositories, requests.Count);
        if (stale) return;
        Assert.Equal("awaiting-build", outcome.OutcomeCode);
        var pending = outcome.Output.Deserialize<WorkDeliveryBuildPending>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(candidate.Digest, pending.CandidateDigest); Assert.Equal(repositories, pending.BuildIds.Count);
        foreach (var request in requests)
        {
            Assert.Equal(candidate.Repositories.Single(x => x.RepositoryId == request.RepositoryId).CandidateCommitSha, request.SourceRevision);
            Assert.Equal(specification.ProviderInstallationId, request.ProviderInstallationId);
            Assert.StartsWith($"release-build:{executionId:N}:", request.IdempotencyKey);
        }
    }
}
