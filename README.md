# Generative Artist — ComfyUI Specialist

Kai Nakoa creates and edits images and videos through connected media providers and specializes in local ComfyUI workflows.

| Setting | Value |
| --- | --- |
| Agent ID | `com.csweet.generative-artist` |
| Agent version | `1.7.0` |
| Role | `artist` (core artist family; also fills `game-artist` seats) |
| Specializations | `generative-media`, `image-generation`, `video-generation`, `comfyui` |
| Capabilities | `generative-art.create.v1`, `generative-art.result.v1`, `generative-art.storyboard.v1`, `work.execution.run` |
| Requires a project | No |
| Default activation | `OnDemand` |
| Web access | `None` |
| SDK | `CSweet.Agent.SDK` 5.55.0 |

## What it does

Kai takes a brief, writes a prompt for the connected provider, queues the generation, and reports the result. Kai can also transform retained or uploaded media locally. Results include an AI disclosure. Structured creation returns provider, operation, prompt and agent version.

- `generative-art.create.v1` queues an image or video for a project. Supplying `sourceAssetIds`
  turns the request into an edit. Returns the job ID, the prompt used, and the disclosure.
- `generative-art.result.v1` reads a queued job's status and produced assets, with the disclosure.

## Role family

The agent declares the core `artist` role. From SDK 5.55.0, `RoleTaxonomy` treats `game-artist` as
part of the `artist` family. A game studio's Producer hiring for `game-artist` can therefore select
either this agent or the specialized Video Game Artist. Preferred specializations such as
`video-game-development` still rank the specialized agent first. `technical-artist` and
`game-art-director` are separate roles.

## Division of work between code and model

Following the platform's model output contracts, code owns provider selection, the operation type
key, dimensions, idempotency and provenance. The required reasoning model interprets requests, drafts prompts and asks for clarification. Code resolves attached or retained files in the authorized conversation. It selects specific versions and numbered options, and asks for clarification if the reference is ambiguous.

## Requested permissions

| Capability | Why |
| --- | --- |
| `platform.media-provider.catalog.read.v1` | Find a connected provider that offers the requested operation. |
| `platform.media-job.request.v1` | Queue a generation or edit for a conversation or assigned project. |
| `platform.media-job.read.v1` | Report job status and produced assets. |
| `platform.media-job.cancel.v1` | Cancel a generation the requester no longer wants. |
| `platform.media-asset.reference.v1` | Reference project media for edits and hand-off. |
| `platform.llm.chat-stream.v1` | Creative intent, prompt writing and delegation replies. |

The template's standard delegation, tracking, coordination and calendar grants are also requested.
Manifest declarations never grant access; the owner approves them at hire time.

## Conversational and assigned work

Select a reasoning service and model during setup. Enable generation and editing operations for both images and video in Generative media. Prefer an explicit default per operation when several workflows are available. Provider secrets and templates stay in Headquarters.

Message Kai directly to create a still or clip, revise a single attached image, or animate the most recent image in the chat. Kai acknowledges a queued job and posts the result in the same conversation. Delegated work also reports progress and the final outcome. Project tasks release their lease while waiting and return media references as evidence after completion.

Use a Headquarters build with conversation media origins, completion events and runtime media waits. The optional live harness uses KAI_LIVE=1, CSWEET_TEST_MODEL_URL and CSWEET_TEST_MODEL_MODEL for the four Chat_restarts_and_delivers_once cases.

## Product photography and social layouts in 1.7.0

In Marketing, open Content and choose **Create product images**. Select an artist with
the approved `generative-art.product-photo.v1` capability, then open the private workspace.
Select one PNG, JPEG or WebP photo. Keep original uses local finishing without generating
a scene. Style a scene submits a single local ComfyUI reference edit. Check the results
against the original before using them. Render a clean scene first if you want to reuse
it for different copy. Select it as the reference and keep the original for later layouts.

Choose feed, square, story or landscape. Each size can have a separate crop, headline,
call to action and band color. Copy is typeset after rendering. Limits are four outputs
or the configured installation limit, whichever is lower. Requires updated Headquarters
and a local image editing configuration. Preview guides are illustrative. Applying a
result updates a single post draft. Rights checks and publication remain separate.

Project callers send `{workstreamId, sourceAssetId, photo}` using ProductPhotoRequest.
Direct messages use ProductPhotoBrief.ToMessage() with exactly one attached product.
Campaign and post IDs group requests and never grant access. A structured brief does
not use model inference or accept arbitrary workflow arguments.

