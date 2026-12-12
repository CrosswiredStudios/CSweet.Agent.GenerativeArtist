using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist;

/// <summary>
/// A generic artist that produces AI-generated images and video through the company's connected
/// generative media providers. It declares the core <c>artist</c> role, so it can fill an artist
/// seat in any business, including a game studio's <c>game-artist</c> seat.
/// </summary>
public sealed partial class GenerativeArtistAgent : CSweetAgentBase
{
    public const string CreateCapability = "generative-art.create.v1";
    public const string ResultCapability = "generative-art.result.v1";
    public const string Id = "com.csweet.generative-artist";
    public const string AgentVersion = "0.2.0";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public override string AgentId => Id;
    public override string Version => AgentVersion;

    protected override AgentConfigurationBuilder Configure(AgentConfigurationBuilder builder) => builder
        .LlmProvider("llmProviderId", "Reasoning service", required: true)
        .LlmModel("llmModel", "Reasoning model", "llmProviderId", required: true);

    protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
        AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return request.Capability switch
            {
                WorkManagementCapabilityNames.ExecutionRun => await RunAsync(request, context, cancellationToken),
                CreateCapability => await CreateAsync(request, DeserializePayload<CreateArtRequest>(request.Arguments), context, cancellationToken),
                ResultCapability => await ReadResultAsync(DeserializePayload<ReadArtResultRequest>(request.Arguments), context, cancellationToken),
                _ => AgentWorkResult.Failure($"Capability '{request.Capability}' is not supported.")
            };
        }
        catch (JsonException)
        {
            return AgentWorkResult.Failure("The request payload is not valid.");
        }
        catch (PlatformCapabilityException exception)
        {
            return AgentWorkResult.Failure(exception.Code switch
            {
                PlatformCapabilityErrorCode.Denied =>
                    "I don't have access to generative media for this project. Ask the owner to approve my media permissions and add me to the project.",
                PlatformCapabilityErrorCode.NotFound => "The project or media job was not found.",
                _ => $"The media service rejected the request: {exception.Message}"
            });
        }
    }

    private async Task<AgentWorkResult> CreateAsync(
        AgentCapabilityRequest work, CreateArtRequest? input, AgentRuntimeContext context, CancellationToken cancellationToken,
        MediaJobOrigin? origin = null, string? key = null, PromptDraft? prompt = null)
    {
        if (input is null || input.WorkstreamId == Guid.Empty && origin?.ConversationId is null) return AgentWorkResult.Failure("workstreamId is required.");
        if (string.IsNullOrWhiteSpace(input.Brief)) return AgentWorkResult.Failure("brief is required.");
        if (!ArtMediaKinds.IsKnown(input.MediaKind)) return AgentWorkResult.Failure("mediaKind must be 'image' or 'video'.");
        if (input.Width is <= 0 || input.Height is <= 0) return AgentWorkResult.Failure("width and height must be positive.");
        if (input.DurationSeconds is <= 0) return AgentWorkResult.Failure("durationSeconds must be positive.");

        var operationTypeKey = OperationTypeKeyFor(input.MediaKind, isEdit: input.SourceAssetIds is { Count: > 0 });
        var providers = await context.Platform.ReadMediaProvidersAsync(
            new ReadMediaProviderCatalogRequest([operationTypeKey]), cancellationToken);
        var provider = SelectProvider(providers, operationTypeKey);
        if (provider is null)
            return AgentWorkResult.Failure(
                $"No connected generative media provider offers {Describe(operationTypeKey)}. " +
                "Ask the owner to add one under Settings > Generative media.");

        await context.ReportProgressAsync(new { stage = "writing-prompt", message = "Turning the brief into a prompt." }, cancellationToken);
        var settings = Settings;
        var draft = prompt ?? await PromptWriter.WriteAsync(context, settings.GetGuid("llmProviderId"), settings.GetString("llmModel"),
            input.MediaKind, input.Brief, cancellationToken);

        var mediaInput = JsonSerializer.SerializeToElement(new
        {
            prompt = draft.Prompt,
            negativePrompt = draft.NegativePrompt,
            seed = input.Seed,
            width = input.Width,
            height = input.Height,
            aspectRatio = input.AspectRatio,
            durationSeconds = input.MediaKind == ArtMediaKinds.Video ? input.DurationSeconds : null,
            sourceAssetIds = input.SourceAssetIds is { Count: > 0 } ? input.SourceAssetIds : null
        }, Web);

        await context.ReportProgressAsync(new { stage = "queueing", message = $"Queueing {Describe(operationTypeKey)}." }, cancellationToken);
        var matching = provider.Operations.Where(x => x.OperationTypeKey == operationTypeKey).ToArray();
        var selected = matching.SingleOrDefault(x => x.IsDefault) ?? (matching.Length == 1 ? matching[0] : null);
        if (matching.Length > 1 && selected == null)
            return AgentWorkResult.Failure("Ask the owner to select a default " + Describe(operationTypeKey) + " workflow.");
        var jobElement = await context.Platform.RequestMediaJobAsync(new RequestMediaJobRequest(
            input.WorkstreamId, input.WorkItemId, provider.InstallationId, operationTypeKey, mediaInput,
            JsonSerializer.SerializeToElement(new { operationConfigurationId = selected?.Id }, Web),
            key ?? IdempotencyKey(work)) { Origin = origin }, cancellationToken);
        var job = jobElement.Deserialize<MediaJob>(Web)
            ?? throw new JsonException("The media service returned an empty job.");

        return AgentWorkResult.Success(new CreateArtResponse(job.Id, job.Status, operationTypeKey, provider.InstallationId,
            draft.Prompt, draft.NegativePrompt, Provenance(operationTypeKey, provider.InstallationId)));
    }

    private static async Task<AgentWorkResult> ReadResultAsync(
        ReadArtResultRequest? input, AgentRuntimeContext context, CancellationToken cancellationToken)
    {
        if (input is null || input.JobId == Guid.Empty) return AgentWorkResult.Failure("jobId is required.");
        var element = await context.Platform.ReadMediaJobsAsync(new ReadMediaJobRequest(JobId: input.JobId), cancellationToken);
        var job = element.Deserialize<List<MediaJob>>(Web)?.SingleOrDefault(x => x.Id == input.JobId);
        if (job is null) return AgentWorkResult.Failure("The media job was not found.");
        if (job.Origin?.ConversationId != null)
            return AgentWorkResult.Failure("Conversation results are delivered privately in the original chat.");
        return AgentWorkResult.Success(new ArtResultResponse(job.Id, job.WorkstreamId, job.Status,
            job.Assets.Select(x => new ArtAsset(x.Id, x.FileName, x.ContentType, x.Size, x.Sha256, x.Width, x.Height, x.DurationSeconds)).ToList(),
            job.ErrorCode, job.ErrorMessage, Provenance(job.OperationTypeKey, job.ProviderInstallationId)));
    }

    internal static string OperationTypeKeyFor(string mediaKind, bool isEdit) => (mediaKind, isEdit) switch
    {
        (ArtMediaKinds.Image, false) => MediaOperationTypeKeys.ImageGenerateV1,
        (ArtMediaKinds.Image, true) => MediaOperationTypeKeys.ImageEditV1,
        (ArtMediaKinds.Video, false) => MediaOperationTypeKeys.VideoGenerateV1,
        (ArtMediaKinds.Video, true) => MediaOperationTypeKeys.VideoEditV1,
        _ => throw new ArgumentOutOfRangeException(nameof(mediaKind))
    };

    /// <summary>Deterministic choice so redelivery picks the same provider.</summary>
    internal static MediaProviderSummary? SelectProvider(IEnumerable<MediaProviderSummary> providers, string operationTypeKey) =>
        providers.Where(x => x.Eligible && x.OperationTypeKeys.Contains(operationTypeKey, StringComparer.Ordinal))
            .OrderByDescending(x => x.Operations.Any(o => o.IsDefault && o.OperationTypeKey == operationTypeKey))
            .ThenBy(x => x.InstallationId).FirstOrDefault();

    internal static string IdempotencyKey(AgentCapabilityRequest work) => $"generative-art.create:{work.WorkId:N}";

    private static ArtProvenance Provenance(string operationTypeKey, Guid providerInstallationId) =>
        new(true, ArtProvenance.StandardDisclosure, Id, AgentVersion, operationTypeKey, providerInstallationId);

    private static string Describe(string operationTypeKey) => operationTypeKey switch
    {
        MediaOperationTypeKeys.ImageGenerateV1 => "image generation",
        MediaOperationTypeKeys.ImageEditV1 => "image editing",
        MediaOperationTypeKeys.VideoGenerateV1 => "video generation",
        MediaOperationTypeKeys.VideoEditV1 => "video editing",
        _ => operationTypeKey
    };
}
