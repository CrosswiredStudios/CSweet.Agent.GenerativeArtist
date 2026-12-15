using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public partial class MediaJourneyTests
{
    private AgentTestHost ReferenceHost(string technique) => new(new GenerativeArtistAgent
        {
            TestModel=()=>new Script(technique=="reference-video"?"animate":"edit",technique)
        },platform,businessId:org.ToString());

    private void ReferenceCatalogue(bool available=true, bool local=true, bool ordinaryDefault=true, bool controls=false, bool contact=false)
    {
        platform.RegisterCapability<ReadMediaProviderCatalogRequest,MediaProviderSummary[]>(PlatformCapabilities.MediaProviderCatalogRead,(q,_) =>
        {
            var kind=q.OperationTypeKeys!.Single();
            var dedicated=available ? new[]{operation} : Array.Empty<Guid>();
            var schema=JsonSerializer.SerializeToElement(new Dictionary<string,object>
            {
                ["media.production.v1"]=new { localProvider=local, imageTools=true,
                    poseContact=contact, controlOperations=controls ? dedicated : [],
                    characterSwapOperations=kind==MediaOperationTypeKeys.ImageEditV1 ? dedicated : [],
                    referenceVideoOperations=kind==MediaOperationTypeKeys.VideoEditV1 ? dedicated : [] }
            });
            return Task.FromResult(new MediaProviderSummary[] {
                new(provider,"studio","1",[kind],schema,true)
                { Operations=[new(org,"ordinary",kind,ordinaryDefault),new(operation,"specialized",kind,!ordinaryDefault)] } });
        });
    }

    [Theory]
    [InlineData("character-swap", "Replace the woman in the first picture with the ginger bearded character in the second. Keep the bicycle and background. Make a 1024x576 image.")]
    [InlineData("reference-video", "Generate a new five-second 1024x576 video guided by both reference images. The character in the second picture walks through the market in the first. Neither is a starting or ending frame.")]
    public async Task Character_and_video_routes_preserve_input_order_after_restart(string technique, string brief)
    {
        var input=Setup(brief,attached:true,extra:"character.png");
        ReferenceCatalogue();
        var delivery=Guid.NewGuid();
        var live=Environment.GetEnvironmentVariable("KAI_LIVE")=="1";
        IntakeTrace? trace=null;
        var host=live ? new AgentTestHost(new GenerativeArtistAgent
        {
            TestModel=()=>trace=new IntakeTrace(TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient())
        },platform,businessId:org.ToString()) : ReferenceHost(technique);
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        if (trace?.Reply!=null && Environment.GetEnvironmentVariable("KAI_REFERENCE_PROOF") is {Length:>0} evidence)
            await File.WriteAllTextAsync(Path.Combine(evidence,$"intake-{technique}-{delivery:N}.json"),trace.Reply);
        Assert.True(result.Succeeded,result.Error);
        var request=Assert.Single(requests);
        var replay=await ReferenceHost(technique).DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.True(replay.Succeeded,replay.Error);
        Assert.Equal(request.IdempotencyKey,Assert.Single(requests).IdempotencyKey);
        Assert.Equal(operation,request.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(provider,request.ProviderInstallationId);
        Assert.Equal(new[]{reference,asset},request.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        var plan=request.Input.GetProperty("production");
        Assert.True(plan.GetProperty("localOnly").GetBoolean());
        if (technique=="reference-video")
        {
            Assert.Equal(MediaOperationTypeKeys.VideoEditV1,request.OperationTypeKey);
            Assert.True(plan.GetProperty("referenceVideo").GetBoolean());
            Assert.False(plan.GetProperty("firstLast").GetBoolean());
            Assert.Equal(5,request.Input.GetProperty("durationSeconds").GetDouble());
        }
        else
        {
            Assert.Equal(MediaOperationTypeKeys.ImageEditV1,request.OperationTypeKey);
            Assert.Equal(technique,plan.GetProperty("imageTool").GetString());
            Assert.Contains("Preserve the first scene",request.Input.GetProperty("prompt").GetString());
        }
        if (live && Environment.GetEnvironmentVariable("KAI_REFERENCE_PROOF") is {Length:>0} dir)
            await File.WriteAllTextAsync(Path.Combine(dir,technique+".json"),request.Input.GetRawText());
    }

    [Theory]
    [InlineData("character-swap","missing")]
    [InlineData("character-swap","remote")]
    [InlineData("character-swap","one")]
    [InlineData("character-swap","video")]
    [InlineData("reference-video","missing")]
    [InlineData("reference-video","remote")]
    [InlineData("reference-video","video")]
    [InlineData("reference-video","none")]
    public async Task Dedicated_references_fail_closed(string technique,string problem)
    {
        var input=Setup("Use the supplied pictures",attached:problem!="none",video:problem=="video",
            extra:problem is "missing" or "remote" ? "character.png" : null);
        ReferenceCatalogue(problem!="missing",problem!="remote");
        var result=await ReferenceHost(technique).DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData("video",null)]
    [InlineData("animate","first-last")]
    [InlineData("edit","reference")]
    public async Task Explicit_guidance_preserves_both_inputs_despite_wrong_intake_route(string action,string? tool)
    {
        var input=Setup("Create a new five-second video guided by both reference images. Neither is an endpoint.",extra:"subject.png");
        ReferenceCatalogue();
        var host=new AgentTestHost(new GenerativeArtistAgent { TestModel=()=>new Script(action,tool) },platform,businessId:org.ToString());
        await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        var accepted=Assert.Single(requests);
        Assert.Equal(MediaOperationTypeKeys.VideoEditV1,accepted.OperationTypeKey);
        Assert.Equal(operation,accepted.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(new[]{reference,asset},accepted.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        Assert.True(accepted.Input.GetProperty("production").GetProperty("referenceVideo").GetBoolean());
    }

    [Theory]
    [InlineData("character-swap")]
    [InlineData("reference-video")]
    public async Task Assigned_reference_work_resumes_with_one_result_and_no_task_metadata(string technique)
    {
        Setup("Reference assignment");
        ReferenceCatalogue();
        var second=Guid.NewGuid();
        var input=new { organizationId=org, scope=WorkExecutionScopes.Task, sprintId=Guid.NewGuid(),
            sprintExecutionId=Guid.NewGuid(),policyRevisionId=Guid.NewGuid(),workstreamId=Guid.NewGuid(),itemId=Guid.NewGuid(),
            stageExecutionId=Guid.NewGuid(),attemptId=Guid.NewGuid(),deadline=DateTimeOffset.UtcNow.AddHours(1),
            item=new { title="Internal task metadata" },instructions=technique=="reference-video"
                ? "Create a video guided by both reference images." : "Replace the character. Keep the market.",
            evidence=new[] {new WorkExecutionEvidence("media-asset","Scene",reference.ToString(),"image/png"),
                new WorkExecutionEvidence("media-asset","Identity",second.ToString(),"image/png")},
            permittedOutcomes=new[]{"completed"} };
        var result=await ReferenceHost(technique).ExecuteCapabilityAsync("work.execution.run",input);
        Assert.Equal("runtime.media.wait",result.FailureCode);
        var accepted=Assert.Single(requests);
        Assert.Equal(input.itemId,accepted.WorkItemId);
        Assert.Equal(new[]{reference,second},accepted.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        Assert.DoesNotContain("Internal task metadata",accepted.Input.GetProperty("prompt").GetString());
        Finish();
        var resumed=await new GenerativeArtistAgent().ExecuteCapabilityAsync(new AgentCapabilityRequest(
            accepted.Origin!.AssignmentWorkId!.Value,"work.execution.run",JsonSerializer.SerializeToElement(input)),
            platform.CreateContext(org.ToString()),default);
        var outcome=resumed.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Web)!;
        Assert.Equal(asset.ToString(),Assert.Single(outcome.Evidence).Value);
        Assert.Equal(accepted.IdempotencyKey,Assert.Single(requests).IdempotencyKey);
    }

    [Fact]
    public async Task Replacement_does_not_invent_an_unseen_pose_from_the_intake_draft()
    {
        const string brief="Replace the woman with the man in picture two. Keep the bicycle and background.";
        var input=Setup(brief,attached:true,extra:"identity.png");
        ReferenceCatalogue();
        var draft=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","intake-invented-cycling-pose.json"));
        var host=new AgentTestHost(new GenerativeArtistAgent { TestModel=()=>new Script("edit",fixture:draft) },
            platform,businessId:org.ToString());
        await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        var submitted=Assert.Single(requests).Input.GetProperty("prompt").GetString();
        Assert.Contains(brief,submitted);
        Assert.DoesNotContain("riding",submitted);
        Assert.DoesNotContain("seated",submitted);
    }

    [Theory]
    [InlineData("swap")]
    [InlineData("video")]
    [InlineData("duplicate")]
    [InlineData("endpoints")]
    [InlineData("too-many")]
    [InlineData("wrong-kind")]
    [InlineData("empty")]
    public async Task Project_reference_controls_validate_before_queueing(string mode)
    {
        Setup("Reference work");
        ReferenceCatalogue();
        var project=Guid.NewGuid();
        var ids=mode switch
        {
            "duplicate"=>new[]{asset,asset},
            "too-many"=>Enumerable.Range(1,5).Select(_=>Guid.NewGuid()).ToArray(),
            "empty"=>new[]{Guid.Empty},
            _=>new[]{reference,asset}
        };
        bool swap=mode=="swap";
        var command=new CreateArtRequest(project,"Use these two pictures.",swap || mode=="wrong-kind"?"image":"video",
            SourceAssetIds:ids,Technique:swap?"character-swap":"reference-video",
            Production:new([new()],FirstLast:mode=="endpoints"));
        var result=await Host("edit").ExecuteCapabilityAsync(GenerativeArtistAgent.CreateCapability,command);
        if (mode is not ("swap" or "video"))
        {
            Assert.False(result.Succeeded);
            Assert.Empty(requests);
            return;
        }
        Assert.True(result.Succeeded,result.Error);
        var request=Assert.Single(requests);
        Assert.Equal(project,request.WorkstreamId);
        Assert.Equal(ids,request.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        Assert.Equal(operation,request.Configuration.GetProperty("operationConfigurationId").GetGuid());
    }

    [Theory]
    [InlineData("animate")]
    [InlineData("edit")]
    public async Task Normal_edits_skip_a_dedicated_default(string action)
    {
        var input=Setup("Use this attachment.",attached:true);
        ReferenceCatalogue(ordinaryDefault:false);
        await Host(action).DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.Equal(org,Assert.Single(requests).Configuration.GetProperty("operationConfigurationId").GetGuid());
    }

    [Theory]
    [InlineData("character-swap",true)]
    [InlineData("character-swap",false)]
    [InlineData("reference-video",true)]
    [InlineData("reference-video",false)]
    public async Task Saved_identity_requires_approval_before_reference_work(string technique,bool approved)
    {
        var swap=technique=="character-swap";
        var input=Setup(swap?"Swap the character in the scene with character:pip":"Create a five-second video with character:pip",attached:swap);
        ReferenceCatalogue();
        var last=Guid.NewGuid();
        var current=new CommunicationMessage(message,2,chat,Guid.NewGuid(),"Owner","Human",input.Message,DateTimeOffset.UtcNow)
            { Attachments=swap?[Image(message)]:[] };
        var earlier=current with { Id=last,Sequence=1,Content="Original character",
            Attachments=[Image(last) with { MediaAssetId=asset,Sha256=RedHash }] };
        platform.RegisterCapability<JsonElement,CommunicationMessages>(CommunicationCapabilities.ChatRead,(_,_) =>
            Task.FromResult(new CommunicationMessages([earlier,current])));
        var row=new { origin=new { conversationId=chat }, status="Succeeded",
            assets=new[]{new { id=asset,approvedName=approved?"Pip":"",sha256=RedHash }} };
        platform.RegisterCapability<ReadMediaJobRequest,JsonElement>(PlatformCapabilities.MediaJobRead,(q,_) =>
            Task.FromResult(q.IdempotencyKey==null ? JsonSerializer.SerializeToElement(new[]{row}) :
                JsonSerializer.SerializeToElement(Array.Empty<MediaJob>(),Web)));
        var config=JsonSerializer.Serialize(new Dictionary<string,object> {
            ["character:pip"]=new { guidance="Preserve Pip's glasses.", references=new[]{new {name="Pip",role="identity",sha256=RedHash}} } });
        var host=await WithProfiles(config,configured:ReferenceHost(technique));
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        if (!approved) { Assert.Empty(requests); return; }
        var request=Assert.Single(requests);
        Assert.Equal(new[]{asset},request.Input.GetProperty("approvedReferenceIds").Deserialize<Guid[]>());
        Assert.Equal(swap?new[]{reference,asset}:new[]{asset},request.Input.GetProperty("sourceAssetIds").Deserialize<Guid[]>());
        Assert.Contains(swap?"Picture 2 supplies identity":"Picture 1 supplies identity",request.Input.GetProperty("prompt").GetString());
    }
}
