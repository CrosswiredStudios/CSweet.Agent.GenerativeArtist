using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public partial class MediaJourneyTests
{
    private AgentTestHost ControlHost(string kind, bool video = false) => new(new GenerativeArtistAgent
        { TestModel = () => new Script(video ? "animate" : "edit", kind) }, platform, businessId:org.ToString());

    [Theory]
    [InlineData("pose", "Match the body posture from the photo.", false)]
    [InlineData("depth", "Match the depth and distance layers from the photo.", false)]
    [InlineData("composition", "Trace the contours and layout of the photo for composition guidance.", false)]
    [InlineData("composition", "Match the composition using the edges of the photo. Snow falls gently.", true)]
    public async Task Spatial_control_uses_one_guide_after_restart(string kind, string instruction, bool video)
    {
        var brief = $"Create a 1024x576 {(video ? "five-second video" : "image")} of an adult cyclist in a red coat with a silver bicycle at a snowy winter market. {instruction} strength:1.25";
        var input = Setup(brief, attached:true);
        ReferenceCatalogue(controls:true);
        var delivery = Guid.NewGuid();
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var host = live ? Host(video ? "animate" : "edit", true) : ControlHost(kind, video);
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived, input, delivery);
        Assert.True(result.Succeeded, result.Error);
        var request = Assert.Single(requests);
        Assert.Equal(operation, request.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(video ? MediaOperationTypeKeys.VideoEditV1 : MediaOperationTypeKeys.ImageEditV1, request.OperationTypeKey);
        Assert.Equal(reference, Assert.Single(request.Input.GetProperty("sourceAssetIds").EnumerateArray()).GetGuid());
        var plan = request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(plan.LocalOnly);
        Assert.Equal(new SpatialControl(kind, false, 1.25), plan.Control);
        var replay = await ControlHost(kind, video).DeliverEventAsync(CommunicationEvents.MessageReceived, input, delivery);
        Assert.True(replay.Succeeded, replay.Error);
        Assert.Equal(request.IdempotencyKey, Assert.Single(requests).IdempotencyKey);
        if (live && Environment.GetEnvironmentVariable("KAI_CONTROL_PROOF") is {Length:>0} dir)
            await File.WriteAllTextAsync(Path.Combine(dir, kind + (video ? "-video" : "") + ".json"), request.Input.GetRawText());
    }

    [Theory]
    [InlineData("pose")]
    [InlineData("depth")]
    [InlineData("composition")]
    public async Task Spatial_control_prepared_map_uses_retained_source(string kind)
    {
        var input = Setup($"Use that {kind} map to paint a mural.", prior:true);
        ReferenceCatalogue(controls:true);
        await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived, input);
        var request = Assert.Single(requests).Input;
        Assert.Equal(reference, request.GetProperty("sourceAssetIds")[0].GetGuid());
        Assert.Equal(new SpatialControl(kind,true), request.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
    }

    [Fact]
    public async Task Spatial_control_preserves_the_requested_posture_instead_of_inventing_motion()
    {
        const string fixture = """
            {"action": "edit", "technique": "pose", "prompt": "1024x576 widescreen image, realistic photographic style. An adult cyclist in a long red wool coat rides a silver bicycle along a lane through a snowy winter market. The attached photo is used only to match the rider's body posture: torso lean, shoulder and hip angle, arm reach toward the handlebars, and leg positioning \u2014 not the photo's face, clothing, background, framing or identity. Around the rider: wooden market stalls with snow-laden striped awnings, crates of oranges, pine wreaths and glass jars, warm glowing lanterns and strings of small bulbs, other bundled shoppers blurred in the background, fine snow drifting through the air, visible breath in the cold. Soft overcast winter light with warm amber highlights reflecting off the wet, snow-dusted cobblestones onto the red coat; shallow depth of field with the cyclist sharp and the market softly bokeh'd; centered rider with the lane receding behind.", "negativePrompt": "face, clothing or background copied from the reference photo; identity likeness; cartoon, anime or painterly illustration; extra limbs, extra fingers, extra wheels, deformed bicycle frame or spokes; warped coat; text, lettering, logos, watermarks, signature; border, frame, checkerboard pattern; heavy motion blur; blown highlights; oversaturation"}
            """;
        var input = Setup("Create an adult cyclist with a bicycle. Match body posture from the photo. strength:0.85", attached:true);
        ReferenceCatalogue(controls:true);
        var host = new AgentTestHost(new GenerativeArtistAgent
            { TestModel = () => new Script("edit", "pose", fixture) }, platform, businessId:org.ToString());
        await host.DeliverEventAsync(CommunicationEvents.MessageReceived, input);
        var prompt = Assert.Single(requests).Input.GetProperty("prompt").GetString();
        Assert.Contains("adult cyclist with a bicycle", prompt);
        Assert.DoesNotContain("rides", prompt);
        Assert.DoesNotContain("strength:", prompt);
    }

    [Theory]
    [InlineData("depth", true)]
    [InlineData("pose", false)]
    public async Task Structured_control_requires_matching_technique(string technique, bool accepted)
    {
        Setup("project");
        ReferenceCatalogue(controls:true);
        var result = await Host("edit").ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Guid.NewGuid(), "A winter market", "image", SourceAssetIds:[reference], Technique:technique,
                Production:new MediaProduction([new()]) { Control = new("depth", true, 1.2) }));
        Assert.Equal(accepted, result.Succeeded);
        if (!accepted) { Assert.Empty(requests); return; }
        var input = Assert.Single(requests).Input;
        Assert.Equal(new SpatialControl("depth",true,1.2),input.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("multiple")]
    [InlineData("unsupported")]
    [InlineData("remote")]
    [InlineData("clip")]
    [InlineData("strength:0")]
    [InlineData("strength:3")]
    [InlineData("strength:bad")]
    [InlineData("control:pose")]
    public async Task Spatial_control_rejects_incompatible_inputs_without_fallback(string issue)
    {
        var input = Setup("Paint a landscape. control:depth " + issue, attached:issue!="missing", video:issue=="clip",
            extra:issue=="multiple" ? "extra.png" : null);
        ReferenceCatalogue(issue!="unsupported", issue!="remote", controls:true);
        var result = await ControlHost("depth").DeliverEventAsync(CommunicationEvents.MessageReceived, input);
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(requests);
    }
}
