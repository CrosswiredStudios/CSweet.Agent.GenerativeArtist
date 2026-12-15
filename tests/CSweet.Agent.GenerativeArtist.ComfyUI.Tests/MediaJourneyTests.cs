using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

[Trait("Category", "AgentHarness")]
public partial class MediaJourneyTests
{
    private readonly Guid chat = Guid.NewGuid(), message = Guid.NewGuid(), reference = Guid.NewGuid(),
        provider = Guid.NewGuid(), operation = Guid.NewGuid(), org = Guid.NewGuid(), asset = Guid.NewGuid();
    private readonly AgentTestRuntime platform = new();
    private readonly List<RequestMediaJobRequest> requests = [];
    private readonly Dictionary<string, JsonElement> sends = [];
    private MediaJob? job;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private AgentTestHost Host(string action, bool live = false) => new(new GenerativeArtistAgent
    {
        TestModel = () => live ? TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient() : new Script(action)
    }, platform, businessId: org.ToString());

    private sealed class Script(string action, string? technique = null, string? fixture = null) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, fixture ?? JsonSerializer.Serialize(new
                { action, technique, prompt = "A cinematic lighthouse", negativePrompt = "", reply = "Which image?" }))));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }

    private sealed class IntakeTrace(IChatClient inner) : DelegatingChatClient(inner)
    {
        public string? Reply { get; private set; }
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages,options,cancellationToken);
            Reply = response.Text;
            return response;
        }
    }
    private sealed class RetainedPhotoClient(IChatClient model, string path) : DelegatingChatClient(model)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var supplied = messages.ToList();
            var parts = supplied.Last().Contents;
            var file = Assert.Single(parts.OfType<AgentMediaAssetReferenceContent>());
            parts[parts.IndexOf(file)] = new DataContent(await File.ReadAllBytesAsync(path,cancellationToken),"image/png");
            return await base.GetResponseAsync(supplied, options, cancellationToken);
        }
    }

    private sealed class VisionProbe(int expected = 1) : IChatClient
    {
        public AgentMediaReferenceContent[] Ordered { get; private set; } = [];
        public AgentMediaReferenceContent? Seen { get; private set; }
        public string? Answer { get; private set; }
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var supplied = messages.ToList();
            Ordered = supplied.SelectMany(m => m.Contents).OfType<AgentMediaReferenceContent>().ToArray();
            Assert.Equal(expected, Ordered.Length);
            Seen = Ordered[0];
            var video = Seen.ContentType.StartsWith("video/");
            if (Environment.GetEnvironmentVariable(video ? "KAI_VIDEO_FIXTURE" : "KAI_VISION_FIXTURE") is { Length: > 0 } file)
            {
                // Only the test transport resolves the reference. Production resolves it inside the authorized broker.
                var parts = supplied.Last().Contents;
                if (video)
                {
                    parts.Remove(Seen);
                    for (int i=0;i<6;i++)
                        parts.Add(new DataContent(await File.ReadAllBytesAsync(Path.Combine(file,$"{i}.jpg"),cancellationToken),"image/jpeg"));
                }
                else parts[parts.IndexOf(Seen)] = new DataContent(await File.ReadAllBytesAsync(file,cancellationToken),"image/png");
                if (expected == 2)
                {
                    var other = Path.Combine(Path.GetDirectoryName(file)!, "image-to-image.png");
                    parts[parts.IndexOf(Ordered[1])] = new DataContent(await File.ReadAllBytesAsync(other,cancellationToken),"image/png");
                }
                using var vision = TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient();
                var live = await vision.GetResponseAsync(supplied,options,cancellationToken);
                Answer = live.Text;
                return live;
            }
            Answer = expected == 2 ? "2 before 1 for morning light." : "The lighthouse has strong contrast.";
            return new ChatResponse(new ChatMessage(ChatRole.Assistant,Answer));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Clarification_from_intake_cannot_trigger_rendering_or_reference_disclosure()
    {
        var host = new AgentTestHost(new GenerativeArtistAgent { TestModel = () => new Script("clarify",fixture: File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures","intake-review-clarification.json"))) },
            platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,
            Setup("Review this image. Identify the main subject, then critique composition.",attached:true));
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Visual_review_uses_only_the_retained_attachment_and_submits_no_job()
    {
        var input = Setup("Review this image. Identify the main subject, then critique composition.",attached:true);
        var probe = new VisionProbe();
        IntakeTrace? trace = null;
        int step = 0;
        var host = new AgentTestHost(new GenerativeArtistAgent {
            TestModel = () => ++step == 1 ? Environment.GetEnvironmentVariable("KAI_LIVE") == "1" ?
                trace = new IntakeTrace(TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient()) : new Script("review") : probe
        }, platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        Assert.True(probe.Seen != null,trace?.Reply);
        Assert.Equal(message,probe.Seen?.MessageId);
        Assert.Equal(chat,probe.Seen?.ConversationId);
        Assert.Equal(input.Attachments.Single().Id,probe.Seen?.AttachmentId);
        Assert.Contains("lighthouse",probe.Answer,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Visual_review_uses_both_alternatives_in_order_without_a_render()
    {
        var input = Setup("Compare and rank these two images for a calm morning poster. Label them 1 and 2.",
            attached:true,extra:"other.png");
        var probe = new VisionProbe(2);
        int step = 0;
        var host = new AgentTestHost(new GenerativeArtistAgent {
            TestModel = () => ++step == 1 ? Environment.GetEnvironmentVariable("KAI_LIVE") == "1"
                ? TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient() : new Script("review") : probe
        }, platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        Assert.Equal(input.Attachments.Select(a=>a.Id),probe.Ordered.Select(a=>a.AttachmentId));
        Assert.All(probe.Ordered,a=>Assert.Equal(chat,a.ConversationId));
        Assert.Contains("1",probe.Answer);
        Assert.Contains("2",probe.Answer);
        Assert.Contains(probe.Answer!,platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta);
    }

    [Fact]
    public async Task Specialized_request_never_silently_uses_an_ordinary_workflow()
    {
        var input=Setup("Remove the background.",attached:true);
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>new Script("edit","remove-background")
        },platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData("Remove the background of this image.", "finish", "remove-background", "cutout", false)]
    [InlineData("Create a PNG of a red kettle on a transparent background.", "image", "transparent", "cutout", false)]
    [InlineData("Use AI to upscale this image 2x.", "edit", "upscale", "upscale2x", false)]
    [InlineData("AI upscale the previous image 4x.", "finish", "upscale", "upscale4x", true)]
    public async Task Image_tools_preserve_source_and_submit_once(string brief,string action,string technique,string tool,bool prior)
    {
        var create = action == "image";
        var input = Setup(brief, attached:!create && !prior, prior:prior, imageTools:true);
        var id = Guid.NewGuid();
        var host = Environment.GetEnvironmentVariable("KAI_LIVE") == "1" ? Host(action,true) :
            new AgentTestHost(new GenerativeArtistAgent { TestModel=()=>new Script(action,technique) },platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        Assert.True(result.Succeeded,result.Error);
        await Host(action).DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        var request = Assert.Single(requests);
        Assert.Equal(provider,request.ProviderInstallationId);
        var plan = request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(tool,plan.ImageTool);
        Assert.True(plan.LocalOnly);
        Assert.False(plan.Local);
        var export = Assert.Single(plan.Exports);
        Assert.Equal(1,export.Speed);
        if (create) Assert.Equal(MediaOperationTypeKeys.ImageGenerateV1,request.OperationTypeKey);
        else
        {
            Assert.Equal(reference,request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            Assert.Equal(MediaOperationTypeKeys.ImageEditV1,request.OperationTypeKey);
            Assert.Null(export.Width);
            Assert.Null(export.Height);
        }
    }

    [Theory]
    [InlineData("AI upscale 3x","upscale",false)]
    [InlineData("AI upscale 2x and 4x","upscale",false)]
    [InlineData("Remove background as JPEG","remove-background",false)]
    [InlineData("Remove background","remove-background",true)]
    public async Task Unsupported_image_tools_do_not_submit(string brief,string technique,bool video)
    {
        var input = Setup(brief,attached:true,video:video,imageTools:true);
        var host = new AgentTestHost(new GenerativeArtistAgent { TestModel=()=>new Script("edit",technique) },platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        Assert.Empty(sends); // No asynchronous delivery for a rejected turn.
        Assert.NotEmpty(platform.Progress);
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("different-chat")]
    [InlineData("ambiguous")]
    [InlineData("changed")]
    public async Task Named_reference_rechecks_approval_and_retained_attachment(string mode)
    {
        var input=Setup("Draw a harbor scene using reference \"Elena\".",prior:true);
        var key=Guid.NewGuid();
        var row=new { origin=new { conversationId=mode=="different-chat"?Guid.NewGuid():chat },status="Succeeded",
            assets=new[]{new { id=reference, approvedName="Elena",sha256=mode=="changed"?"other":"hash" }} };
        platform.RegisterCapability<ReadMediaJobRequest,JsonElement>(PlatformCapabilities.MediaJobRead,(q,_) =>
            Task.FromResult(q.IdempotencyKey==null ? JsonSerializer.SerializeToElement(mode=="ambiguous"?new[]{row,row}:new[]{row}) :
                JsonSerializer.SerializeToElement(job==null?Array.Empty<MediaJob>():new[]{job},Web)));
        var result=await Host("image",Environment.GetEnvironmentVariable("KAI_LIVE")=="1").DeliverEventAsync(CommunicationEvents.MessageReceived,input,key);
        Assert.True(result.Succeeded,result.Error);
        if(mode != "approved") { Assert.Empty(requests); return; }
        await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived,input,key);
        var accepted=Assert.Single(requests);
        Assert.Equal(MediaOperationTypeKeys.ImageEditV1,accepted.OperationTypeKey);
        Assert.Equal(reference,accepted.Input.GetProperty("approvedReferenceIds")[0].GetGuid());
        Assert.Equal(reference,accepted.Input.GetProperty("sourceAssetIds")[0].GetGuid());
    }

    [Fact]
    public async Task Explicit_outpaint_preserves_the_canvas_tool_when_intake_omits_the_technique()
    {
        var input=Setup("Outpaint both sides to extend the scene.",attached:true,imageTools:true);
        var delivery=Guid.NewGuid();
        var result=await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        Assert.True(result.Succeeded,result.Error);
        await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived,input,delivery);
        var request=Assert.Single(requests);
        Assert.Equal("outpaint",request.Input.GetProperty("production").GetProperty("imageTool").GetString());
        Assert.Equal(reference,request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
    }

    [Theory]
    [InlineData("inpaint","Inpaint the white area of the attached mask. Paint gold stars on the teapot.","edit-mask.png")]
    [InlineData("replace-background","Replace the background with a blue garden.",null)]
    [InlineData("outpaint","Outpaint both sides to extend the scene.",null)]
    [InlineData("reference","Combine these two images. Use image one for the subject, image two for the background.","scene.png")]
    public async Task Directed_edit_uses_supported_operation_once(string tool,string brief,string? extra)
    {
        var input=Setup(brief,attached:true,imageTools:true,extra:extra);
        var id=Guid.NewGuid();
        var host=Environment.GetEnvironmentVariable("KAI_LIVE")=="1"? Host("edit",true) :
            new AgentTestHost(new GenerativeArtistAgent { TestModel=()=>new Script("edit",tool) },platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        Assert.True(result.Succeeded,result.Error);
        await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        var req=Assert.Single(requests);
        Assert.Equal(tool,req.Input.GetProperty("production").GetProperty("imageTool").GetString());
        Assert.Equal(reference,req.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        Assert.Equal(tool=="reference"?2:1,req.Input.GetProperty("sourceAssetIds").GetArrayLength());
        if(tool=="inpaint") Assert.Equal(asset,req.Input.GetProperty("maskAssetId").GetGuid());
        Assert.Equal(operation,req.Configuration.GetProperty("operationConfigurationId").GetGuid());
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("different-requester")]
    [InlineData("different-author")]
    [InlineData("modified")]
    [InlineData("long")]
    [InlineData("continuous")]
    public async Task Storyboard_waits_for_approval_before_one_sequence(string mode)
    {
        var actor=Guid.NewGuid();
        var human=Guid.NewGuid();
        var input=Setup(mode=="long" ? "Storyboard a continuous 120-second video in twelve shots about a yellow paper plane." : mode=="continuous" ? "Storyboard a continuous 6-second video in two shots about a paper plane in a library." : "Storyboard a 6-second video in two shots about a yellow paper plane in a library.");
        var original=new CommunicationMessage(message,1,chat,human,"Owner","Human",input.Message,DateTimeOffset.UtcNow);
        List<CommunicationMessage> history=[original];
        platform.RegisterCapability<JsonElement,CommunicationMessages>(CommunicationCapabilities.ChatRead,(_,_) =>
            Task.FromResult(new CommunicationMessages(history)));
        AgentTestHost NewHost()=>new(new GenerativeArtistAgent {
            TestModel=()=> Environment.GetEnvironmentVariable("KAI_LIVE")=="1" && mode is "approved" or "continuous" ?
                TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient() :
                new Script("reply",fixture: mode == "long" ? JsonSerializer.Serialize(new { shots = Enumerable.Range(1,12).Select(i=>$"Plane at window {i}.") }) :
                    """{"shots":["Paper plane enters the library.","Paper plane lands."]}""")
        },platform,new AgentIdentity(actor.ToString(),"Kai",null,null,null,[],null,null,null),businessId:org.ToString());
        var first=await NewHost().DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(first.Succeeded,first.Error);
        Assert.Empty(requests);
        var board=platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta;
        Assert.StartsWith("AI-generated storyboard",board);
        var approval="Approve storyboard "+board.Split(' ').Last();
        history.Add(original with { Id=Guid.NewGuid(),Sequence=2,SenderOrganizationUserId=mode=="different-author"?Guid.NewGuid():actor,
            Content=mode=="modified"?board.Replace("1. ","1. Extra content "):board });
        var approve=original with { Id=Guid.NewGuid(),Sequence=3,SenderOrganizationUserId=mode=="different-requester"?Guid.NewGuid():human,Content=approval };
        history.Add(approve);
        var decision=input with { Message=approval,MessageId=approve.Id,TurnId=Guid.NewGuid() };
        var delivery=Guid.NewGuid();
        var second=await NewHost().DeliverEventAsync(CommunicationEvents.MessageReceived,decision,delivery);
        Assert.True(second.Succeeded,second.Error);
        await NewHost().DeliverEventAsync(CommunicationEvents.MessageReceived,decision,delivery);
        if(mode is not ("approved" or "continuous" or "long")){Assert.Empty(requests);return;}
        var req=Assert.Single(requests);
        var plan=req.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(mode=="long" ? 12 : 2,plan.Shots!.Count);
        Assert.Equal(mode is "continuous" or "long",plan.ContinuousShots);
        Assert.Equal(mode=="long" ? 10 : 3,plan.ShotSeconds);
        Assert.Equal(mode=="long" ? 120 : 6,plan.Exports.Single().Seconds);
        if (mode=="long") Assert.Equal("Plane at window 12.", plan.Shots[11]);
        Assert.True(plan.LocalOnly);
        Assert.Equal(approve.Id,req.Origin!.MessageId);
        Assert.All(plan.Shots,shot=>Assert.Contains(shot,board));
    }

    [Theory]
    [InlineData("animate","first-last","Animate between the first image as the first frame and the second image as the last frame.",false)]
    [InlineData("video","soundtrack","Create a video of gentle surf with a generated soundtrack of waves and gulls.",false)]
    [InlineData("finish","captions","Add caption 0-2 \u0022The shore\u0022 and caption 2-4 \u0022Morning\u0022 to this video.",true)]
    public async Task Video_direction_queues_verified_timing_and_inputs(string action,string technique,string brief,bool clip)
    {
        var input=Setup(brief,attached:clip,video:clip,extra:technique=="first-last"?"end.png":null);
        var host=Environment.GetEnvironmentVariable("KAI_LIVE")=="1"?Host(action,true):
            new AgentTestHost(new GenerativeArtistAgent{TestModel=()=>new Script(action,technique)},platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var req=Assert.Single(requests);
        var plan=req.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(clip,plan.Local);
        Assert.Equal(technique=="first-last",plan.FirstLast);
        Assert.Equal(technique=="soundtrack",plan.GenerateAudio);
        if (clip) Assert.Equal("Morning",plan.Captions![1].Text);
        if (plan.FirstLast) Assert.Equal(asset,req.Input.GetProperty("sourceAssetIds")[1].GetGuid());
    }

    [Fact]
    public async Task Render_estimate_uses_selected_rates_without_submission()
    {
        var input=Setup("Estimate only: Create two variations of a lighthouse image.");
        var result=await Host("image",Environment.GetEnvironmentVariable("KAI_LIVE")=="1")
            .DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Empty(requests);
        var answer=platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta;
        Assert.Contains("USD 0.40",answer);
        Assert.Contains("50 s",answer);
        Assert.Contains("No job submitted",answer);
    }

    [Theory]
    [InlineData("pose","Use this strict pose map to create an image of a ballet dancer in blue.")]
    [InlineData("depth","Edit this depth map into an image of a snowy mountain, with exact depth map control.")]
    [InlineData("music","Create a short video of a pianist with a dedicated orchestral score. audio:music")]
    [InlineData("sfx","Create a five second video of thunder with synchronized sound effects. audio:sfx")]
    [InlineData("voiceover","Generate a narrated video of a harbor. Voiceover says \"Hello, sailors\". audio:voiceover")]
    public async Task Dedicated_workflow_binds_tag_and_authorized_source(string tag,string brief)
    {
        var edit=tag is "pose" or "depth";
        var input=Setup(brief,attached:edit,operationName:"Studio ["+tag+"]");
        var result=await Host(edit?"edit":"video",Environment.GetEnvironmentVariable("KAI_LIVE")=="1")
            .DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var req=Assert.Single(requests);
        Assert.Equal(provider,req.ProviderInstallationId);
        Assert.Equal(edit ? "media.image.edit.v1" : "media.video.generate.v1", req.OperationTypeKey);
        if (edit) Assert.Equal(reference,req.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        else
        {
            Assert.True(req.Input.GetProperty("production").GetProperty("localOnly").GetBoolean());
            Assert.True(req.Input.GetProperty("production").GetProperty("generateAudio").GetBoolean());
        }
    }

    [Fact]
    public async Task Dedicated_audio_never_falls_back_to_unrelated_video()
    {
        var input=Setup("Create a narrated film. audio:voiceover");
        await Host("video").DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.Empty(requests);
        Assert.Contains("[voiceover]",platform.Progress.Last().Deserialize<AgentTurnStreamEvent>(Web)!.Delta);
    }

    private CommunicationAttachment Image(Guid id) => new(Guid.NewGuid(), id, "source.png", "image/png", 12, "hash")
        { MediaAssetId = reference };
    private CommunicationMessageReceivedEvent Setup(string text, bool attached = false, bool prior = false, bool video = false, bool motionSupport = true, bool imageTools = false, string? extra = null, string operationName = "local", bool titleBands = true)
    {
        var last = Guid.NewGuid();
        var current = new CommunicationMessage(message, 2, chat, Guid.NewGuid(), "Owner", "Human", text, DateTimeOffset.UtcNow)
            { Attachments = attached ? [video ? Image(message) with { ContentType = "video/mp4", FileName = "source.mp4" } : Image(message)] : [] };
        if (extra!=null) current=current with { Attachments=[Image(message),Image(message) with { MediaAssetId=asset,FileName=extra }] };
        var previous = current with { Id = last, Sequence = 1, Content = "A lighthouse by the ocean", Attachments = [Image(last)] };
        platform.RegisterCapability<JsonElement, CommunicationMessages>(CommunicationCapabilities.ChatRead, (_, _) =>
            Task.FromResult(new CommunicationMessages(prior ? [previous, current] : [current])));
        platform.RegisterCapability<ReadMediaProviderCatalogRequest, MediaProviderSummary[]>(PlatformCapabilities.MediaProviderCatalogRead, (q, _) =>
        {
            var kind = q.OperationTypeKeys!.Single();
            return Task.FromResult(new MediaProviderSummary[] {
                new(Guid.Empty, "other", "1", [kind], JsonSerializer.SerializeToElement(new Dictionary<string,object> { ["media.production.v1"] = new { localProvider = true, videoMotion = motionSupport, titleBands, imageTools, timedCaptions=true, motionOperations=new[]{operation}, sequenceOperations=new[]{operation}, continuousOperations=new[]{operation}, renderEstimates=new[]{new { id=operation, usdPerRender=.2m, secondsPerRender=25, maxRenders=12 }}, referenceOperations=imageTools ? new[]{operation} : Array.Empty<Guid>() } }), true),
                new(provider, "core.media-provider.comfyuilocal", "1", [kind], JsonSerializer.SerializeToElement(new Dictionary<string,object> { ["media.production.v1"] = new { localProvider = true, videoMotion = motionSupport, titleBands, imageTools, timedCaptions=true, motionOperations=new[]{operation}, sequenceOperations=new[]{operation}, continuousOperations=new[]{operation}, renderEstimates=new[]{new { id=operation, usdPerRender=.2m, secondsPerRender=25, maxRenders=12 }}, referenceOperations=imageTools ? new[]{operation} : Array.Empty<Guid>() } }), true)
                { Operations = [new(operation, operationName, kind, true)] } });
        });
        platform.RegisterCapability<ReadMediaJobRequest, MediaJob[]>(PlatformCapabilities.MediaJobRead, (q, _) =>
            Task.FromResult<MediaJob[]>(job == null || q.JobId.HasValue && q.JobId != job.Id ||
                q.IdempotencyKey != null && requests.Single().IdempotencyKey != q.IdempotencyKey ? [] : [job]));
        platform.RegisterCapability<RequestMediaJobRequest, MediaJob>(PlatformCapabilities.MediaJobRequest, (q, _) =>
        {
            requests.Add(q);
            job = new(Guid.NewGuid(), q.WorkstreamId, q.WorkItemId, q.ProviderInstallationId, q.OperationTypeKey, "Queued", [],
                null, null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { Origin = q.Origin };
            return Task.FromResult(job);
        });
        platform.RegisterCapability<JsonElement, CommunicationMessage>(CommunicationCapabilities.MessageSend, (q, _) =>
        {
            Assert.Equal(chat, q.GetProperty("chatId").GetGuid());
            sends.TryAdd(q.GetProperty("idempotencyKey").GetString()!, q);
            return Task.FromResult(current with { Id = Guid.NewGuid() });
        });
        return new(provider, chat.ToString(), "owner", text, null, Guid.NewGuid(), 1, message)
            { Attachments = current.Attachments };
    }

    [Theory]
    [InlineData("image", "Create an 800x600 painting of a harbor. Start in 2 hours.", false, 800, 600, 1)]
    [InlineData("image", "Generate a 1920x1080 image of an island", false, 1920, 1080, 1)]
    [InlineData("image", "Create four variations of a YouTube thumbnail with seed 54", false, 1280, 720, 4)]
    [InlineData("finish", "Crop this image to 800 x 800", false, 800, 800, 1)]
    [InlineData("finish", "Trim this video from 2 to 5 seconds and resize to 320x180 at 30 fps", true, 320, 180, 1)]
    [InlineData("finish", "Get the last frame as a 512x512 PNG", true, 512, 512, 1)]
    [InlineData("finish", "Export 640x480 and 1280x720", false, 640, 480, 1)]
    public async Task Production_request_preserves_exact_delivery_specs_across_restart(
        string action,string brief,bool video,int width,int height,int variants)
    {
        var input = Setup(brief, action == "finish", video: video);
        var id = Guid.NewGuid();
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var first = await Host(action,live).DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        Assert.True(first.Succeeded,first.Error);
        await Host(action).DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        var request = Assert.Single(requests);
        var plan = request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(action == "finish",plan.Local);
        Assert.Equal(width,plan.Exports[0].Width);
        Assert.Equal(height,plan.Exports[0].Height);
        Assert.Equal(variants,plan.Variants);
        Assert.Equal(brief.Contains("2 hours") ? 120 : 0,plan.DelayMinutes);
        if (variants == 4) Assert.Equal(54,request.Input.GetProperty("seed").GetInt32());
        if (plan.Local) Assert.Equal(reference, request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        if (brief.StartsWith("Trim"))
        {
            Assert.Equal(2,plan.Exports[0].Start);
            Assert.Equal(3,plan.Exports[0].Seconds);
            Assert.Equal(30,plan.Exports[0].Fps);
        }
        if (brief.StartsWith("Get")) Assert.Equal("last",plan.Exports[0].Frame);
        if (brief.StartsWith("Export")) Assert.Equal(2,plan.Exports.Count);
    }

    [Fact]
    public async Task Extension_uses_one_existing_video_and_the_image_conditioned_workflow()
    {
        var input = Setup("Extend this clip by 5 seconds with a slow pan", true, video:true);
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var host = new AgentTestHost(new GenerativeArtistAgent {
            TestModel = () => live ? TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient() :
                new Script("animate", "extend") },platform,businessId:org.ToString());
        var result = await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,Guid.NewGuid());
        Assert.True(result.Succeeded,result.Error);
        var request=Assert.Single(requests);
        Assert.Equal("media.video.edit.v1",request.OperationTypeKey);
        Assert.Equal(reference,request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        var plan=request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.False(plan.Local);
        Assert.Equal("extend",plan.Combine);
        Assert.Equal(5,Assert.Single(plan.Exports).Seconds);
    }

    [Theory]
    [InlineData("Create a painting. Start in 25 hours.")]
    [InlineData("Generate a 50000x50000 image")]
    [InlineData("Give me 5 variations of a lighthouse")]
    [InlineData("Make a 0:2 image")]
    public async Task Invalid_production_request_never_submits(string brief)
    {
        var delivery = await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived,Setup(brief));
        Assert.True(delivery.Succeeded,delivery.Error);
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unauthorized_conversation_or_asset_cannot_queue(bool denied)
    {
        var input = Setup("Edit this image", attached: true);
        platform.RegisterCapability<JsonElement, CommunicationMessages>(CommunicationCapabilities.ChatRead,
            (_, _) => denied
                ? throw new PlatformCapabilityException(CommunicationCapabilities.ChatRead,
                    PlatformCapabilityErrorCode.Denied, "Access revoked")
                : Task.FromResult(new CommunicationMessages([])));
        var delivery = await Host("edit").DeliverEventAsync(CommunicationEvents.MessageReceived, input);
        Assert.True(delivery.Succeeded, delivery.Error);
        Assert.Empty(requests);
        Assert.Empty(sends);
    }

    [Fact]
    public async Task Production_review_reads_authorized_output_before_delivery()
    {
        var input=Setup("Create a lighthouse in production quality.");
        await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Finish();
        platform.RegisterCapability<ReferenceMediaAssetRequest, MediaAssetReference>(PlatformCapabilities.MediaAssetReference,
            (q,_) => {
                Assert.Equal(asset,q.AssetId);
                Assert.Equal("media.visual-review.v1",q.PurposeTypeKey);
                return Task.FromResult(new MediaAssetReference(asset,Guid.Empty,q.PurposeTypeKey,"image/png",
                    "digest",125,"test-reference",DateTimeOffset.UtcNow.AddMinutes(1)));
            });
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>new Script("review",fixture:"""{"findings":"The lighthouse is clear.","correction":""}""")
        },platform,businessId:org.ToString());
        var wake=new { aggregateId=job!.Id,aggregateType="MediaJob" };
        var delivery=await host.DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1,wake);
        Assert.True(delivery.Succeeded,delivery.Error);
        Assert.Contains("The lighthouse is clear.",Assert.Single(sends).Value.GetProperty("content").GetString());
        Assert.Single(requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Production_correction_survives_redelivery_without_a_third_render(bool transparent)
    {
        var photo = Environment.GetEnvironmentVariable("KAI_VISION_FIXTURE");
        var inspectLive = !transparent && Environment.GetEnvironmentVariable("KAI_LIVE") == "1" &&
            !string.IsNullOrEmpty(photo);
        // The live fixture is a real lighthouse. Give the reviewer a deliberately incompatible brief.
        var input=Setup((inspectLive ? "Make a close-up photo of a yellow school bus in a desert in production quality"
            : "Make a lighthouse in production quality") + (transparent ? " on a transparent background" : "") +
            ". Allow one correction.",imageTools:transparent);
        var first = new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>new Script("image",transparent ? "transparent" : null)
        },platform,businessId:org.ToString());
        await first.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Finish();
        var original=job!;
        var jobs=new Dictionary<string,MediaJob>{{requests.Single().IdempotencyKey,original}};
        platform.RegisterCapability<ReadMediaJobRequest,MediaJob[]>(PlatformCapabilities.MediaJobRead,
            (q,_)=>Task.FromResult(jobs.Where(kv=>q.JobId == kv.Value.Id || kv.Key == q.IdempotencyKey).Select(kv=>kv.Value).ToArray()));
        platform.RegisterCapability<RequestMediaJobRequest, MediaJob>(PlatformCapabilities.MediaJobRequest, (r,_) =>
        {
            requests.Add(r);
            if (inspectLive) Assert.Contains("bus",r.Input.GetProperty("prompt").GetString()!,StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original.Origin,r.Origin);
            Assert.True(r.Input.GetProperty("production").GetProperty("localOnly").GetBoolean());
            if (transparent) Assert.Equal("cutout",r.Input.GetProperty("production").GetProperty("imageTool").GetString());
            jobs.Add(r.IdempotencyKey,original with { Id=Guid.NewGuid() });
            return Task.FromResult(jobs[r.IdempotencyKey]);
        });
        platform.RegisterCapability<ReferenceMediaAssetRequest, MediaAssetReference>(PlatformCapabilities.MediaAssetReference,
            (q,_)=>Task.FromResult(new MediaAssetReference(asset,Guid.Empty,q.PurposeTypeKey,"image/png",
                    "digest",125,"test-reference",DateTimeOffset.UtcNow.AddMinutes(1))));
        async Task Wake(MediaJob retained)
        {
            var host=new AgentTestHost(new GenerativeArtistAgent {
                TestModel=()=>inspectLive
                    ? new RetainedPhotoClient(TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient(),photo!)
                    : new Script("review",fixture:"""{"findings":"Missing the lighthouse.","correction":"Center the lighthouse."}""")
            },platform,businessId:org.ToString());
            var delivery=await host.DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1,
                new { aggregateId=retained.Id,aggregateType="MediaJob" });
            Assert.True(delivery.Succeeded,delivery.Error);
        }
        await Wake(original);
        await Wake(original);
        Assert.Equal(2,jobs.Count);
        var correction=jobs.Values.Single(j=>j.Id!=original.Id);
        await Wake(correction);
        await Wake(correction);
        Assert.Equal(2,requests.Count);
        Assert.Equal(2,sends.Count);
        Assert.Single(sends.Values,x=>x.TryGetProperty("attachmentMediaAssetIds",out var ids) &&
            ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength()>0);
    }

    private static bool MatchesLighthouse(IReadOnlyList<SubjectPoint> path) =>
        path.Count==6 && path.All(p=>p.X is >=.15 and <=.34 && p.Y is >=.2 and <=.7);

    [Fact]
    public void Lighthouse_framing_check_detects_the_contact_sheet_coordinate_error()
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","contact-sheet-offsets.json")));
        var points=fixture.RootElement.GetProperty("positions").Deserialize<SubjectPoint[]>(Web)!;
        Assert.False(MatchesLighthouse(points));
    }

    [Fact]
    public async Task Following_crop_uses_authorized_samples_and_reuses_job_on_restart()
    {
        var input=Setup("Crop this video to 540x960 and follow the lighthouse.",attached:true,video:true);
        bool live = Environment.GetEnvironmentVariable("KAI_LIVE")=="1" &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KAI_VIDEO_FIXTURE"));
        var probe = new VisionProbe();
        const string sample = """
            {"positions":[{"x":0.25,"y":0.5},{"x":0.35,"y":0.5},{"x":0.45,"y":0.5},
            {"x":0.55,"y":0.5},{"x":0.65,"y":0.5},{"x":0.75,"y":0.5}]}
            """;
        int step=0;
        var id=Guid.NewGuid();
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>++step==1 ? live ? TestModelEndpoint.FromEnvironment("CSWEET_TEST_MODEL")!.CreateChatClient() :
                new Script("finish","tracking") : live ? probe : new Script("review",fixture:sample)
        },platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        Assert.True(result.Succeeded,result.Error);
        if (live) Assert.Equal(input.Attachments.Single().Id,probe.Seen?.AttachmentId);
        Assert.True(requests.Count>0,probe.Answer);
        await Host("finish").DeliverEventAsync(CommunicationEvents.MessageReceived,input,id);
        var q=Assert.Single(requests);
        Assert.Equal("media.video.edit.v1",q.OperationTypeKey);
        Assert.Equal(reference,q.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        var plan=q.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(plan.Local);
        var export=Assert.Single(plan.Exports);
        Assert.Equal(540,export.Width);
        Assert.Equal(960,export.Height);
        Assert.Equal(6,export.SubjectPath!.Count);
        if (!live) Assert.Equal(.75,export.SubjectPath[5].X);
        else
        {
            // The retained lighthouse is near the left quarter in all six frames.
            Assert.True(MatchesLighthouse(export.SubjectPath),probe.Answer);
        }
        if (live && Environment.GetEnvironmentVariable("KAI_MOTION_PLAN") is { Length: > 0 } file)
            await File.WriteAllTextAsync(file,JsonSerializer.Serialize(plan,Web));
    }

    [Fact]
    public async Task Stabilizing_existing_clip_is_local_without_sizing_or_vision()
    {
        var input=Setup("Stabilize this video.",attached:true,video:true);
        var result=await Host("finish",Environment.GetEnvironmentVariable("KAI_LIVE")=="1")
            .DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var plan=Assert.Single(requests).Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(plan.Local);
        Assert.True(Assert.Single(plan.Exports).Stabilize);
    }

    [Theory]
    [InlineData(false,"{}")]
    [InlineData(true,"{\"positions\":[]}")]
    [InlineData(true,"{\"positions\":[{\"x\":5}]}")]
    public async Task Following_crop_stops_if_unavailable_or_ambiguous(bool supported,string answer)
    {
        var input=Setup("Crop this video to 540x960 and follow the subject.",attached:true,video:true,motionSupport:supported);
        int step=0;
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>++step==1 ? new Script("finish","tracking") : new Script("review",fixture:answer)
        },platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        Assert.Equal(supported?2:1,step);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Smart_crop_uses_vision_for_framing_and_code_for_size()
    {
        var input=Setup("Smart crop this to 540x960 and keep the lighthouse visible.",attached:true);
        int step=0;
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=>++step==1 ? new Script("finish") : new Script("review",
                fixture:"""{"horizontal":"right","vertical":"top"}""")
        },platform,businessId:org.ToString());
        var result=await host.DeliverEventAsync(CommunicationEvents.MessageReceived,input);
        Assert.True(result.Succeeded,result.Error);
        var p=Assert.Single(requests).Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.True(p.Local);
        var e=Assert.Single(p.Exports);
        Assert.Equal(540,e.Width);
        Assert.Equal(960,e.Height);
        Assert.Equal(1,e.AnchorX);
        Assert.Equal(0,e.AnchorY);
    }

    private void Finish(string status = "Succeeded")
    {
        bool video = job!.OperationTypeKey.Contains("video");
        job = job with { Status = status, Assets = status != "Succeeded" ? [] :
            [new(asset, video ? "result.mp4" : "result.png", video ? "video/mp4" : "image/png", 125, "digest", 512, 512, video ? 5 : null)] };
    }

    [Theory]
    [InlineData("image", "Create a cinematic image of a lighthouse overlooking a stormy ocean at sunset.", "media.image.generate.v1")]
    [InlineData("edit", "Change the scene to a calm morning with warm sunlight.", "media.image.edit.v1")]
    [InlineData("video", "Create a new five-second video of a paper airplane flying through a sunlit library.", "media.video.generate.v1")]
    [InlineData("animate", "Animate that image into a five-second video with waves moving and a slow camera push.", "media.video.edit.v1")]
    public async Task Chat_restarts_and_delivers_once(string action, string text, string kind)
    {
        var input = Setup(text, action == "edit", action == "animate" || action == "video");
        var id = Guid.NewGuid();
        var live = Environment.GetEnvironmentVariable("KAI_LIVE") == "1";
        var first = await Host(action, live).DeliverEventAsync(CommunicationEvents.MessageReceived, input, id);
        Assert.True(first.Succeeded, first.Error);
        await Host(action, live).DeliverEventAsync(CommunicationEvents.MessageReceived, input, id);
        var request = Assert.Single(requests);
        Assert.Equal(Guid.Empty, request.WorkstreamId);
        Assert.Equal(message, request.Origin!.MessageId);
        Assert.Equal(provider, request.ProviderInstallationId);
        Assert.Equal(operation, request.Configuration.GetProperty("operationConfigurationId").GetGuid());
        Assert.Equal(kind, request.OperationTypeKey);
        if (kind.Contains("edit")) Assert.Equal(reference, request.Input.GetProperty("sourceAssetIds")[0].GetGuid());
        if (kind.Contains("video")) Assert.Equal(5, request.Input.GetProperty("durationSeconds").GetDouble());
        var wake = new { aggregateId = job!.Id, aggregateType = "MediaJob", metadata = new { status = "Failed" } };
        await Host(action).DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1, wake);
        Assert.Empty(sends);
        Finish();
        var completed = Guid.NewGuid();
        await Host(action).DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1, wake, completed);
        await Host(action).DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1, wake, completed);
        var result = Assert.Single(sends).Value;
        Assert.Equal(asset, result.GetProperty("attachmentMediaAssetIds")[0].GetGuid());
        Assert.Contains("AI", result.GetProperty("content").GetString());
    }

    [Theory]
    [InlineData("image","Create a campaign image of a lighthouse. profile:marketing preset:social-pack","central square",1080,1080,3)]
    [InlineData("image","Draw an original apple icon. profile:game preset:icon-pack","silhouette",1024,1024,3)]
    [InlineData("image","Create a bright harbor illustration. profile:youtube preset:thumbnail","headline",1280,720,1)]
    [InlineData("image","Generate a photo of a modern living room. profile:real-estate preset:listing","proportions",1600,1200,1)]
    public async Task Creative_pack_applies_direction_and_sizes_once(string action,string brief,string cue,int w,int h,int count)
    {
        var input=Setup(brief);
        var key=Guid.NewGuid();
        await Host(action,Environment.GetEnvironmentVariable("KAI_LIVE")=="1").DeliverEventAsync(CommunicationEvents.MessageReceived,input,key);
        await Host(action).DeliverEventAsync(CommunicationEvents.MessageReceived,input,key);
        var request=Assert.Single(requests);
        Assert.Contains(cue,request.Input.GetProperty("prompt").GetString());
        var plan=request.Input.GetProperty("production").Deserialize<MediaProduction>(Web)!;
        Assert.Equal(count,plan.Exports.Count);
        Assert.Equal(w,plan.Exports[0].Width);
        Assert.Equal(h,plan.Exports[0].Height);
        Assert.Equal(1,plan.Variants);
    }

    [Theory]
    [InlineData("Failed",null,"failed")]
    [InlineData("Canceled",null,"canceled")]
    [InlineData("Failed","gpu_memory","GPU memory")]
    [InlineData("Failed","gpu_busy","queue is busy")]
    public async Task Recovery_reports_terminal_failure_without_files(string status,string? code,string message)
    {
        await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived, Setup("Draw a house"));
        Finish(status);
        job=job! with { ErrorCode=code };
        platform.RegisterCapability<JsonElement, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
            (_, _) => Task.FromResult(new PersonalTodoClaim(null)));
        await Host("image").DeliverEventAsync(AgentAttentionEvents.ReviewDue, new { });
        Assert.Contains(message,Assert.Single(sends).Value.GetProperty("content").GetString());
        Assert.Equal(0, Assert.Single(sends).Value.GetProperty("attachmentMediaAssetIds").GetArrayLength());
    }

    [Theory]
    [InlineData("clarify")]
    [InlineData("animate")]
    [InlineData("reply")]
    public async Task Missing_information_or_discussion_does_not_render(string action)
    {
        await Host(action).DeliverEventAsync(CommunicationEvents.MessageReceived, Setup("What about that?"));
        Assert.Empty(requests);
        Assert.Contains(platform.Progress, x => x.ToString().Contains("final", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Delegation_accepts_then_reports_its_actual_media()
    {
        var input = Setup("Create an image of a lighthouse.");
        var snapshot = JsonSerializer.Deserialize<DelegationSnapshot>(JsonSerializer.Serialize(new
        {
            id = Guid.NewGuid(), revision = 1, status = "AwaitingAcknowledgement", instruction = input.Message,
            recipientConversationId = chat, recipientMessageId = message, recipientId = Guid.NewGuid()
        }), Web)!;
        var reports = new List<string>();
        platform.RegisterCapability<JsonElement, object>(DelegationCapabilities.Create, (_, _) => throw new InvalidOperationException());
        platform.RegisterCapability<JsonElement, JsonElement>(PlatformCapabilities.LlmChatStream, (_, _) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new { text = JsonSerializer.Serialize(
                new DelegationIntent("Other", null, null, null, null), Web), role = "assistant" })));
        platform.RegisterCapability<ReadDelegationRequest, DelegationSnapshot[]>(DelegationCapabilities.Read,
            (_, _) => Task.FromResult(new[] { snapshot }));
        platform.RegisterCapability<DelegationResponseRequest, DelegationSnapshot>(DelegationCapabilities.Respond,
            (r, _) =>
            {
                Assert.Equal(snapshot.Id, r.DelegationId);
                reports.Add(r.Disposition);
                snapshot = snapshot with { Revision = snapshot.Revision + 1, ExecutionMessageId = message,
                    Status = r.Disposition == "Completed" ? "Completed" : "Active" };
                return Task.FromResult(snapshot);
            });
        await Host("image").DeliverEventAsync(DelegationCapabilities.Received, new DelegationWake(snapshot.Id));
        Assert.Equal(["Accepted"], reports);
        await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived, input);
        Assert.Equal(snapshot.Id, Assert.Single(requests).Origin!.DelegationId);
        Assert.Equal(["Accepted", "Progress"], reports);
        Finish();
        var wake = new { aggregateId = job!.Id, aggregateType = "MediaJob", metadata = new { } };
        await Host("image").DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1, wake);
        await Host("image").DeliverEventAsync(WorkstreamEventNames.MediaJobCompletedV1, wake);
        Assert.Equal(["Accepted", "Progress", "Completed"], reports);
        Assert.Single(sends);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assigned_review_never_renders_and_checks_project_grants(bool accessible)
    {
        Setup("Review a lighthouse");
        var project = Guid.NewGuid();
        var input = new { organizationId=org, scope=WorkExecutionScopes.Task, sprintId=Guid.NewGuid(),
            sprintExecutionId=Guid.NewGuid(),policyRevisionId=Guid.NewGuid(),workstreamId=project,itemId=Guid.NewGuid(),
            stageExecutionId=Guid.NewGuid(),attemptId=Guid.NewGuid(),deadline=DateTimeOffset.UtcNow.AddHours(1),
            item=new { title="Review lighthouse" },instructions="Review this image",
            evidence=new[] {new WorkExecutionEvidence("media-asset","Lighthouse",asset.ToString(),"image/png")},
            permittedOutcomes=new[]{"completed"} };
        platform.RegisterCapability<ReferenceMediaAssetRequest,MediaAssetReference>(PlatformCapabilities.MediaAssetReference,
            (q,_)=>{
                Assert.Equal(project,q.WorkstreamId);
                Assert.Equal(asset,q.AssetId);
                return Task.FromResult(new MediaAssetReference(asset,accessible?project:Guid.NewGuid(),q.PurposeTypeKey,
                    "image/png","digest",125,"test-reference",DateTimeOffset.UtcNow.AddMinutes(1)));
            });
        var calls=0;
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=> ++calls==1 ? new Script("review") :
                new Script("review",fixture:"""{"findings":"The lighthouse is clear.","correction":""}""")
        },platform,businessId:org.ToString());
        var result=await host.ExecuteCapabilityAsync("work.execution.run",input);
        var outcome=result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Web)!;
        Assert.Equal(accessible?WorkExecutionDispositions.Completed:WorkExecutionDispositions.Blocked,outcome.Disposition);
        if (accessible) Assert.Equal(asset.ToString(),Assert.Single(outcome.Evidence).Value);
        Assert.Equal(accessible?2:1,calls);
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assigned_following_crop_requires_current_project_video_grant(bool accessible)
    {
        Setup("Crop this video");
        var project=Guid.NewGuid();
        var input=new { organizationId=org,scope=WorkExecutionScopes.Task,sprintId=Guid.NewGuid(),
            sprintExecutionId=Guid.NewGuid(),policyRevisionId=Guid.NewGuid(),workstreamId=project,itemId=Guid.NewGuid(),
            stageExecutionId=Guid.NewGuid(),attemptId=Guid.NewGuid(),deadline=DateTimeOffset.UtcNow.AddHours(1),
            item=new {title="Crop"},instructions="Crop to 320x560 and follow the runner.",
            evidence=new[] { new WorkExecutionEvidence("media-asset","Runner",asset.ToString(),"video/mp4") },
            permittedOutcomes=new[]{"completed"} };
        platform.RegisterCapability<ReferenceMediaAssetRequest,MediaAssetReference>(PlatformCapabilities.MediaAssetReference,
            (q,_)=>{
                Assert.Equal(project,q.WorkstreamId);
                Assert.Equal(asset,q.AssetId);
                return Task.FromResult(new MediaAssetReference(asset,project,q.PurposeTypeKey,"video/mp4",
                    "digest",125,"test-reference",DateTimeOffset.UtcNow.AddMinutes(accessible?1:-1)));
            });
        int calls=0;
        var host=new AgentTestHost(new GenerativeArtistAgent {
            TestModel=()=> ++calls==1 ? new Script("finish","tracking") :
                new Script("review",fixture:JsonSerializer.Serialize(new {
                    positions=Enumerable.Repeat(new { x=.5,y=.25 },6) }))
        },platform,businessId:org.ToString());
        var result=await host.ExecuteCapabilityAsync("work.execution.run",input);
        if (accessible)
        {
            Assert.Equal("runtime.media.wait",result.FailureCode);
            var q=Assert.Single(requests);
            Assert.Equal(project,q.WorkstreamId);
            Assert.Equal(asset,q.Input.GetProperty("sourceAssetIds")[0].GetGuid());
            Assert.Equal(6,q.Input.GetProperty("production").GetProperty("exports")[0].GetProperty("subjectPath").GetArrayLength());
        }
        else
        {
            Assert.Empty(requests);
            Assert.Equal(WorkExecutionDispositions.Blocked,result.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Web)!.Disposition);
        }
        Assert.Equal(accessible?2:1,calls);
    }

    [Fact]
    public async Task Assigned_execution_waits_for_the_same_job_then_returns_evidence()
    {
        Setup("Create a lighthouse");
        var input = new { organizationId = org, scope = WorkExecutionScopes.Task,
            sprintId = Guid.NewGuid(), sprintExecutionId = Guid.NewGuid(), policyRevisionId = Guid.NewGuid(), workstreamId = Guid.NewGuid(), itemId = Guid.NewGuid(),
            stageExecutionId = Guid.NewGuid(), attemptId = Guid.NewGuid(), deadline = DateTimeOffset.UtcNow.AddHours(1),
            item = new { title = "Create lighthouse" }, instructions = "Create a lighthouse", evidence = Array.Empty<object>(),
            permittedOutcomes = new[] { "completed" } };
        var result = await Host("image").ExecuteCapabilityAsync("work.execution.run", input);
        Assert.Equal("runtime.media.wait", result.FailureCode);
        var request = Assert.Single(requests);
        Assert.Equal(input.itemId, request.WorkItemId);
        Finish();
        var agent = new GenerativeArtistAgent();
        var resumed = await agent.ExecuteCapabilityAsync(new AgentCapabilityRequest(request.Origin!.AssignmentWorkId!.Value,
            "work.execution.run", JsonSerializer.SerializeToElement(input)), platform.CreateContext(org.ToString()), default);
        var outcome = resumed.Value!.Value.Deserialize<WorkExecutionOutcomeV1>(Web)!;
        Assert.Equal(asset.ToString(), Assert.Single(outcome.Evidence).Value);
        Assert.Single(requests);
    }
}
