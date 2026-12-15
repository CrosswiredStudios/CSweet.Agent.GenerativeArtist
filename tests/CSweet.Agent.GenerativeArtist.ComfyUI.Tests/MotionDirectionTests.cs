using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public partial class MediaJourneyTests
{
    [Theory]
    [InlineData("composition", "motion:dynamic", .60, "strong visible motion")]
    [InlineData("depth", "", .65, "One continuous shot")]
    [InlineData("pose", "motion:subtle", 1, "small and gradual")]
    [InlineData("pose", "motion:dynamic", .75, "exact stance")]
    [InlineData("pose-contact", "", .75, "exact stance")]
    [InlineData("pose", "motion:balanced", .85, "exact stance")]
    [InlineData("pose-contact", "motion:dynamic", .60, "exact stance")]
    [InlineData("composition", "motion:dynamic strength:1.25", 1.25, "strong visible motion")]
    public async Task Guided_motion_replays_one_authorized_clip(string kind, string options, double expected, string cue)
    {
        var input = Setup($"Create a 1024x576 five-second video. Hold the standing pose while snow falls. control:{kind} {options} seed:5128", attached:true);
        ReferenceCatalogue(controls:true, contact:true);
        var delivery = Guid.NewGuid();
        var result = await ControlHost("pose",true).DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.True(result.Succeeded,result.Error);
        var job = Assert.Single(requests);
        var data = job.Input;
        Assert.Equal(operation,job.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(reference,Assert.Single(data.GetProperty("sourceAssetIds").EnumerateArray()).GetGuid());
        Assert.Equal(5128,data.GetProperty("seed").GetInt32());
        Assert.Equal(5,data.GetProperty("durationSeconds").GetDouble());
        var plan = data.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(plan.LocalOnly);
        Assert.Equal(new SpatialControl(kind.Split('-')[0],Strength:expected) { PreserveEdges=kind=="pose-contact" },plan.Control);
        Assert.Equal(1, Assert.Single(plan.Exports).Speed);
        var prompt = data.GetProperty("prompt").GetString();
        Assert.Contains(cue,prompt);
        Assert.Contains("snow falls",prompt);
        Assert.DoesNotContain("seed:",prompt);
        Assert.DoesNotContain("motion:",prompt);
        Assert.DoesNotContain("control:",prompt);
        Assert.DoesNotContain("lighthouse",prompt);
        Assert.Contains("motion",platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta);
        await ControlHost("pose",true).DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.Equal(job.IdempotencyKey,Assert.Single(requests).IdempotencyKey);
        Assert.Empty(sends);
    }

    [Fact]
    public async Task Dynamic_composition_keeps_requested_motion_and_seed()
    {
        var input = Setup("Create a 1024x576 five-second video of an adult in a red coat standing beside a silver bicycle in a snowy winter market. Use the attached image as a composition guide. Maintain the silhouettes and framing as snow falls and market lights flicker. motion:dynamic seed:5128",attached:true);
        ReferenceCatalogue(controls:true);
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var host = live ? Host("animate",true) : ControlHost("composition",true);
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var data = Assert.Single(requests).Input;
        Assert.Equal(new SpatialControl("composition",Strength:.6),
            data.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
        Assert.Contains("snow falls and market lights flicker",data.GetProperty("prompt").GetString());
        Assert.Equal(5128,data.GetProperty("seed").GetInt32());
        if (live && Environment.GetEnvironmentVariable("KAI_CONTROL_PROOF") is {Length:>0} dir)
            await File.WriteAllTextAsync(Path.Combine(dir,"composition-dynamic-video.json"),data.GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contact_pose_preserves_hand_placement_and_one_source(bool video)
    {
        var brief = $"Create a 1024x576 {(video ? "five-second video" : "image")} of an adult in a red coat standing beside a silver bicycle in a snowy winter market. Match the pose AND preserve hand contact with the bicycle from the attached photo. " +
            (video ? "Hold the stance while snow falls. motion:dynamic " : "strength:1.25 ") + "seed:5128";
        var input = Setup(brief,attached:true);
        ReferenceCatalogue(controls:true, contact:true);
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var host = live ? Host(video ? "animate" : "edit",true) : ControlHost("pose-contact",video);
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var request = Assert.Single(requests);
        var data = request.Input;
        Assert.Equal(new SpatialControl("pose",Strength:video ? .60 : 1.25) { PreserveEdges=true },
            data.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
        Assert.Equal(reference,Assert.Single(data.GetProperty("sourceAssetIds").EnumerateArray()).GetGuid());
        Assert.Contains("joint angles",data.GetProperty("prompt").GetString());
        Assert.DoesNotContain("riding",data.GetProperty("prompt").GetString());
        if (live && Environment.GetEnvironmentVariable("KAI_CONTROL_PROOF") is {Length:>0} dir)
            await File.WriteAllTextAsync(Path.Combine(dir,video ? "pose-contact-video.json" : "pose-contact.json"),data.GetRawText());
    }

    [Theory]
    [InlineData("control:pose-contact",false,false)]
    [InlineData("control:pose-contact with a prepared map",true,false)]
    [InlineData("control:pose motion:dynamic",true,false)]
    [InlineData("control:pose motion:extreme",true,true)]
    [InlineData("control:depth motion:subtle motion:dynamic",true,true)]
    [InlineData("control:pose-contact control:composition",true,true)]
    public async Task Invalid_motion_or_contact_does_not_fall_back(string options,bool support,bool video)
    {
        var input = Setup($"Create a {(video ? "video" : "still")} of a dancer. {options}",attached:true);
        ReferenceCatalogue(controls:true,contact:support);
        var result = await ControlHost("pose",video).DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        var reply = platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta;
        Assert.False(string.IsNullOrWhiteSpace(reply));
        Assert.DoesNotContain("queued",reply);
    }

    [Theory]
    [InlineData("dynamic",true)]
    [InlineData("fast",false)]
    public async Task Structured_motion_honors_explicit_contact_strength(string motion,bool valid)
    {
        Setup("project");
        ReferenceCatalogue(controls:true,contact:true);
        var request = new CreateArtRequest(Guid.NewGuid(),"The musician turns slowly.","video",
            SourceAssetIds:[reference],Motion:motion,Production:new MediaProduction([new()])
            { Control=new SpatialControl("pose",Strength:1.2) { PreserveEdges=true } });
        var result = await Host("animate").ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,request);
        Assert.Equal(valid,result.Succeeded);
        if (!valid) { Assert.Empty(requests); return; }
        var data = Assert.Single(requests).Input;
        Assert.Contains("strong visible motion",data.GetProperty("prompt").GetString());
        Assert.Equal(request.Production!.Control,data.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
    }

    [Theory]
    [InlineData("image",null,1.25)]
    [InlineData("video",null,.75)]
    [InlineData("video","dynamic",.60)]
    public async Task Structured_contact_uses_the_same_defaults_as_chat(string kind, string? motion, double strength)
    {
        Setup("project");
        ReferenceCatalogue(controls:true,contact:true);
        var request = new CreateArtRequest(Guid.NewGuid(),"A musician at a piano.",kind,
            SourceAssetIds:[reference],Technique:"pose-contact",Motion:motion);
        var result = await Host("edit").ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,request);
        Assert.True(result.Succeeded,result.Error);
        var plan = Assert.Single(requests).Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(new SpatialControl("pose",Strength:strength) { PreserveEdges=true },plan.Control);
    }

    [Fact]
    public async Task Motion_preset_directs_an_ordinary_video_without_a_guide()
    {
        var input = Setup("Create a lighthouse video. motion:dynamic");
        var result = await Host("video").DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var data = Assert.Single(requests).Input;
        Assert.Contains("strong visible motion",data.GetProperty("prompt").GetString());
        Assert.Contains("lighthouse",data.GetProperty("prompt").GetString());
        Assert.Null(data.GetProperty("production").Deserialize<MediaProduction>(Web)!.Control);
    }
}
