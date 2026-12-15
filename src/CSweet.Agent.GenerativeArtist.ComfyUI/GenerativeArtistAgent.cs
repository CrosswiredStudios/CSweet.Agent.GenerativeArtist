using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

/// <summary>
/// A ComfyUI specialist who produces AI-generated images and video through the company's connected
/// generative media providers. It declares the core <c>artist</c> role, so it can fill an artist
/// seat in any business, including a game studio's <c>game-artist</c> seat.
/// </summary>
public sealed partial class GenerativeArtistAgent : CSweetAgentBase
{
    public const string CreateCapability = "generative-art.create.v1";
    public const string ResultCapability = "generative-art.result.v1";
    public const string Id = "com.csweet.generative-artist";
    public const string AgentVersion = "1.7.0";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public override string AgentId => Id;
    public override string Version => AgentVersion;

    protected override AgentConfigurationBuilder Configure(AgentConfigurationBuilder builder) => builder
        .LlmProvider("llmProviderId", "Reasoning service", required: true)
        .LlmModel("llmModel", "Reasoning model", "llmProviderId", required: true)
        .TextArea("brandGuidance", "Company brand guidance", description: "Approved colors, fonts, visual identity and exclusions.")
        .TextArea("creativeProfiles", "Visual profiles, brand kits and export presets", description: "Optional JSON for approved visual references, character, product, scene, style and brand settings.")
        .Number("maxOutputs", "Maximum outputs per request", minimum: 1, maximum: 4, step: 1, defaultValue: 4)
        .Boolean("localMediaOnly", "Use only local media generation")
        .Boolean("reviewOutputs", "Visually review direct chat outputs before delivery");

