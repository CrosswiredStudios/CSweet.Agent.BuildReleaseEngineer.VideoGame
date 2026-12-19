using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.BuildReleaseEngineer.VideoGame;

public sealed partial class SpecialistAgent
{
    protected override Task<AgentWorkResult> ExecuteCapabilityCoreAsync(AgentCapabilityRequest request,
        AgentRuntimeContext context, CancellationToken token)
    {
        if (request.Capability != ProjectPipelineCapabilities.Diagnose)
            return base.ExecuteCapabilityCoreAsync(request, context, token);
        token.ThrowIfCancellationRequested();
        var failure = DeserializePayload<PipelineFailure>(request.Arguments);
        var action = failure switch
        {
            { Retry: 0, FailureCode: "assignment-lease-expired" or "office-unavailable" or
                "build-final-report-missing" or "runtime-assignment-lease-expired" } => PipelineRecovery.Retry,
            { FailureCode: "pipeline-declaration-missing" or "pipeline-declaration-invalid",
                RecipeKey.Length: > 0 } => PipelineRecovery.Repair,
            { FailureCode: "compilation-failed" or "tests-failed" or "build-command-failed" or "repository-output-failed" } => PipelineRecovery.Repair,
            _ => PipelineRecovery.Review
        };
        return Task.FromResult(AgentWorkResult.Success(new PipelineRecovery(action)));
    }

    public override async Task HandleEventAsync(AgentEventEnvelope message, AgentRuntimeContext context, CancellationToken token)
    {
        if (message.EventType == CSweet.WorkManagement.Contracts.ProjectPipelineCapabilities.Changed)
        {
            var selection = Settings.GetGuid("llmProviderId") is Guid provider &&
                Settings.GetString("llmModel") is { Length: > 0 } model ? new AgentLlmSelection(provider, model) : null;
            await context.Platform.Pipelines.ReviewSoftwareAsync(message, context, selection, token);
            return;
        }
        await base.HandleEventAsync(message, context, token);
    }

    protected override async Task<AgentWorkResult> ExecuteDeliveryScopeAsync(WorkExecutionAssignment assignment,
        AgentRuntimeContext context, CancellationToken ct)
    {
        try
        {
            if (assignment.Scope != WorkExecutionScopes.Release || assignment.StageKey != "build-readiness" ||
                assignment.DeliveryPlanId is not { } planId || assignment.Candidate is not { } candidate || candidate.Repositories.Count == 0)
                throw new InvalidOperationException("Build readiness requires the exact assigned release and complete repository candidate.");
            var plan = (await context.Platform.Work.ReadDeliveryPlansAsync(new(assignment.WorkstreamId, planId), ct)).Single();
            var execution = plan.Executions.Single(x => x.Id == assignment.ExecutionId);
            if (plan.Status != "Active" || plan.ScopeRevision != assignment.ScopeRevision || execution.Candidate?.Digest != candidate.Digest ||
                execution.Stages.Last().AgentInstallationId.ToString() != context.InstallationId)
                throw new UnauthorizedAccessException("The build assignment or candidate changed.");
            if (plan.Branches.Any(x => x.Scope == WorkExecutionScopes.Release && x.ReadinessMode == "repository-build"))
                return await DeliveryBuildReadiness.ExecuteAsync(assignment, context, ct);
            var builds = new List<DeliveryBuildV2>();
            foreach (var repository in candidate.Repositories)
            {
                var specification = plan.Branches.Single(x => x.Scope == WorkExecutionScopes.Release && x.RepositoryId == repository.RepositoryId).Build
                    ?? throw new InvalidOperationException("Ask the architect to configure the certified build recipe and packaging target.");
                var pipeline = await context.Platform.Pipelines.ReadAsync(plan.WorkstreamId, ct);
                if (pipeline.Definitions.Count == 0 && candidate.Repositories.Count == 1)
                    await context.Platform.Pipelines.ProposeAsync(new(plan.WorkstreamId, repository.RepositoryId, specification,
                        specification.TargetKey.Contains("web", StringComparison.OrdinalIgnoreCase) ? "dist" : null, 0), ct);
                builds.Add(await context.Platform.RequestBuildAsync(new(plan.WorkstreamId, null, specification.ToolchainDefinitionId,
                    specification.ProviderInstallationId, repository.RepositoryId, repository.CandidateCommitSha, specification.RecipeKey,
                    specification.TargetKey, specification.Configuration, 3, $"release-build:{execution.Id:N}:{repository.RepositoryId:N}:{candidate.Digest}"), ct));
            }
            if (builds.Any(x => x.Status is "Queued" or "Claimed" or "Running"))
                return AgentWorkResult.Success(new WorkExecutionOutcomeV1(assignment.StageExecutionId, assignment.AttemptId,
                    WorkExecutionDispositions.Completed, "awaiting-build", "Certified candidate builds are pending; completion events wake delivery recovery.",
                    JsonSerializer.SerializeToElement(new WorkDeliveryBuildPending(candidate.Digest, builds.Select(x => x.Id).ToArray()), new JsonSerializerOptions(JsonSerializerDefaults.Web)), [], []));
            if (builds.Any(x => x.Status != "Succeeded" || x.SourceRevision != candidate.Repositories.Single(r => r.RepositoryId == x.RepositoryId).CandidateCommitSha ||
                x.Outputs.Count == 0 || x.Provenance?.SourceRevision != x.SourceRevision))
                throw new InvalidOperationException("One or more release repositories lack successful candidate-bound packaging and provenance.");
            var scope = plan.Scopes.Single(x => x.Scope == WorkExecutionScopes.Release);
            var summary = "Certified provider builds produced exact-candidate packaging and provenance for every participating repository. Full release regression and technical acceptance must follow.";
            return DeliveryScopeReview.Outcome(assignment, new(candidate.Digest, true, summary,
                scope.Planning.AcceptanceCriteria.Select(c => new WorkDeliveryCriterionResult(c, true,
                    "Build readiness evidence only: " + string.Join("; ", builds.Select(b => $"{b.RepositoryId:D}: build {b.Id:D}, commit {b.SourceRevision}, manifest {b.Provenance!.NormalizedOutputManifestHash}")))).ToArray(), [])
                { BuildIds = builds.Select(x => x.Id).ToArray() });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        { return AgentWorkResult.Success(new WorkExecutionOutcomeV1(assignment.StageExecutionId, assignment.AttemptId,
            WorkExecutionDispositions.Blocked, "blocked", error.Message, JsonSerializer.SerializeToElement(new { }), [], [error.Message])); }
    }
}
