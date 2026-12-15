using System.Text.Json;
using CSweet.Agent.GenerativeArtist.ComfyUI;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.Hosting;

if (args.Contains("--self-test", StringComparer.Ordinal))
{
    var providerId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    var runtime = new AgentTestRuntime()
        .RegisterCapability<ReadMediaProviderCatalogRequest, IReadOnlyList<MediaProviderSummary>>(
            PlatformCapabilities.MediaProviderCatalogRead,
            (_, _) => Task.FromResult<IReadOnlyList<MediaProviderSummary>>(
            [
                new(providerId, "core.media-provider.comfyuilocal", "1.0.0",
                    [MediaOperationTypeKeys.ImageGenerateV1], JsonSerializer.SerializeToElement(new Dictionary<string,object> { ["media.production.v1"] = new { localProvider = true } }), true)
            ]))
        .RegisterCapability<RequestMediaJobRequest, MediaJob>(
            PlatformCapabilities.MediaJobRequest,
            (request, _) => Task.FromResult(new MediaJob(Guid.NewGuid(), request.WorkstreamId, request.WorkItemId,
                request.ProviderInstallationId, request.OperationTypeKey, "Queued", [], null, null, 1,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)));
    var result = await runtime.ExecuteCapabilityAsync(new GenerativeArtistAgent(), GenerativeArtistAgent.CreateCapability,
        new CreateArtRequest(Guid.NewGuid(), "A lighthouse at dusk, painterly style", ArtMediaKinds.Image));
    Console.WriteLine(result.Succeeded ? result.Value : result.Error);
    Environment.ExitCode = result.Succeeded ? 0 : 1;
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.AddCSweetAgent<GenerativeArtistAgent>();
await builder.Build().RunAsync();
