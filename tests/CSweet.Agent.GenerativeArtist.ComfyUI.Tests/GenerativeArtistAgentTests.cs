using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public sealed class GenerativeArtistAgentTests
{
    private static readonly Guid ProviderA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid ProviderB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly Guid Project = Guid.Parse("00000000-0000-0000-0000-0000000000c3");

    [Fact]
    public async Task Create_QueuesImageJobOnEligibleProvider_WithBriefAsPromptAndAiDisclosure()
    {
        var requests = new List<RequestMediaJobRequest>();
        var runtime = Runtime([Provider(ProviderA, MediaOperationTypeKeys.ImageGenerateV1)], requests);

        var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Project, "  A lighthouse at dusk  ", ArtMediaKinds.Image, Width: 1024, Height: 768));

        Assert.True(result.Succeeded, result.Error);
        var sent = Assert.Single(requests);
        Assert.Equal(Project, sent.WorkstreamId);
        Assert.Equal(ProviderA, sent.ProviderInstallationId);
        Assert.Equal(MediaOperationTypeKeys.ImageGenerateV1, sent.OperationTypeKey);
        Assert.Equal("A lighthouse at dusk", sent.Input.GetProperty("prompt").GetString());
        Assert.Equal(1024, sent.Input.GetProperty("width").GetInt32());
        Assert.False(sent.Input.TryGetProperty("durationSeconds", out _));
        Assert.StartsWith("generative-art.create:", sent.IdempotencyKey);

        var value = result.Value!.Value;
        Assert.True(value.GetProperty("provenance").GetProperty("aiGenerated").GetBoolean());
        Assert.Equal(ArtProvenance.StandardDisclosure, value.GetProperty("provenance").GetProperty("disclosure").GetString());
        Assert.Equal("Queued", value.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(ArtMediaKinds.Image, false, MediaOperationTypeKeys.ImageGenerateV1)]
    [InlineData(ArtMediaKinds.Image, true, MediaOperationTypeKeys.ImageEditV1)]
    [InlineData(ArtMediaKinds.Video, false, MediaOperationTypeKeys.VideoGenerateV1)]
    [InlineData(ArtMediaKinds.Video, true, MediaOperationTypeKeys.VideoEditV1)]
    public void OperationTypeKey_IsComputedByCode(string kind, bool edit, string expected) =>
        Assert.Equal(expected, GenerativeArtistAgent.OperationTypeKeyFor(kind, edit));

    [Theory]
    [InlineData("AI upscale 4x", "upscale4x")]
    [InlineData("AI upscale 2x then fit 1024 x 512", "upscale2x")]
    [InlineData("AI upscale 3x", null)]
    [InlineData("AI upscale x2.5", null)]
    public async Task Structured_upscale_requires_a_supported_factor(string brief, string? expected)
    {
        var requests = new List<RequestMediaJobRequest>();
        var provider = Provider(ProviderA, MediaOperationTypeKeys.ImageEditV1) with {
            ConfigurationSchemas = JsonSerializer.SerializeToElement(new Dictionary<string,object>
                { ["media.production.v1"] = new { localProvider = true, imageTools = true } }) };
        var runtime = Runtime([provider], requests);
        var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Project, brief, ArtMediaKinds.Image, SourceAssetIds:[Guid.NewGuid()],Technique:"upscale"));
        Assert.Equal(expected != null,result.Succeeded);
        if (expected == null) Assert.Empty(requests);
        else Assert.Equal(expected,Assert.Single(requests).Input.GetProperty("production").GetProperty("imageTool").GetString());
    }

    [Fact]
    public async Task Create_WithSourceAssets_RequestsEditAndForwardsAssets()
    {
        var requests = new List<RequestMediaJobRequest>();
        var source = Guid.NewGuid();
        var runtime = Runtime([Provider(ProviderA, MediaOperationTypeKeys.VideoEditV1)], requests);

        var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Project, "Slow zoom", ArtMediaKinds.Video, DurationSeconds: 4, SourceAssetIds: [source]));

        Assert.True(result.Succeeded, result.Error);
        var sent = Assert.Single(requests);
        Assert.Equal(MediaOperationTypeKeys.VideoEditV1, sent.OperationTypeKey);
        Assert.Equal(source, sent.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        Assert.Equal(4, sent.Input.GetProperty("durationSeconds").GetDouble());
    }

    [Fact]
    public void SelectProvider_IsDeterministicAndSkipsIneligibleOrNonMatching()
    {
        var chosen = GenerativeArtistAgent.SelectProvider(
        [
            Provider(ProviderB, MediaOperationTypeKeys.ImageGenerateV1),
            Provider(ProviderA, MediaOperationTypeKeys.ImageGenerateV1) with { Eligible = false },
            Provider(Guid.Empty, MediaOperationTypeKeys.VideoGenerateV1)
        ], MediaOperationTypeKeys.ImageGenerateV1);

        Assert.Equal(ProviderB, chosen?.InstallationId);
    }

    [Fact]
    public async Task Create_WithoutProvider_FailsWithOwnerAction_AndQueuesNothing()
    {
        var requests = new List<RequestMediaJobRequest>();
        var runtime = Runtime([Provider(ProviderA, MediaOperationTypeKeys.ImageGenerateV1)], requests);

        var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Project, "A short loop", ArtMediaKinds.Video));

        Assert.False(result.Succeeded);
        Assert.Contains("video generation", result.Error);
        Assert.Contains("Settings > Generative media", result.Error);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Create_RedeliveredWork_UsesSameIdempotencyKey()
    {
        var requests = new List<RequestMediaJobRequest>();
        var runtime = Runtime([Provider(ProviderA, MediaOperationTypeKeys.ImageGenerateV1)], requests);
        var work = new AgentCapabilityRequest(Guid.NewGuid(), GenerativeArtistAgent.CreateCapability,
            JsonSerializer.SerializeToElement(new CreateArtRequest(Project, "Logo sketch", ArtMediaKinds.Image),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        await new GenerativeArtistAgent().ExecuteCapabilityAsync(work, runtime.CreateContext(), CancellationToken.None);
        await new GenerativeArtistAgent().ExecuteCapabilityAsync(work, runtime.CreateContext(), CancellationToken.None);

        Assert.Equal(2, requests.Count);
        Assert.Equal(requests[0].IdempotencyKey, requests[1].IdempotencyKey);
    }

    [Theory]
    [InlineData("", ArtMediaKinds.Image, "brief is required.")]
    [InlineData("A cat", "audio", "mediaKind must be 'image' or 'video'.")]
    public async Task Create_RejectsInvalidInput(string brief, string kind, string error)
    {
        var result = await new AgentTestRuntime().ExecuteCapabilityAsync(new GenerativeArtistAgent(),
            GenerativeArtistAgent.CreateCapability, new CreateArtRequest(Project, brief, kind));

        Assert.False(result.Succeeded);
        Assert.Equal(error, result.Error);
    }

    [Fact]
    public async Task Create_WithoutMediaGrant_ExplainsWhatTheOwnerMustApprove()
    {
        var result = await new AgentTestRuntime().ExecuteCapabilityAsync(new GenerativeArtistAgent(),
            GenerativeArtistAgent.CreateCapability, new CreateArtRequest(Project, "A cat", ArtMediaKinds.Image));

        Assert.False(result.Succeeded);
        Assert.Contains("media permissions", result.Error);
    }

    [Fact]
    public async Task Result_ReturnsAssetsWithProvenance()
    {
        var jobId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var runtime = new AgentTestRuntime().RegisterCapability<ReadMediaJobRequest, IReadOnlyList<MediaJob>>(
            PlatformCapabilities.MediaJobRead,
            (request, _) => Task.FromResult<IReadOnlyList<MediaJob>>(
            [
                new(request.JobId!.Value, Project, null, ProviderA, MediaOperationTypeKeys.ImageGenerateV1, "Succeeded",
                    [new MediaJobAsset(assetId, "csweet_00001_.png", "image/png", 1234, "abc", 1024, 1024, null)],
                    null, null, 3, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
            ]));

        var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.ResultCapability,
            new ReadArtResultRequest(jobId));

        Assert.True(result.Succeeded, result.Error);
        var value = result.Value!.Value;
        Assert.Equal("Succeeded", value.GetProperty("status").GetString());
        Assert.Equal(assetId, value.GetProperty("assets")[0].GetProperty("assetId").GetGuid());
        Assert.True(value.GetProperty("provenance").GetProperty("aiGenerated").GetBoolean());
    }

    [Fact]
    public async Task UnsupportedCapability_FailsSafely()
    {
        var result = await new AgentTestRuntime().ExecuteCapabilityAsync(new GenerativeArtistAgent(),
            "example.unsupported.v1", new { });

        Assert.False(result.Succeeded);
        Assert.Contains("not supported", result.Error);
    }

    [Fact]
    public async Task Cancellation_IsHonored()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AgentTestRuntime().ExecuteCapabilityAsync(
            new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Project, "A cat", ArtMediaKinds.Image), cancellation.Token));
    }

    [Theory]
    [InlineData("  a red fox  ", "  ", "a red fox", null)]
    [InlineData("a red fox", " blurry ", "a red fox", "blurry")]
    public void PromptNormalize_TrimsAndDropsEmptyNegative(string prompt, string negative, string expectedPrompt, string? expectedNegative)
    {
        var normalized = PromptWriter.Normalize(new PromptDraft(prompt, negative));

        Assert.Equal(expectedPrompt, normalized.Prompt);
        Assert.Equal(expectedNegative, normalized.NegativePrompt);
    }

    [Fact]
    public void PromptNormalize_ReturnsExactProblemToModel()
    {
        var error = Assert.Throws<AgentModelJsonException>(() => PromptWriter.Normalize(new PromptDraft(" ", null)));
        Assert.Contains("prompt is empty", error.Message);
        Assert.Throws<AgentModelJsonException>(() =>
            PromptWriter.Normalize(new PromptDraft(new string('x', PromptWriter.MaximumPromptCharacters + 1), null)));
    }

    private static MediaProviderSummary Provider(Guid id, string operationTypeKey) =>
        new(id, "core.media-provider.comfyuilocal", "1.0.0", [operationTypeKey], JsonSerializer.SerializeToElement(new Dictionary<string,object> { ["media.production.v1"] = new { localProvider = true } }), true);

    private static AgentTestRuntime Runtime(IReadOnlyList<MediaProviderSummary> providers, List<RequestMediaJobRequest> requests) =>
        new AgentTestRuntime()
            .RegisterCapability<ReadMediaProviderCatalogRequest, IReadOnlyList<MediaProviderSummary>>(
                PlatformCapabilities.MediaProviderCatalogRead, (_, _) => Task.FromResult(providers))
            .RegisterCapability<RequestMediaJobRequest, MediaJob>(PlatformCapabilities.MediaJobRequest, (request, _) =>
            {
                requests.Add(request);
                return Task.FromResult(new MediaJob(Guid.NewGuid(), request.WorkstreamId, request.WorkItemId,
                    request.ProviderInstallationId, request.OperationTypeKey, "Queued", [], null, null, 1,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            });
}
