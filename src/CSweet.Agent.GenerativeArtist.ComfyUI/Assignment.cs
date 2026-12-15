using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using System.Text.Json;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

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
            var source = a.Evidence.Where(e => e.Kind == "media-asset" && (e.ContentType?.StartsWith("image/") == true || e.ContentType?.StartsWith("video/") == true))
                .Select(e => Guid.TryParse(e.Value, out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).Distinct().ToArray();
            var choice = await InterpretAsync(ctx, brief, Array.Empty<string>(), source.Length > 0, false, ct);
            if (choice.Action is "clarify" or "reply") return Block(choice.Reply!);
            if (choice.Action == "review")
            {
                if (source.Length is 0 or > 4) return Block("Provide one to four media files as evidence for review.");
                try
                {
                    List<MediaAssetReference> grants = [];
                    foreach (var id in source)
                    {
                        var grant = await ctx.Platform.ReferenceMediaAssetAsync(new(id,a.WorkstreamId,"media.visual-review.v1"),ct);
                        if (grant.AssetId != id) return Block("The retained asset could not be verified.");
                        grants.Add(grant);
                    }
                    var inspection = await InspectEvidenceAsync(ctx,a.WorkstreamId,null,brief,grants,ct);
                    return AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId,a.AttemptId,
                        WorkExecutionDispositions.Completed,success,"AI visual review. " + inspection.Findings,
                        JsonSerializer.SerializeToElement(new { inspection.Findings, sourceAssetIds=source },Web),
                        grants.Select(g=>new WorkExecutionEvidence("media-asset","Reviewed media",g.AssetId.ToString(),g.ContentType)).ToArray(),[]));
                }
                catch (Exception e) when (e is AgentModelJsonException or PlatformCapabilityException or InvalidOperationException)
                {
                    return Block("Check access to the source files, their size and the configured vision model.");
                }
            }
            if (choice.Action == "image" && CreativeProfiles.Apply(Settings.GetString("creativeProfiles"),a.WorkstreamId,brief,null).References.Length>0)
                choice=choice with { Action="edit", Technique="reference" };
            var edit = choice.Action is "edit" or "animate" or "finish";
            if (edit && source.Length == 0) return Block("Provide source media with the task.");
            var video = a.Evidence.Any(e => e.Kind == "media-asset" && e.ContentType?.StartsWith("video/") == true);
            var result = await CreateAsync(work, BuildRequest(choice, brief, a.WorkstreamId, a.ItemId, edit ? source : null, video),
                ctx, ct, new(AssignmentWorkId: work.WorkId), key, new(choice.Prompt!, choice.NegativePrompt),
                FollowRequested(choice,brief,video));
            if (!result.Succeeded) return Block(result.Error ?? "Generation could not start.");
            return AgentWorkResult.WaitForMedia(result.Value!.Value.Deserialize<CreateArtResponse>(Web)!.JobId);
        }
        if (job.Origin?.AssignmentWorkId != work.WorkId || job.WorkItemId != a.ItemId || job.WorkstreamId != a.WorkstreamId)
            return Block("The retained job does not match this assignment.");
        if (job.Status is "Running" or "Queued") return AgentWorkResult.WaitForMedia(job.Id);
        if (!Success(job)) return Block(Summary(job));
        var summary = Summary(job);
        if (Settings.GetBoolean("reviewOutputs") || a.Instructions?.Contains("production quality",StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                var review = await InspectAsync(ctx,job,a.Instructions ?? "",ct);
                summary += "\nVisual review. " + review.Findings;
            }
            catch (Exception e) when (e is AgentModelJsonException or PlatformCapabilityException or InvalidOperationException)
            {
                return Block("The exported files were retained. Enable an authorized vision model to complete visual review.");
            }
        }
        return AgentWorkResult.Success(new WorkExecutionOutcomeV1(a.StageExecutionId, a.AttemptId,
            WorkExecutionDispositions.Completed, success, summary,
            JsonSerializer.SerializeToElement(new { job.Id, job.Assets, provenance = Provenance(job.OperationTypeKey, job.ProviderInstallationId) }, Web),
            job.Assets.Select(x => new WorkExecutionEvidence("media-asset", x.FileName, x.Id.ToString(), x.ContentType)).ToArray(), []));

        AgentWorkResult Block(string message) => AgentWorkResult.Success(new WorkExecutionOutcomeV1(
            a.StageExecutionId, a.AttemptId, WorkExecutionDispositions.Blocked, "blocked", message,
            JsonSerializer.SerializeToElement(new { }), [], [WorkExecutionDiagnostics.DecisionRequired]));
    }
}
