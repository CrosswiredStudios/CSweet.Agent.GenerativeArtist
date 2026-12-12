using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using System.Text.Json;

namespace CSweet.Agent.GenerativeArtist;

public sealed partial class GenerativeArtistAgent
{
    private async Task<AgentWorkResult> RunAsync(AgentCapabilityRequest work, AgentRuntimeContext ctx, CancellationToken ct)
    {
        var a = work.Arguments.Deserialize<WorkExecutionAssignment>(Web);
        if (a is null || a.WorkstreamId == Guid.Empty || a.ItemId is null || a.StageExecutionId == Guid.Empty ||
            a.AttemptId == Guid.Empty || a.OrganizationId.ToString() != ctx.BusinessId ||
            a.AgentInstallationId is { } installation && installation.ToString() != ctx.InstallationId ||
            ctx.Identity?.EmployeeId is { } actor && a.OrganizationUserId.ToString() != actor ||
            a.Deadline <= DateTimeOffset.UtcNow)
            return AgentWorkResult.Failure("The media assignment is missing, expired or belongs to another worker.");
        var success = a.PermittedOutcomes.FirstOrDefault(x => x is "completed" or "delivered" or "media-delivered");
        if (success is null) return Block("This assignment needs a workflow accepting a media delivery.");
        var key = $"generative-art.assignment:{a.StageExecutionId:N}:{a.AssignmentRevision}:{a.AttemptId:N}";
        var job = (await Jobs(ctx, new() { IdempotencyKey = key }, ct)).SingleOrDefault();
        if (job == null)
        {
            var brief = $"{a.Instructions}\n{a.Item}";
            var source = a.Evidence.Where(e => e.Kind == "media-asset" && e.ContentType?.StartsWith("image/") == true)
                .Select(e => Guid.TryParse(e.Value, out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).Distinct().ToArray();
            var choice = await InterpretAsync(ctx, brief, Array.Empty<string>(), source.Length > 0, false, ct);
            if (choice.Action is "clarify" or "reply") return Block(choice.Reply!);
            var edit = choice.Action is "edit" or "animate";
            if (edit && source.Length != 1) return Block("Provide a single source image with the task.");
            var result = await CreateAsync(work, BuildRequest(choice, brief, a.WorkstreamId, a.ItemId, edit ? source : null),
                ctx, ct, new(AssignmentWorkId: work.WorkId), key, new(choice.Prompt!, choice.NegativePrompt));
            if (!result.Succeeded) return Block(result.Error ?? "Generation could not start.");
            return AgentWorkResult.WaitForMedia(result.Value!.Value.Deserialize<CreateArtResponse>(Web)!.JobId);
        }
        if (job.Origin?.AssignmentWorkId != work.WorkId || job.WorkItemId != a.ItemId || job.WorkstreamId != a.WorkstreamId)
            return Block("The retained job does not match this assignment.");
        if (job.Status is "Running" or "Queued") return AgentWorkResult.WaitForMedia(job.Id);
        if (!Success(job)) return Block(Summary(job));
        return AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
            WorkExecutionDispositions.Completed, success, Summary(job),
            JsonSerializer.SerializeToElement(new { job.Id, job.Assets, provenance = Provenance(job.OperationTypeKey, job.ProviderInstallationId) }, Web),
            job.Assets.Select(x => new WorkExecutionEvidence("media-asset", x.FileName, x.Id.ToString(), x.ContentType)).ToArray(), []));

        AgentWorkResult Block(string message) => AgentWorkResult.Success(new WorkExecutionOutcomeV1(
            a.StageExecutionId, a.AttemptId, WorkExecutionDispositions.Blocked, "blocked", message,
            JsonSerializer.SerializeToElement(new { }), [], [WorkExecutionDiagnostics.DecisionRequired]));
    }
}
