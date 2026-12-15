namespace CSweet.Agent.GenerativeArtist.ComfyUI;

/// <summary>The kind of media a request asks for. Code maps it to a platform operation type key.</summary>
public static class ArtMediaKinds
{
    public const string Image = "image";
    public const string Video = "video";

    public static bool IsKnown(string? value) => value is Image or Video;
}

/// <summary>Input for <c>generative-art.create.v1</c>.</summary>
/// <param name="WorkstreamId">Project the media belongs to. The platform scopes media jobs and assets to a project.</param>
/// <param name="WorkItemId">Optional ticket the media is produced for.</param>
/// <param name="Brief">What the requester wants, in their words.</param>
/// <param name="MediaKind"><c>image</c> or <c>video</c>.</param>
/// <param name="SourceAssetIds">Existing project media to edit. When present the request becomes an edit.</param>
public sealed record CreateArtRequest(
    Guid WorkstreamId,
    string Brief,
    string MediaKind,
    Guid? WorkItemId = null,
    string? AspectRatio = null,
    int? Width = null,
    int? Height = null,
    double? DurationSeconds = null,
    int? Seed = null,
    IReadOnlyList<Guid>? SourceAssetIds = null,
    MediaProduction? Production = null,
    string? Technique = null,
    string? Motion = null);

/// <summary>Result of queueing a generation. The job runs asynchronously on the provider.</summary>
public sealed record CreateArtResponse(
    Guid JobId,
    string Status,
    string OperationTypeKey,
    Guid ProviderInstallationId,
    string Prompt,
    string? NegativePrompt,
    ArtProvenance Provenance);

/// <summary>Input for <c>generative-art.result.v1</c>.</summary>
public sealed record ReadArtResultRequest(Guid JobId);

/// <summary>Current state of a generation and the assets it produced.</summary>
public sealed record ArtResultResponse(
    Guid JobId,
    Guid WorkstreamId,
    string Status,
    IReadOnlyList<ArtAsset> Assets,
    string? ErrorCode,
    string? ErrorMessage,
    ArtProvenance Provenance);

public sealed record ArtAsset(
    Guid AssetId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    int? Width,
    int? Height,
    double? DurationSeconds);

/// <summary>
/// Disclosure carried with every output. The agent never presents its media as human-made.
/// </summary>
public sealed record ArtProvenance(
    bool AiGenerated,
    string Disclosure,
    string CreatedBy,
    string AgentVersion,
    string OperationTypeKey,
    Guid ProviderInstallationId)
{
    public const string StandardDisclosure = "AI-generated media created by the C-Sweet Generative Artist.";
}
