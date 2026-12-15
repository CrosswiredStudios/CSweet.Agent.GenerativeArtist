using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public partial class MediaJourneyTests
{
    private static readonly string RedHash = new('a',64), CoastHash = new('b',64);
    private static string StudioProfile => JsonSerializer.Serialize(new Dictionary<string,object>
    {
        ["visual:harbor"] = new { revision=3, guidance="Keep the red ceramic glaze and the white coastal lighthouse.",
            palette=new[]{"C52520"},exclusions=new[]{"lettering"},references=new[]{
                new { name="Kettle", role="product", sha256=RedHash },
                new { name="Coast", role="environment", sha256=CoastHash } } }
    });

    private async Task<AgentTestHost> WithProfiles(string config, bool live=false, AgentTestHost? configured=null)
    {
        var host=configured ?? Host("image",live);
        var applied=await host.ApplyConfigurationAsync(new(Guid.Parse("00000000-0000-0000-0000-000000000001"),"1",
            new Dictionary<string,JsonElement>{
                ["llmProviderId"]=JsonSerializer.SerializeToElement(provider),
                ["llmModel"]=JsonSerializer.SerializeToElement("configured-test-model"),
                ["creativeProfiles"]=JsonSerializer.SerializeToElement(config)
            },
            ["creativeProfiles"],1,"visual-settings"));
        Assert.True(applied.Succeeded,applied.Error);
        return host;
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("unapproved")]
    [InlineData("substituted")]
    [InlineData("missing-attachment")]
    [InlineData("cross-chat")]
    [InlineData("no-workflow")]
    [InlineData("attached")]
    [InlineData("wrong-order")]
    public async Task Visual_profile_binds_order_and_hash_before_a_single_render(string mode)
    {
        var input=Setup("Create an image of the red teapot on a stone ledge by the coastal lighthouse. Keep its shape. 1024x576. visual:harbor",
            imageTools:mode!="no-workflow");
        var direct=mode is "attached" or "wrong-order";
        var last=Guid.NewGuid();
        var target=direct?message:last;
        var red=Image(target) with { Sha256=RedHash };
        var coast=Image(target) with { MediaAssetId=asset,Sha256=mode=="substituted"?RedHash:CoastHash };
        var now=new CommunicationMessage(message,2,chat,Guid.NewGuid(),"Owner","Human",input.Message,DateTimeOffset.UtcNow)
        { Attachments=mode=="wrong-order"?[coast,red]:direct?[red,coast]:[] };
        input=input with { Attachments=now.Attachments };
        var earlier=now with { Id=last,Sequence=1,Content="Prior images",Attachments=mode=="missing-attachment"?[red]:[coast,red] };
        platform.RegisterCapability<JsonElement,CommunicationMessages>(CommunicationCapabilities.ChatRead,(_,_) =>
            Task.FromResult(new CommunicationMessages([earlier,now])));
        var record=new { origin=new { conversationId=mode=="cross-chat"?Guid.NewGuid():chat },status="Succeeded",
            assets=new[]{ new {id=asset,approvedName=mode=="unapproved"?"":"Coast",sha256=coast.Sha256},
                new {id=reference,approvedName="Kettle",sha256=red.Sha256} } };
        platform.RegisterCapability<ReadMediaJobRequest,JsonElement>(PlatformCapabilities.MediaJobRead,(q,_) =>
            Task.FromResult(q.IdempotencyKey==null?JsonSerializer.SerializeToElement(new[]{record}):
                JsonSerializer.SerializeToElement(job==null?Array.Empty<MediaJob>():[job],Web)));
        var delivery=Guid.NewGuid();
        var live=mode=="approved" && Environment.GetEnvironmentVariable("KAI_LIVE")=="1";
        var host=await WithProfiles(StudioProfile,live);
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.True(result.Succeeded,result.Error);
        if (mode is not ("approved" or "attached")) { Assert.Empty(requests); return; }
        var fresh=await WithProfiles(StudioProfile);
        await fresh.DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        var request=Assert.Single(requests);
        Assert.Equal(operation,request.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(provider,request.ProviderInstallationId);
        Assert.Equal(MediaOperationTypeKeys.ImageEditV1,request.OperationTypeKey);
        var args=request.Input;
        Assert.Equal(new[]{reference,asset},args.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        if (!direct) Assert.Equal(new[]{reference,asset},args.GetProperty("approvedReferenceIds").Deserialize<Guid[]>());
        else Assert.False(args.TryGetProperty("approvedReferenceIds",out _));
        Assert.Equal("reference",args.GetProperty("production").GetProperty("imageTool").GetString());
        Assert.True(args.GetProperty("production").GetProperty("localOnly").GetBoolean());
        var prompt=args.GetProperty("prompt").GetString()!;
        Assert.Contains("revision 3",prompt);
        Assert.Contains("Picture 1 supplies product. Picture 2 supplies environment.",prompt);
        Assert.Contains("#C52520",prompt);
        Assert.Contains("Avoid lettering",prompt);
        Assert.DoesNotContain(RedHash,prompt);
        if (live && Environment.GetEnvironmentVariable("KAI_PROFILE_PROOF") is { Length:>0 } path)
            await File.WriteAllTextAsync(path,args.GetRawText());
    }

    [Fact]
    public async Task Visual_profile_never_uses_private_chat_references_for_a_project()
    {
        Setup("Project");
        var host=await WithProfiles(StudioProfile);
        var result=await host.ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(Guid.NewGuid(),"Draw visual:harbor","image"));
        Assert.False(result.Succeeded);
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("wrong-hash")]
    [InlineData("wrong-project")]
    [InlineData("expired")]
    [InlineData("video")]
    public async Task Project_visual_profile_requires_current_ordered_image_grants(string mode)
    {
        Setup("Project",imageTools:true);
        var project=Guid.NewGuid();
        var checkedIds=new List<Guid>();
        platform.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,(_,_) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { role="assistant",
                text=JsonSerializer.Serialize(new PromptDraft("Red teapot on a stone ledge beside the lighthouse.",null),Web) })));
        platform.RegisterCapability<ReferenceMediaAssetRequest,MediaAssetReference>(PlatformCapabilities.MediaAssetReference,
            (q,_)=>{
                Assert.Equal(project,q.WorkstreamId);
                checkedIds.Add(q.AssetId);
                bool last=q.AssetId==asset;
                return Task.FromResult(new MediaAssetReference(q.AssetId,last && mode=="wrong-project"?Guid.NewGuid():project,
                    q.PurposeTypeKey,last && mode=="video"?"video/mp4":"image/png",
                    last && mode!="wrong-hash"?CoastHash:RedHash,125,"test-reference",
                    DateTimeOffset.UtcNow.AddMinutes(last && mode=="expired"?-1:1)));
            });
        var result=await (await WithProfiles(StudioProfile)).ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,
            new CreateArtRequest(project,"Draw a red teapot beside the lighthouse visual:harbor","image",SourceAssetIds:[reference,asset]));
        Assert.Equal(new[]{reference,asset},checkedIds);
        if (mode!="approved") { Assert.False(result.Succeeded); Assert.Empty(requests); return; }
        Assert.True(result.Succeeded,result.Error);
        var request=Assert.Single(requests);
        Assert.Equal(MediaOperationTypeKeys.ImageEditV1,request.OperationTypeKey);
        Assert.Equal(new[]{reference,asset},request.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        Assert.Contains("Picture 1 supplies product. Picture 2 supplies environment.",request.Input.GetProperty("prompt").GetString());
    }

    [Fact]
    public async Task Storyboard_rejects_still_only_profile_before_planning()
    {
        var input=Setup("Storyboard the harbor visual:harbor",imageTools:true);
        var result=await (await WithProfiles(StudioProfile)).DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        Assert.Contains("still image",platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"visual:harbor":{"references":[]}}""")]
    [InlineData("""{"visual:harbor":{"references":[{"name":"A","role":"arbitrary"}]}}""")]
    [InlineData("""{"visual:harbor":{"references":[{"name":"A","role":"identity","sha256":"bad"}]}}""")]
    [InlineData("""{"visual:harbor":{"references":[{"name":"A","role":"identity"},{"name":"a","role":"style"}]}}""")]
    [InlineData("""{"visual:harbor":{"references":[{"name":"A","role":"identity"},{"name":"B","role":"style"},{"name":"C","role":"lighting"},{"name":"D","role":"product"},{"name":"E","role":"outfit"}]}}""")]
    public async Task Invalid_visual_profile_never_downgrades_to_text_only(string config)
    {
        var input=Setup("Draw a harbor visual:harbor",imageTools:true);
        var result=await (await WithProfiles(config)).DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
    }
}
