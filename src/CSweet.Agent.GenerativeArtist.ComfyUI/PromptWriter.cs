using CSweet.Agent.SDK;
using Microsoft.Extensions.AI;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

/// <summary>The only judgment the model supplies: wording for the provider prompt.</summary>
public sealed record PromptDraft(string Prompt, string? NegativePrompt);

/// <summary>
/// Turns a requester's brief into provider prompt text. Everything else about the job (provider,
/// operation, dimensions, idempotency, provenance) is owned by code and never asked of the model.
/// Without a configured reasoning model the brief is used as the prompt unchanged.
/// </summary>
public static class PromptWriter
{
    public const int MaximumPromptCharacters = 2_000;
    public const int MaximumNegativePromptCharacters = 1_000;

    internal const string Instructions =
        """
        You write prompts for an image or video generation model. Rewrite the brief as one prompt that names the
        subject, composition, style, lighting and mood the brief asks for. Do not add subjects, text, logos or real
        people the brief does not mention. If the brief says what to avoid, put that in negativePrompt; otherwise
        leave negativePrompt empty.
        Reply with one JSON object only: {"prompt": "...", "negativePrompt": "..."}
        """;

    public static PromptDraft Fallback(string brief) => new(Truncate(brief.Trim(), MaximumPromptCharacters), null);

    public static async Task<PromptDraft> WriteAsync(
        AgentRuntimeContext context,
        Guid? llmProviderId,
        string? llmModel,
        string mediaKind,
        string brief,
        CancellationToken cancellationToken)
    {
        if (llmProviderId is not { } provider || provider == Guid.Empty)
            return Fallback(brief);

        using var client = context.CreateChatClient(new AgentLlmSelection(
            provider, string.IsNullOrWhiteSpace(llmModel) ? null : llmModel,
            new AgentLlmInvocationContext(InvocationKind: "generative-art-prompt")));
        return await AgentModelJson.ReadAsync(client,
        [
            new ChatMessage(ChatRole.System, Instructions),
            new ChatMessage(ChatRole.User, $"Media kind: {mediaKind}\nBrief:\n{brief}")
        ], new AgentModelJsonRequest<PromptDraft>("generative art prompt")
        {
            Options = new ChatOptions { Tools = [] },
            CorrectionLimit = 1,
            Normalize = Normalize
        }, cancellationToken);
    }

    /// <summary>Accepts a model draft or returns the exact problem to the model.</summary>
    public static PromptDraft Normalize(PromptDraft draft)
    {
        var prompt = draft.Prompt?.Trim();
        if (string.IsNullOrEmpty(prompt))
            throw new AgentModelJsonException("prompt is empty; write the prompt text in the prompt field");
        if (prompt.Length > MaximumPromptCharacters)
            throw new AgentModelJsonException($"prompt is {prompt.Length} characters; keep it under {MaximumPromptCharacters}");
        var negative = draft.NegativePrompt?.Trim();
        if (negative?.Length > MaximumNegativePromptCharacters)
            throw new AgentModelJsonException($"negativePrompt is {negative.Length} characters; keep it under {MaximumNegativePromptCharacters}");
        return new PromptDraft(prompt, string.IsNullOrEmpty(negative) ? null : negative);
    }

    private static string Truncate(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];
}