## Motion and hand placement in 1.6.0

Choose `motion:subtle`, `motion:balanced` or `motion:dynamic` on a single generated clip. Describe what moves, in which direction and what should stay still. This changes the generation prompt and the default guide strength. Export speed, duration and frame rate remain independent.

- "Create a five-second video following this composition. Snow blows from left to right. Keep the camera still. motion:dynamic"
- "Match this person's pose and keep both hands on the piano keys. control:pose-contact"
- "Create a five-second video of the pianist. Maintain hand contact with the keys while the sleeves sway. control:pose-contact motion:subtle strength:1.1"

| Still guide | Image | Subtle video | Balanced video (default) | Dynamic video |
| --- | ---: | ---: | ---: | ---: |
| Pose | 1 | 1 | 0.85 | 0.75 |
| Pose with object contact | 1.25 | 1 | 0.75 | 0.60 |
| Depth or composition | 1 | 1 | 0.65 | 0.60 |

Explicit strength wins. Weaker guides can allow more motion and more changes in framing or hand placement. Pose contact adds outlines from the original photo, so it may also preserve some background shapes. For a new background or a prepared skeleton use `control:pose`. Contact requires an updated local Headquarters adapter advertising `poseContact`, the same H3 control templates and built-in Canny and ImageBlend nodes. No new weights or permissions are required.

For `generative-art.create.v1`, use `"technique":"pose-contact"` and optionally `"motion":"dynamic"` on video. To specify the strength yourself use `production.control` with `{"kind":"pose","preserveEdges":true,"strength":1.1}` and one original photo. A supplied control object retains its own strength (default 1). The motion field also works on single generated clips without a guide.

## Pose, depth and composition

Send one clear PNG, JPEG or WebP guide, or use an approved reference in the same conversation.

| Goal | Example |
| --- | --- |
| Match a person's posture | Create a watercolor dancer matching this pose. control:pose strength:0.9 |
| Preserve distances | Keep the depth layers of this photo and turn the street into a winter market. control:depth |
| Preserve outlines and framing | Create a five-second video of this market at night. Match its composition. control:composition |
| Supply an existing map | Use this prepared edge map to paint a coastal village. |

Mention a pose map, depth map or edge map to skip guide extraction. A raw photo uses person keypoints, estimated depth or detected edges.
Use one control at a time. Strength must be greater than zero and at most 2. See the defaults above. Use a similar aspect ratio and a clearly visible
person for pose. The same guide applies throughout a video. Results can vary in identity, limb placement and detail.
For a reusable profile, supply one approved reference whose role matches the control. Add the control selector to the request.

