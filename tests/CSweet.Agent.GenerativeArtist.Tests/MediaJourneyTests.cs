using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using CSweet.WorkManagement.Contracts;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace CSweet.Agent.GenerativeArtist.Tests;

[Trait("Category", "AgentHarness")]
public class MediaJourneyTests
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

    private sealed class Script(string action) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new
                { action, prompt = "A cinematic lighthouse", negativePrompt = "", reply = "Which image?" }))));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type type, object? key = null) => null;
        public void Dispose() { }
    }

    private CommunicationAttachment Image(Guid id) => new(Guid.NewGuid(), id, "source.png", "image/png", 12, "hash")
        { MediaAssetId = reference };
    private CommunicationMessageReceivedEvent Setup(string text, bool attached = false, bool prior = false)
    {
        var last = Guid.NewGuid();
        var current = new CommunicationMessage(message, 2, chat, Guid.NewGuid(), "Owner", "Human", text, DateTimeOffset.UtcNow)
            { Attachments = attached ? [Image(message)] : [] };
        var previous = current with { Id = last, Sequence = 1, Content = "A lighthouse by the ocean", Attachments = [Image(last)] };
        platform.RegisterCapability<JsonElement, CommunicationMessages>(CommunicationCapabilities.ChatRead, (_, _) =>
            Task.FromResult(new CommunicationMessages(prior ? [previous, current] : [current])));
        platform.RegisterCapability<ReadMediaProviderCatalogRequest, MediaProviderSummary[]>(PlatformCapabilities.MediaProviderCatalogRead, (q, _) =>
        {
            var kind = q.OperationTypeKeys!.Single();
            return Task.FromResult(new MediaProviderSummary[] {
                new(Guid.Empty, "other", "1", [kind], JsonSerializer.SerializeToElement(new { }), true),
                new(provider, "comfy", "1", [kind], JsonSerializer.SerializeToElement(new { }), true)
                { Operations = [new(operation, "local", kind, true)] } });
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
    [InlineData("Failed")]
    [InlineData("Canceled")]
    public async Task Recovery_reports_terminal_failure_without_files(string status)
    {
        await Host("image").DeliverEventAsync(CommunicationEvents.MessageReceived, Setup("Draw a house"));
        Finish(status);
        platform.RegisterCapability<JsonElement, PersonalTodoClaim>(PersonalTodoCapabilities.Claim,
            (_, _) => Task.FromResult(new PersonalTodoClaim(null)));
        await Host("image").DeliverEventAsync(AgentAttentionEvents.ReviewDue, new { });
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