    protected override async Task<AgentWorkResult> ExecuteCapabilityCoreAsync(
        AgentCapabilityRequest request, AgentRuntimeContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return request.Capability switch
            {
                WorkManagementCapabilityNames.ExecutionRun => await RunAsync(request, context, cancellationToken),
                StoryboardCapability => await PlanBoardAsync(DeserializePayload<BoardRequest>(request.Arguments), context, cancellationToken),
                ProductPhotoBrief.Capability => await ProductAsync(request, DeserializePayload<ProductPhotoRequest>(request.Arguments), context, cancellationToken),
                CreateCapability => await CreateAsync(request, DeserializePayload<CreateArtRequest>(request.Arguments), context, cancellationToken),
                ResultCapability => await ReadResultAsync(DeserializePayload<ReadArtResultRequest>(request.Arguments), context, cancellationToken),
                _ => AgentWorkResult.Failure($"Capability '{request.Capability}' is not supported.")
            };
        }
        catch (ArgumentException e) { return AgentWorkResult.Failure(e.Message); }
        catch (JsonException)
        {
            return AgentWorkResult.Failure("The request payload is not valid.");
        }
        catch (PlatformCapabilityException exception)
        {
            return AgentWorkResult.Failure(exception.Code switch
            {
                PlatformCapabilityErrorCode.Denied =>
                    "I don't have access to generative media for this project. Ask the owner to approve my media permissions and add me to the project.",
                PlatformCapabilityErrorCode.NotFound => "The project or media job was not found.",
                _ => $"The media service rejected the request: {exception.Message}"
            });
        }
    }

    private async Task<AgentWorkResult> CreateAsync(
        AgentCapabilityRequest work, CreateArtRequest? input, AgentRuntimeContext context, CancellationToken cancellationToken,
        MediaJobOrigin? origin = null, string? key = null, PromptDraft? prompt = null,
        bool follow = false, AgentMediaReferenceContent? video = null, Guid[]? approved = null, Action<string>? estimate = null, bool estimateOnly = false, string? swapInstructions = null)
    {
        if (input is null || input.WorkstreamId == Guid.Empty && origin?.ConversationId is null) return AgentWorkResult.Failure("workstreamId is required.");
        if (string.IsNullOrWhiteSpace(input.Brief)) return AgentWorkResult.Failure("brief is required.");
        if (!ArtMediaKinds.IsKnown(input.MediaKind)) return AgentWorkResult.Failure("mediaKind must be 'image' or 'video'.");
        if (input.Width is <= 0 || input.Height is <= 0) return AgentWorkResult.Failure("width and height must be positive.");
        if (input.DurationSeconds is <= 0) return AgentWorkResult.Failure("durationSeconds must be positive.");

        if (input.Production == null && (input.Width.HasValue && input.Height.HasValue || input.DurationSeconds.HasValue))
        {
            var delivery = new MediaExport(input.Width,input.Height,Seconds:input.MediaKind == ArtMediaKinds.Video ? input.DurationSeconds : null);
            if (input.Width.HasValue != input.Height.HasValue)
                return AgentWorkResult.Failure("Supply both dimensions for an exact export.");
            input = input with { Production = new([delivery]) };
            if (input.Width > 1024 || input.Height > 1024)
            {
                var (w,h) = input.Width == input.Height ? (1024,1024) : input.Width > input.Height ? (1024,576) : (576,1024);
                input = input with { Width=w, Height=h };
            }
        }
        var profile = CreativeProfiles.Apply(Settings.GetString("creativeProfiles"),input.WorkstreamId,input.Brief,input.Production);
        input = input with { Production = profile.Production };
        if (input.Technique == "pose-contact")
        {
            if (input.Production?.Control is { PreserveEdges:false })
                return AgentWorkResult.Failure("Use pose-contact with an original photo and preserveEdges enabled.");
            var planForContact = input.Production ?? new MediaProduction([new()]);
            var contactMotion = input.MediaKind == "video" ? input.Motion ?? "balanced" : null;
            var pose = planForContact.Control ?? new SpatialControl("pose", Strength:GuideStrength("pose-contact", contactMotion))
                { PreserveEdges = true };
            input = input with { Technique = "pose", Production = planForContact with { Control = pose } };
        }
        var guidedVideo = input.MediaKind == "video" && (input.Production?.Control != null || Spatial(input.Technique));
        var intensity = input.Motion ?? (guidedVideo ? "balanced" : null);
        if (intensity != null && (!KnownMotion(intensity) || input.MediaKind != "video" ||
            input.Production is { Local:true } or { Shots:not null }))
            return AgentWorkResult.Failure("Use subtle, balanced or dynamic motion for one generated video.");
        var control = input.Production?.Control ?? (Spatial(input.Technique)
            ? new SpatialControl(input.Technique!, Strength: GuideStrength(input.Technique!, intensity)) : null);
        if (control != null)
        {
            if (input.Technique != null && input.Technique != control.Kind ||
                input.SourceAssetIds is not { Count:1 } || input.SourceAssetIds[0] == Guid.Empty ||
                input.MediaKind == "image" && input.DurationSeconds.HasValue ||
                profile.References.Length > 0 && (profile.References.Length != 1 || profile.References[0].Role != control.Kind))
                return AgentWorkResult.Failure("Choose one matching guide still and one control technique.");
            var guided = (input.Production ?? new MediaProduction([new()])) with { Control = control, LocalOnly = true };
            control.Validate(guided, input.SourceAssetIds.Count);
            input = input with { Technique = null, Production = guided };
        }
        bool swap = input.Technique=="character-swap" || input.Production?.ImageTool=="character-swap";
        bool refVideo = input.Technique=="reference-video" || input.Production?.ReferenceVideo==true ||
            control == null && input.MediaKind==ArtMediaKinds.Video && profile.References.Length>0;
        if (swap && (input.MediaKind!="image" || input.SourceAssetIds is not { Count:2 } || input.SourceAssetIds.Contains(Guid.Empty) ||
            input.Technique is not (null or "character-swap") || input.Production?.ImageTool is not (null or "character-swap")))
            return AgentWorkResult.Failure("Supply the scene first and the replacement character second for a still image.");
        if (refVideo)
        {
            var clip=input.Production ?? new MediaProduction([new()]);
            if (input.MediaKind!="video" || input.Technique is not (null or "reference-video" or "reference") ||
                input.SourceAssetIds is not { Count: >=1 and <=4 } refs || refs.Contains(Guid.Empty) || refs.Distinct().Count()!=refs.Count ||
                clip.Local || clip.Combine!="single" || clip.Variants!=1 || clip.ImageTool!=null || clip.Shots!=null ||
                clip.FirstLast || clip.GenerateAudio || clip.ContinuousShots ||
                clip.Exports.Any(e=>e.Frame!=null || e.Format is not (null or "mp4" or "webm")))
                return AgentWorkResult.Failure("Use one to four distinct reference stills for one video without a soundtrack or endpoint controls.");
            input=input with { Technique=null, Production=clip with { ReferenceVideo=true, LocalOnly=true } };
        }
        if (profile.References.Length > 0)
        {
            bool separateScene=swap && profile.References is [{Role:"identity"}];
            if (separateScene)
            {
                // The scene is supplied separately. Only the identity is pinned by the profile.
                profile=profile with { References=[new("Scene","composition"), ..profile.References] };
            }
            if (swap && profile.References is not [{Role:"composition" or "environment"},{Role:"identity"}])
                return AgentWorkResult.Failure("Use a scene (composition or environment) followed by one identity for character replacement.");
            if (input.SourceAssetIds?.Count != profile.References.Length ||
                input.Technique is not (null or "reference" or "character" or "character-swap") || input.Production?.Local == true)
                return AgentWorkResult.Failure("Use this profile with its complete ordered set of still images.");
            if (origin?.ConversationId == null)
            {
                if (profile.References.Skip(separateScene?1:0).Any(r=>r.Sha256 == null))
                    return AgentWorkResult.Failure("Pin every profile SHA-256 and provide the matching project assets in order.");
                for (int i=0;i<profile.References.Length;i++)
                {
                    var id=input.SourceAssetIds[i];
                    var grant=await context.Platform.ReferenceMediaAssetAsync(new(id,input.WorkstreamId,"media.visual-review.v1"),cancellationToken);
                    if (grant.AssetId!=id || grant.WorkstreamId!=input.WorkstreamId || grant.TypeKey!="media.visual-review.v1" ||
                        grant.ExpiresAt<=DateTimeOffset.UtcNow || grant.ContentType is not ("image/png" or "image/jpeg" or "image/webp"))
                        return AgentWorkResult.Failure("Check project access to the profile images.");
                    profile.Verify(i,grant.Sha256);
                }
            }
            if (!swap && !refVideo && control == null) input=input with { Technique="reference" };
        }
        if (input.Production?.DelayMinutes is < 0 or > 1440)
            return AgentWorkResult.Failure("Choose a delay from 0 to 1440 minutes.");
        if (origin?.AssignmentWorkId != null && input.Production?.DelayMinutes > 0)
            return AgentWorkResult.Failure("Schedule the work item instead of delaying assigned execution.");
        var budget = Math.Clamp(Settings.GetInt32("maxOutputs",4),1,4);
        if (input.Production is { } plan && (plan.Exports is not { Count: >= 1 and <= 4 } ||
            plan.Exports.Any(e=>e==null) || plan.Variants is < 1 or > 4 || plan.Exports.Count * plan.Variants > budget))
            return AgentWorkResult.Failure($"This installation allows at most {budget} outputs per request.");
        if (input.Technique is "voiceover" or "music" or "sfx")
        {
            if (input.MediaKind != "video" || input.Production?.Local == true ||
                input.Production?.Exports.Any(e=>e.Mute || e.Frame!=null)==true)
                return AgentWorkResult.Failure("Choose a video with sound for this audio workflow.");
            input=input with { Production=(input.Production ?? new MediaProduction([new()])) with { LocalOnly=true, GenerateAudio=true } };
        }
        if (input.Technique is "first-last" or "soundtrack" or "narration")
        {
            var videoPlan=input.Production ?? new MediaProduction([new()]);
            input=input with { Production=videoPlan with {
                FirstLast=videoPlan.FirstLast || input.Technique=="first-last",
                GenerateAudio=videoPlan.GenerateAudio || input.Technique is "soundtrack" or "narration" }, Technique=null };
        }
        if (input.Production is { Captions: { } cues } captionPlan &&
            (input.MediaKind!="video" || cues.Count is <1 or >100 ||
             cues.Any(c=>c==null || string.IsNullOrWhiteSpace(c.Text) || c.Text.Length>200 ||
                c.Start<0 || c.End<=c.Start || c.End>120) ||
             cues.Zip(cues.Skip(1)).Any(pair=>pair.First.End>pair.Second.Start) ||
             captionPlan.Exports.Any(e=>e.Frame!=null || cues[^1].End>e.Seconds || e.Format is not (null or "mp4" or "webm"))))
            return AgentWorkResult.Failure("Use ordered non-overlapping captions inside the video.");
        if (input.Production is { FirstLast:true } or { GenerateAudio:true })
        {
            var motionPlan=input.Production;
            if (input.MediaKind!="video" || motionPlan.Local || motionPlan.Combine!="single" ||
                motionPlan.FirstLast && (motionPlan.Shots!=null || input.SourceAssetIds?.Count!=2 || input.SourceAssetIds.Distinct().Count()!=2) ||
                !motionPlan.FirstLast && input.SourceAssetIds?.Count>1 ||
                motionPlan.Exports.Any(e=>e.Frame!=null || e.Mute && motionPlan.GenerateAudio || e.Format is not (null or "mp4" or "webm")))
                return AgentWorkResult.Failure("Select two different endpoint images for a transition or request a video soundtrack.");
            input=input with { Production=motionPlan with { LocalOnly=true } };
        }
        var imageTool = input.Production?.ImageTool;
        if (IsImageTool(input.Technique))
        {
            var requested = input.Technique switch {
                "upscale" => $"upscale{UpscaleFactor(input.Brief)}x",
                "transparent" or "remove-background" => "cutout",
                _ => input.Technique
            };
            if (imageTool != null && requested != imageTool ||
                (input.Technique == "transparent") != (input.SourceAssetIds is not { Count: > 0 }))
                return AgentWorkResult.Failure("Choose a new transparent image or select one existing image to edit.");
            imageTool = requested;
        }
        if (imageTool != null)
        {
            if (imageTool is not ("cutout" or "upscale2x" or "upscale4x" or "reference" or "character-swap" or "inpaint" or "outpaint" or "replace-background") || input.Technique != null && !IsImageTool(input.Technique))
                return AgentWorkResult.Failure("Choose one image tool. AI enlargement supports 2x or 4x.");
            var production = input.Production ?? new MediaProduction([new()]);
            var sources = input.SourceAssetIds?.Count ?? 0;
            if (input.MediaKind != ArtMediaKinds.Image || production.Local || production.Combine != "single" || input.DurationSeconds.HasValue ||
                sources > 0 && production.Variants != 1 || input.SourceAssetIds?.Distinct().Count() != input.SourceAssetIds?.Count ||
                (imageTool switch { "inpaint" or "character-swap" => sources!=2, "reference" => sources is <1 or >4,
                    "cutout" => sources>1, _ => sources!=1 }))
                return AgentWorkResult.Failure("Use an image and a matching PNG mask for inpainting, one to four distinct references, or one source for a single-image edit.");
            if (production.Exports.Any(e => e.Format is not (null or "png" or "webp") || e.KeyColor != null || e.Frame != null || e.Seconds != null))
                return AgentWorkResult.Failure("Choose PNG or WebP without a color key for AI image tools.");
            input = input with { Production = production with { ImageTool = imageTool, LocalOnly = true } };
        }
        if (input.Production is { ContinuousShots:true, Shots:null })
            return AgentWorkResult.Failure("Continuity requires a storyboard.");
        if (input.Production?.Shots is { } scenes)
        {
            var sequence=input.Production;
            if (scenes.Count is <2 or >12 || scenes.Any(s=>string.IsNullOrWhiteSpace(s) || s.Length>1600) ||
                sequence.ShotSeconds is <2 or >10 || sequence.Local || sequence.ImageTool!=null || sequence.Combine!="single" ||
                input.MediaKind!="video" || input.SourceAssetIds?.Count>0 || sequence.Variants!=1 ||
                sequence.Exports.Any(e=>e.Seconds!=sequence.ShotSeconds*scenes.Count || e.Frame!=null || e.Start!=0 ||
                    e.Speed!=1 || e.Reverse || e.Loop || e.Format is not (null or "mp4" or "webm")))
                return AgentWorkResult.Failure("Use two to twelve text shots with equal timing and a matching final export.");
            input=input with { Production=sequence with { LocalOnly=true },DurationSeconds=sequence.ShotSeconds };
        }
        bool localOnly = Settings.GetBoolean("localMediaOnly") || input.Production?.LocalOnly == true ||
            input.Production?.Variants > 1;
        var operationTypeKey = OperationTypeKeyFor(input.MediaKind, isEdit: input.SourceAssetIds is { Count: > 0 });
        var providers = await context.Platform.ReadMediaProvidersAsync(
            new ReadMediaProviderCatalogRequest([operationTypeKey]), cancellationToken);
        // Older hosts ignore unknown JSON fields. Do not turn a crop into a generative edit there.
        bool band = input.Production?.Exports.Any(e => e.TitleBand != null) == true;
        bool motion = follow || input.Production?.Exports.Any(e=>e.Stabilize || e.SubjectPath != null) == true;
        var candidates = providers.Where(x => input.Production == null && !localOnly ||
            x.ConfigurationSchemas.ValueKind == JsonValueKind.Object &&
            x.ConfigurationSchemas.TryGetProperty("media.production.v1",out var support) &&
            support.ValueKind == JsonValueKind.Object &&
            (control?.PreserveEdges != true || support.TryGetProperty("poseContact", out var contact) && contact.ValueKind == JsonValueKind.True) &&
            (imageTool == null || support.TryGetProperty("imageTools", out var tools) && tools.ValueKind == JsonValueKind.True) &&
            (input.Production?.Captions==null || support.TryGetProperty("timedCaptions",out var captions) && captions.ValueKind==JsonValueKind.True) &&
            (!band || support.TryGetProperty("titleBands", out var titles) && titles.ValueKind == JsonValueKind.True) &&
            (!motion || support.TryGetProperty("videoMotion",out var enabled) && enabled.ValueKind == JsonValueKind.True) &&
            (input.Production?.Local == true || !localOnly ||
                support.TryGetProperty("localProvider",out var local) && local.ValueKind == JsonValueKind.True));
        // Older installations can still send an already prepared map to an explicitly tagged workflow.
        if (control is { Prepared:true, Strength:1, Kind:"pose" or "depth" } && input.MediaKind == "image" &&
            !providers.Any(p => p.ConfigurationSchemas.ValueKind == JsonValueKind.Object &&
                p.ConfigurationSchemas.TryGetProperty("media.production.v1", out var schema) &&
                schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("controlOperations", out _)))
        {
            input = input with { Technique = control.Kind, Production = input.Production! with { Control = null } };
            control = null;
        }
        var feature = control != null ? "controlOperations" : swap ? "characterSwapOperations" : refVideo ? "referenceVideoOperations" :
            input.Production?.ContinuousShots == true ? "continuousOperations" :
            input.Production is { FirstLast:true } or { GenerateAudio:true } ? "motionOperations" :
            input.Production?.Shots!=null ? "sequenceOperations" :
            imageTool is "inpaint" or "outpaint" or "replace-background" or "reference" ? "referenceOperations" : null;
        if (feature!=null)
            candidates = candidates.Select(p =>
            {
                var schema = p.ConfigurationSchemas.GetProperty("media.production.v1");
                var eligible = schema.TryGetProperty(feature,out var ids) && ids.ValueKind == JsonValueKind.Array
                    ? ids.EnumerateArray().Where(x=>x.ValueKind == JsonValueKind.String && x.TryGetGuid(out _)).Select(x=>x.GetGuid()).ToHashSet() : [];
                return p with { Operations=p.Operations.Where(o=>eligible.Contains(o.Id)).ToArray() };
            }).Where(p=>p.Operations.Any(o=>o.OperationTypeKey==operationTypeKey));
        if (!swap && !refVideo && control == null)
        {
            // Dedicated models are never candidates for a normal edit, even if marked default.
            candidates=candidates.Select(p =>
            {
                if (p.Operations.Count==0 || p.ConfigurationSchemas.ValueKind!=JsonValueKind.Object ||
                    !p.ConfigurationSchemas.TryGetProperty("media.production.v1",out var schema) ||
                    schema.ValueKind!=JsonValueKind.Object) return p;
                var dedicated = new HashSet<Guid>();
                foreach (var name in new[] { "characterSwapOperations","referenceVideoOperations","controlOperations" })
                    if (schema.TryGetProperty(name,out var ids) && ids.ValueKind==JsonValueKind.Array)
                        foreach (var id in ids.EnumerateArray())
                            if (id.ValueKind==JsonValueKind.String && id.TryGetGuid(out var value)) dedicated.Add(value);
                return p with { Operations=p.Operations.Where(o=>!dedicated.Contains(o.Id)).ToArray(),
                    Eligible=p.Eligible && p.Operations.Any(o=>o.OperationTypeKey==operationTypeKey && !dedicated.Contains(o.Id)) };
            });
        }
        if (imageTool == null && input.Technique is { Length: > 0 } technique)
        {
            if (!Techniques.Contains(technique)) return AgentWorkResult.Failure("Unknown creative technique.");
            candidates = candidates.Select(p => p with { Operations = p.Operations.Where(o =>
                o.Name.Contains($"[{technique}]", StringComparison.OrdinalIgnoreCase)).ToArray() })
                .Where(p => p.Operations.Any(o => o.OperationTypeKey == operationTypeKey));
        }
        var provider = SelectProvider(candidates, operationTypeKey);
        if (provider is null && control?.PreserveEdges == true)
            return AgentWorkResult.Failure("Enable a local control workflow on Headquarters with pose contact support, or request control:pose for skeleton only.");
        if (provider is null && control != null)
            return AgentWorkResult.Failure($"Enable the local ComfyUI control-to-{input.MediaKind} editing workflow for {control.Kind} guidance.");
        if (provider is null && (swap || refVideo))
            return AgentWorkResult.Failure(swap ? "Enable the local ComfyUI character-swap image editing workflow in Headquarters." :
                "Enable the local ComfyUI reference-to-video editing workflow in Headquarters.");
        if (provider is null && band)
            return AgentWorkResult.Failure("Enable a compatible local image editor with title band support or remove the headline and call to action.");
        if (provider is null && imageTool != null)
            return AgentWorkResult.Failure("Enable a local " + Describe(operationTypeKey) + " operation with AI image tools in Headquarters.");
        if (provider is null && input.Technique is "voiceover" or "music" or "sfx")
            return AgentWorkResult.Failure($"Enable a local [{input.Technique}] video workflow with synchronized audio.");
        if (provider is null && feature=="motionOperations")
            return AgentWorkResult.Failure("Enable a local video workflow supporting endpoint images or synchronized audio.");
        if (provider is null && input.Production?.Shots!=null)
            return AgentWorkResult.Failure("Enable a local text-to-video workflow with prompt, seed and duration inputs.");
        if (provider is null && motion)
            return AgentWorkResult.Failure("Update Headquarters and enable a video editing operation with local motion support.");
        if (provider is null)
            return AgentWorkResult.Failure(
                $"No connected generative media provider offers {Describe(operationTypeKey)}. " +
                (input.Technique == null ? "" : $"Enable a compatible [{input.Technique}] workflow. ") +
                "Ask the owner to add one under Settings > Generative media.");

        if (follow)
        {
            try { input = await FollowSubjectAsync(context,input,origin,video,cancellationToken); }
            catch (Exception e) when (e is InvalidOperationException or AgentModelJsonException or PlatformCapabilityException)
            {
                return AgentWorkResult.Failure("I couldn't track that subject. Check the clip and vision model or choose a fixed crop.");
            }
        }
        await context.ReportProgressAsync(new { stage = "writing-prompt", message = "Turning the brief into a prompt." }, cancellationToken);
        var settings = Settings;
        var draft = control != null ? ControlDirection(control, input.Brief, intensity) :
            swap ? SwapDirection(swapInstructions ?? input.Brief) : prompt ?? (input.Production?.Local == true || (imageTool is "cutout" or "upscale2x" or "upscale4x") && input.SourceAssetIds?.Count == 1 ? PromptWriter.Fallback(input.Brief) : await PromptWriter.WriteAsync(context, settings.GetGuid("llmProviderId"), settings.GetString("llmModel"),
            input.MediaKind, input.Brief, cancellationToken));

        if (intensity != null) draft = DirectMotion(draft, intensity);

        var brand = (Settings.GetString("brandGuidance")+" "+profile.Guidance+" "+profile.OrderedGuidance).Trim();
        if (input.Production?.Local != true && (brand.Length > 0 || input.Production?.Style is { Length: > 0 }))
        {
            var guidance = string.Join(" ",new[] { brand, input.Production?.Style }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (guidance.Length > 1000) return AgentWorkResult.Failure("Shorten the brand kit to 1000 characters.");
            var limit = 1980 - guidance.Length;
            if ((control != null || intensity != null) && draft.Prompt.Length > limit)
                return AgentWorkResult.Failure("Shorten the scene or brand guidance to preserve the requested movement and pose.");
            if (input.Production?.Shots is { } parts)
            {
                if (parts.Any(s=>s.Length+guidance.Length+20>1600))
                    return AgentWorkResult.Failure("Shorten the shot descriptions or brand guidance.");
                input=input with { Production=input.Production with { Shots=parts.Select(s=>s+" Visual direction: "+guidance).ToArray() } };
            }
            draft = PromptWriter.Normalize(new(draft.Prompt[..Math.Min(limit,draft.Prompt.Length)] + " Visual direction: " + guidance, draft.NegativePrompt));
        }
        var mediaInput = JsonSerializer.SerializeToElement(new
        {
            prompt = draft.Prompt,
            negativePrompt = draft.NegativePrompt,
            seed = input.Seed,
            production = input.Production,
            approvedReferenceIds = approved,
            width = input.Width,
            height = input.Height,
            aspectRatio = input.AspectRatio,
            durationSeconds = input.MediaKind == ArtMediaKinds.Video ? input.DurationSeconds : null,
            maskAssetId = imageTool=="inpaint" ? input.SourceAssetIds![1] : (Guid?)null,
            sourceAssetIds = imageTool=="inpaint" ? new[]{input.SourceAssetIds![0]} : input.SourceAssetIds is { Count: > 0 } ? input.SourceAssetIds : null
        }, Web);


        var matching = provider.Operations.Where(x => x.OperationTypeKey == operationTypeKey).ToArray();
        var selected = matching.SingleOrDefault(x => x.IsDefault) ?? (matching.Length == 1 ? matching[0] : null);
        if (matching.Length > 1 && selected == null)
            return AgentWorkResult.Failure("Ask the owner to select a default " + Describe(operationTypeKey) + " workflow.");
        var estimateText = Estimate(provider,selected?.Id,input.Production,out var exceedsLimit);
        if (exceedsLimit) return AgentWorkResult.Failure(estimateText);
        estimate?.Invoke(estimateText);
        if (estimateOnly) return AgentWorkResult.Success(new { estimate=estimateText });
        await context.ReportProgressAsync(new { stage = "queueing", message = $"Queueing {Describe(operationTypeKey)}. {estimateText}" }, cancellationToken);
        var jobElement = await context.Platform.RequestMediaJobAsync(new RequestMediaJobRequest(
            input.WorkstreamId, input.WorkItemId, provider.InstallationId, operationTypeKey, mediaInput,
            JsonSerializer.SerializeToElement(new { operationConfigurationId = selected?.Id }, Web),
            key ?? IdempotencyKey(work)) { Origin = origin }, cancellationToken);
        var job = jobElement.Deserialize<MediaJob>(Web)
            ?? throw new JsonException("The media service returned an empty job.");

        return AgentWorkResult.Success(new CreateArtResponse(job.Id, job.Status, operationTypeKey, provider.InstallationId,
            draft.Prompt, draft.NegativePrompt, Provenance(operationTypeKey, provider.InstallationId)));
    }

    private static async Task<AgentWorkResult> ReadResultAsync(
        ReadArtResultRequest? input, AgentRuntimeContext context, CancellationToken cancellationToken)
    {
        if (input is null || input.JobId == Guid.Empty) return AgentWorkResult.Failure("jobId is required.");
        var element = await context.Platform.ReadMediaJobsAsync(new ReadMediaJobRequest(JobId: input.JobId), cancellationToken);
        var job = element.Deserialize<List<MediaJob>>(Web)?.SingleOrDefault(x => x.Id == input.JobId);
        if (job is null) return AgentWorkResult.Failure("The media job was not found.");
        if (job.Origin?.ConversationId != null)
            return AgentWorkResult.Failure("Conversation results are delivered privately in the original chat.");
        return AgentWorkResult.Success(new ArtResultResponse(job.Id, job.WorkstreamId, job.Status,
            job.Assets.Select(x => new ArtAsset(x.Id, x.FileName, x.ContentType, x.Size, x.Sha256, x.Width, x.Height, x.DurationSeconds)).ToList(),
            job.ErrorCode, job.ErrorMessage, Provenance(job.OperationTypeKey, job.ProviderInstallationId)));
    }

    private static PromptDraft SwapDirection(string brief)
    {
        var direction=System.Text.RegularExpressions.Regex.Replace(brief,
            @"(?i)\b(?:character|visual|profile|campaign|product|preset)\s*:\s*[a-z0-9_-]+|<(?:Picture|Video|Audio) \d+>", " ").Trim();
        return PromptWriter.Fallback("Preserve the first scene's exact pose, framing, lighting, props and unrelated subjects. " +
            "Use the second character's identity and appearance. Follow only the requested changes. " + direction);
    }

    private static bool IsImageTool(string? technique) => technique is "remove-background" or "transparent" or "upscale" or "inpaint" or "outpaint" or "replace-background" or "reference" or "character-swap";

    private static int UpscaleFactor(string text)
    {
        var instruction = System.Text.RegularExpressions.Regex.Replace(text,
            @"(?i)\b\d+\s*[x\u00d7]\s*\d+\b", " ");
        var factors = System.Text.RegularExpressions.Regex.Matches(instruction,
            @"(?i)(?<![\w.])(?:(\d+(?:\.\d+)?)\s*[x\u00d7]|[x\u00d7]\s*(\d+(?:\.\d+)?))(?!\w)")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct().ToArray();
        return factors switch { [] or ["2"] => 2, ["4"] => 4, _ => 0 };
    }

    internal static string OperationTypeKeyFor(string mediaKind, bool isEdit) => (mediaKind, isEdit) switch
    {
        (ArtMediaKinds.Image, false) => MediaOperationTypeKeys.ImageGenerateV1,
        (ArtMediaKinds.Image, true) => MediaOperationTypeKeys.ImageEditV1,
        (ArtMediaKinds.Video, false) => MediaOperationTypeKeys.VideoGenerateV1,
        (ArtMediaKinds.Video, true) => MediaOperationTypeKeys.VideoEditV1,
        _ => throw new ArgumentOutOfRangeException(nameof(mediaKind))
    };

    /// <summary>Deterministic choice so redelivery picks the same provider.</summary>
    internal static MediaProviderSummary? SelectProvider(IEnumerable<MediaProviderSummary> providers, string operationTypeKey) =>
        providers.Where(x => x.Eligible && x.OperationTypeKeys.Contains(operationTypeKey, StringComparer.Ordinal))
            .OrderByDescending(x => x.Operations.Any(o => o.IsDefault && o.OperationTypeKey == operationTypeKey))
            .ThenBy(x => x.InstallationId).FirstOrDefault();

    internal static string IdempotencyKey(AgentCapabilityRequest work) => $"generative-art.create:{work.WorkId:N}";

    private static ArtProvenance Provenance(string operationTypeKey, Guid providerInstallationId) =>
        new(true, ArtProvenance.StandardDisclosure, Id, AgentVersion, operationTypeKey, providerInstallationId);

    private static string Describe(string operationTypeKey) => operationTypeKey switch
    {
        MediaOperationTypeKeys.ImageGenerateV1 => "image generation",
        MediaOperationTypeKeys.ImageEditV1 => "image editing",
        MediaOperationTypeKeys.VideoGenerateV1 => "video generation",
        MediaOperationTypeKeys.VideoEditV1 => "video editing",
        _ => operationTypeKey
    };
}