For `generative-art.create.v1`, include one authorized source ID and `production` such as
`{"exports":[{"width":1024,"height":576}],"control":{"kind":"depth","prepared":false,"strength":0.85}}`.
Choose image or video as the media kind. Kai routes to enabled local control-to-image or control-to-video editing operations from Headquarters.
Configure the [H3 control workflows](https://github.com/CrosswiredStudios/C-Sweet/tree/main/samples/comfyui/minimax-h3) with output 9.
A legacy tagged local image workflow supports a prepared pose or depth map at default strength on older hosts.
Ordinary references, character swaps, keyframes, audio and multiple variants are separate requests.

## Media production

Install Headquarters with the media.production.v1 catalog entry and FFmpeg and FFprobe on the worker PATH. Configure an editing operation even for a local edit. Headquarters checks access through that operation and skips the provider call for a mechanical transform. The reasoning model still handles conversation. Use a vision-capable model for review and smart cropping.

### Creative profiles and delivery packs

Choose a direction with a profile keyword. Include the preset when you also want the listed export sizes. The pack uses a single render per variation. A preset and explicit dimensions must agree.

| Example | Exports |
| --- | --- |
| Draw a lighthouse. profile:marketing preset:social-pack | 1080x1080, 1080x1350, 1080x1920 |
| Draw an apple icon. profile:game preset:icon-pack | 1024, 512 and 256 pixel squares |
| Create a video cover image. profile:youtube preset:thumbnail | 1280x720 |
| Stage this room. profile:real-estate preset:listing | 1600x1200 with padding |

The owner can add guidance under profile:game or any other built-in profile in creativeProfiles, including presets that override the defaults. For a recurring original character, a kit like `{"character:pip":{"guidance":"Pip wears a red hat","palette":["FF0000"],"exclusions":["stripes"]}}` supplies guidance for character:pip. Use up to eight hex colors and twelve brief exclusions per kit. These cues influence the prompt. Check the final colors, subject consistency and any virtual staging before publication. Only include descriptions appropriate for the whole installation. Named image references still require approval and chat access.

### Reusable visual profiles

Connect a local ComfyUI H3 Image edit workflow in Headquarters. The operation must advertise reference editing. Use the media library to give the product image the name Kettle and the scene image the name Coast, and approve both. Keep both images in the same conversation.

In Kai's installation settings, merge this entry into **Visual profiles, brand kits and export presets** (`creativeProfiles`). Keep the existing entries.

```json
{
  "visual:harbor": {
    "revision": 3,
    "guidance": "Keep the red ceramic glaze and the white coastal lighthouse.",
    "palette": ["C52520"],
    "exclusions": ["lettering"],
    "references": [
      { "name": "Kettle", "role": "product" },
      { "name": "Coast", "role": "environment" }
    ]
  }
}
```

Ask "Create a 1024x576 image of the teapot on a stone ledge at dawn. visual:harbor". Reuse the selector in another brief to keep the same creative direction. Each picture has a fixed position. Supported roles are `identity`, `outfit`, `product`, `environment`, `style`, `composition`, `lighting` and `pose`. These are visual cues. Inspect fine details such as pattern placement, lettering and geometry before publication.

- Use lowercase keys such as `visual:harbor`, `character:pip` or `product:kettle`. A visual profile needs references. A character also needs guidance. Combine at most four distinct references. The revision defaults to 1. Increase it when changing the recipe.
- To lock an image, add `sha256` with the 64 hexadecimal digits of the original file hash to its reference. In PowerShell, use `(Get-FileHash -Algorithm SHA256 -LiteralPath ./kettle.png).Hash`. Without a pin, the current approved image of that name is used. Each request checks access again.
- For direct attachments, pin every hash and attach all files in profile order. For structured project work, include the selector in the brief and supply `sourceAssetIds` in that same order. Every file needs a pin and a current project grant. Profiles store no credentials or access grants.
- If the local workflow or a reference is missing, restore the operation or check the approval, chat and hashes. Kai will not silently switch to text generation. To animate the result, send a separate request using the finished still.

### Character replacement and reference video

Install the [dedicated ComfyUI workflows](https://github.com/CrosswiredStudios/C-Sweet/tree/main/samples/comfyui/minimax-h3) alongside the ordinary editing operations. Use a local ComfyUI connection and output node `9`. Keep the usual image and video edits as the defaults. Both dedicated workflows require Headquarters support.

| Request | Supply | Structured technique |
| --- | --- | --- |
| "Replace the character in the first picture with the character in the second. Keep the bicycle and market." | Scene first, identity second | `character-swap` with `mediaKind` set to `image` |
| "Create a new five-second video using both reference pictures. Show the character walking through the market." | One to four ordered PNG, JPEG or WebP stills | `reference-video` with `mediaKind` set to `video` |

For a saved character, configure a `character:pip` profile with guidance and one `identity` reference. Attach a scene and ask "Replace the character with character:pip." Kai resolves the approved identity in that chat. A two-picture swap profile must supply `composition` or `environment` first, then `identity`. For a project, supply both project assets in that order. Pin every profile image that comes from the project.

For reference video, try "Create a new five-second tracking shot of character:pip on the pier." The model may compose a new starting frame. To animate the exact first frame, ask to animate that still separately. Keep first/last frame control, audio, variants and shot sequences separate. Review facial detail, clothing and motion before publication. Character replacement edits a still image and can change surrounding pixels.

### Storyboard and video direction

Ask "Storyboard a 6-second film in two shots about a yellow paper plane." Kai drafts a shot list without generating media. The original requester can approve the latest proposal in the same chat by sending its displayed approval phrase. The code checks authorship, contents and requester against retained messages. Editing a proposal requires a fresh request. Choose two to twelve shots at two to ten seconds each. With no duration Kai plans five seconds per shot. A connected seeded text-to-video operation must support variable duration. The continuous export uses straight cuts. Describe recurring subjects in every shot for continuity.

For structured video calls supply a production object with shots (two to six visual prompts), shotSeconds and exports with matching total seconds. Direct structured generation uses the caller's existing media authority. The interactive approval flow applies to chat storyboards.

For an existing clip try Add caption 0-2 "The shore" and caption 2-4 "Morning". Use seconds and double quotes. Make timing edits separately. For a new clip specify firstLast with two ordered stills or generateAudio to decode a synchronized soundtrack on a compatible local workflow. Speech content can vary. Neither automatic transcription nor exact voice synthesis is assumed.

### Directed editing

Select a generated still in the current chat library and choose Paint mask. Paint the area to replace, enter a brief and add it to the draft. Review both attachments before sending. For structured inpaint requests pass the image first and a same-size black and white PNG mask second. White areas accept the new pixels with soft edges. Masked editing uses the configured image edit model and compositing, so a subject that moves may produce a seam.

Use replace-background for a new setting or outpaint to add 128 pixels on each side. For reference use one to four distinct stills in order and describe each role. The local adapter supports the H3 Image edit workflow. Other providers can still supply tagged specialized operations. AI editing requires an updated host.

### Approved references

Give an image a unique name in the media library and approve it. Use reference "Elena" in this chat to select it. A named reference must be present in retained chat attachments and the latest 200 authorized jobs for this installation. Only names of approved results are shared for discovery. Names, tags and approval never grant access to another conversation.

### AI image tools

- "Create a red teapot on a transparent background." Kai requests new artwork and a verified cutout in one provider job.
- "Remove the background from this image." Attach one still, select a library image or refer to a previous result. The subject keeps its original size unless you specify dimensions.
- "Use AI to upscale this image 2x." Choose 2x (default) or 4x. Exact export sizes still apply after enlargement. An ordinary resize uses the local export path.

These requests need Headquarters with imageTools in media.production.v1, a local ComfyUI image generation or editing operation with SaveImage selected, and the matching BiRefNet or Real-ESRGAN weights documented with the H3 samples. Existing source edits use the image tools directly without diffusion. Supply a still PNG, WebP or JPEG. For AI enlargement, first resize sources larger than 1,048,576 pixels or 2048 pixels per side. Use PNG or WebP output to preserve transparency. A failed foreground check asks for a clearer subject. Processing a second tool takes a follow-up request.

For generative-art.create.v1, use mediaKind image and production such as
`{"exports":[{"format":"png"}],"imageTool":"cutout","localOnly":true}`.
Omit sourceAssetIds for a new transparent illustration or supply one authorized image to remove its background. For enlargement use one image and imageTool upscale2x or upscale4x. The agent also accepts technique transparent, remove-background or upscale. These three use the local image tools in place of a workflow name tag.

Examples to send in Communications

- Create two variations of a lighthouse at dawn, 1920x1080 WebP, seed 54.
- Smart crop option two to 1080x1350. Keep the lighthouse visible.
- Resize this image to 1280x720 and 800x800 without cropping.
- Add title "Beacon" at the bottom in #FFFFFF.
- Trim this video from 2 to 5 seconds at 30 fps.
- Stabilize this video.
- Crop this video to 540x960 and follow the lighthouse.
- Extend this video by five seconds with a slow pan.
- Extract the last frame as PNG.
- Review this video for composition and artifacts.
- Create a watercolor of a harbor. Start in 30 minutes.

### Video framing

In Communications, use Media tools, then Stabilize or Export at exact size and Follow subject. Edit the draft to name the subject before sending. A smart crop uses a fixed focus. Follow subject uses six frames from the original timeline. A vision model estimates the center within each frame. The worker interpolates those centers, keeps the crop inside the source and accounts for a trimmed start. Fast movement, occlusion and cuts between samples can cause drift. If the subject is ambiguous, identify it more clearly or choose a fixed crop. A failed request can be sent again as a new message.

Use one MP4 or WebM up to two minutes and 16 megapixels. Visual following accepts up to 25 MiB and requires a model that accepts six images. Stabilization uses FFmpeg deshake and does not require visual analysis. Both require videoMotion from the media.production.v1 catalog. Use a sized cover crop for following. Apply looping, rotation, flips, fixed pixel crops and joins separately.

For structured local video edits, set stabilize on an export or supply subjectPath as six objects with x and y values from 0 to 1 measured from the top left. Each point corresponds to the midpoint of one of six equal time intervals before trimming. An example request fragment follows.

    {"local":true,"exports":[{"width":540,"height":960,"stabilize":true,
      "subjectPath":[{"x":0.2,"y":0.5},{"x":0.3,"y":0.5},{"x":0.4,"y":0.5},
                     {"x":0.5,"y":0.5},{"x":0.6,"y":0.5},{"x":0.7,"y":0.5}]}]}

### Scheduling

For one delayed start use 1 to 1440 minutes or 1 to 24 hours. Structured callers can set delayMinutes on production. Schedule assignments at the work item level. A review-only assignment checks project evidence and returns findings without rendering.

The output dimensions are separate from the generation canvas. A large delivery can include Lanczos resampling. Ask for an AI upscale for model-based enhancement. Cover crops by default, contain pads, and stretch requires an explicit request. Use crop rectangle x,y,width,height for a pixel crop from the upper left. A smart crop chooses a fixed focus from visual evidence. Video review samples six frames and cannot guarantee motion continuity.

For structured requests, add a production object to generative-art.create.v1 and supply authorized sourceAssetIds for edits. For example, to preserve the whole composition and make a second square crop, use

    {"local":true,"combine":"single","exports":[
      {"width":1280,"height":720,"fit":"contain","format":"webp"},
      {"width":800,"height":800,"fit":"cover","anchorX":0.25,"format":"png"}
    ]}

See MediaExport for the allowed fields. Local combinations are single, grid, overlay, join and crossfade. To continue an MP4 or WebM, use mediaKind video, one source, local false and combine extend. Seconds specifies added duration. The worker sends the last frame to image-conditioned video generation and joins the returned continuation. In other specialized workflows use the technique key with a matching [technique] tag in the owner-configured operation name. The tag selects an existing workflow and supplies no models or weights. Missing workflows produce an actionable error.

### Optional installation settings

| Key | Behavior |
| --- | --- |
| brandGuidance | Add visual direction to generation prompts. |
| creativeProfiles | JSON with visual references, character, enterprise, company, project, product and campaign guidance, typography, watermark text and named export presets. |
| maxOutputs | Cap variations times export sizes from one through four. |
| localMediaOnly | Restrict media rendering to local ComfyUI. Configure reasoning and vision separately. |
| reviewOutputs | Review direct chat results with authorized media references. Drafts skip review. |

Profiles merge in that order. Use project:<workstream GUID>, product:<name> and campaign:<name> keys. The project comes from the assignment. Mention product:atlas, campaign:launch or preset:hero in the brief. A named preset replaces the export list.

    {"company":{"guidance":"Use ocean blues","font":"Serif","color":"FFFFFF"},
     "campaign:launch":{"watermark":"Beacon","presets":{"hero":[
       {"width":1920,"height":1080,"format":"webp","maxBytes":600000}]}}}

For a local, single-output text generation in direct chat, request production quality and end with a separate sentence "Allow one correction." Only a material defect may trigger a second generation. A retry uses its own stable request key. Audio tracks can be retained or muted. Soundtrack generation, speech, pose control and similar techniques need dedicated provider workflows.

Worker limits include 8192 pixels per edge, 16 megapixels, even video dimensions, 120 seconds per export and 128 MiB per file. Local encoding has a 90-second timeout. If the byte limit cannot be met, reduce the dimensions or choose WebP. Enable opt-in live model tests with KAI_LIVE=1, CSWEET_TEST_MODEL_URL and CSWEET_TEST_MODEL_MODEL. For live visual review point KAI_VISION_FIXTURE at a test PNG. For the live framing test point KAI_VIDEO_FIXTURE to the directory of six numbered lighthouse JPEG samples produced by MediaFinisherTests. KAI_MOTION_PLAN optionally names the JSON output for the platform handoff test.

## Run locally

```powershell
dotnet test
dotnet run --project src/CSweet.Agent.GenerativeArtist.ComfyUI -- --self-test
```

The tests and self-test run in memory without C-Sweet credentials. They need `CSweet.Agent.SDK`
5.55.0 from the configured NuGet feed.

## Install

Select Kai in the first-party catalog and install the reviewed release. Use Installed Agents to update an existing installation. Approve the listed capabilities and configure reasoning before activating Kai.

## Release notes

See [releases](releases/README.md). Add a matching note with every version change.

## Educational storyboards

`generative-art.storyboard.v1` returns four visual prompts with matching sound cues for a reviewed explainer. Kai plans the shots from the supplied evidence and script. Rendering requires a separate request after approval.
