using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public partial class MediaJourneyTests
{
    [Theory]
    [InlineData("original")]
    [InlineData("styled")]
    public async Task Product_photo_preserves_exact_copy_and_replays_one_job(string treatment)
    {
        var brief = new ProductPhotoBrief(treatment, [
            new(1080,1350, "cover", 20, 75, "Tea: 50% off", "See colors"),
            new(1080,1080), new(1080,1920), new(1920,1080)
        ], treatment=="styled" ? "Sunrise on the coast. preset:unknown seed:42" : "");
        var text = brief.ToMessage();
        var input = Setup(text, attached:true, imageTools:true);
        var delivery = Guid.NewGuid();
        var result = await Host("video").DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.True(result.Succeeded,result.Error);
        var accepted = Assert.Single(requests);
        Assert.Equal(chat,accepted.Origin!.ConversationId);
        Assert.Equal(message,accepted.Origin.MessageId);
        Assert.Equal(reference,Assert.Single(accepted.Input.GetProperty("sourceAssetIds").EnumerateArray()).GetGuid());
        Assert.Equal(MediaOperationTypeKeys.ImageEditV1,accepted.OperationTypeKey);
        var plan = accepted.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(treatment == "original",plan.Local);
        Assert.True(plan.LocalOnly);
        Assert.Equal(treatment == "original" ? null : "reference",plan.ImageTool);
        Assert.Equal(4,plan.Exports.Count);
        Assert.Equal(1,plan.Variants);
        Assert.Equal(.2,plan.Exports[0].AnchorX);
        Assert.Equal(.75,plan.Exports[0].AnchorY);
        Assert.Equal(new MediaTitleBand("Tea: 50% off","See colors","302347",false),plan.Exports[0].TitleBand);
        Assert.DoesNotContain("Tea:",accepted.Input.GetProperty("prompt").GetString());
        if (plan.Local) Assert.DoesNotContain("Sunrise",accepted.Input.GetProperty("prompt").GetString());
        else
        {
            Assert.Contains("Sunrise",accepted.Input.GetProperty("prompt").GetString());
            Assert.Equal(1024,accepted.Input.GetProperty("width").GetInt32());
            Assert.Equal(1024,accepted.Input.GetProperty("height").GetInt32());
        }
        await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.Equal(accepted.IdempotencyKey,Assert.Single(requests).IdempotencyKey);
        if (Environment.GetEnvironmentVariable("KAI_PHOTO_PROOF") is { Length:>0 } dir)
            await File.WriteAllTextAsync(Path.Combine(dir,treatment+".json"),accepted.Input.GetRawText());
    }

    [Theory]
    [InlineData("bad-json")]
    [InlineData("missing")]
    [InlineData("multiple")]
    [InlineData("video")]
    [InlineData("duplicate-size")]
    [InlineData("unknown-field")]
    [InlineData("invalid-color")]
    [InlineData("no-band-support")]
    public async Task Product_photo_rejects_unsafe_or_unsupported_requests(string issue)
    {
        var photo = new ProductPhotoBrief("original",[new(1080,1080,Headline:"Tea")]);
        var text = issue switch
        {
            "bad-json" => ProductPhotoBrief.Prefix+"{",
            "duplicate-size" => ProductPhotoBrief.Prefix+JsonSerializer.Serialize(photo with { Layouts=[photo.Layouts[0],photo.Layouts[0]] }),
            "unknown-field" => photo.ToMessage().Replace("{","{\"sourceAssetId\":42,"),
            "invalid-color" => photo.ToMessage().Replace("302347","000000,split"),
            _ => photo.ToMessage()
        };
        var input = Setup(text, attached:issue!="missing",video:issue=="video",extra:issue=="multiple"?"other.png":null,
            imageTools:true,titleBands:issue!="no-band-support");
        var result = await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Marketing_studio_message_uses_one_verified_attachment_without_reasoning()
    {
        var path=Path.Combine(Environment.GetEnvironmentVariable("KAI_PHOTO_PROOF") ?? "", "studio.txt");
        var wire=File.Exists(path) ? await File.ReadAllTextAsync(path) :
            new ProductPhotoBrief("original",[new(1080,1350,"cover"),new(1080,1080)],CampaignId:Guid.NewGuid()).ToMessage();
        var input=Setup(wire,attached:true,imageTools:true);
        var result=await Host("video").DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var job=Assert.Single(requests);
        Assert.Equal(reference,Assert.Single(job.Input.GetProperty("sourceAssetIds").EnumerateArray()).GetGuid());
        var plan=job.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(plan.Local && plan.LocalOnly);
        Assert.Equal(["cover","contain"],plan.Exports.Select(e=>e.Fit));
        Assert.Equal(message,job.Origin!.MessageId);
    }

    [Fact]
    public async Task Structured_product_photo_requires_one_project_asset()
    {
        Setup("project",imageTools:true);
        var data = new ProductPhotoRequest(Guid.NewGuid(),reference,new("original",[new(1080,1350)]));
        var result = await Host("image").ExecuteCapabilityAsync(ProductPhotoBrief.Capability,data);
        Assert.True(result.Succeeded,result.Error);
        Assert.Equal(data.WorkstreamId,Assert.Single(requests).WorkstreamId);
        var invalid = await Host("image").ExecuteCapabilityAsync(ProductPhotoBrief.Capability,data with {SourceAssetId=Guid.Empty});
        Assert.False(invalid.Succeeded);
        Assert.Single(requests);
    }
}
