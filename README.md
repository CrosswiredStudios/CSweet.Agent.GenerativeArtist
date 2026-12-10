# Generative Artist

Creates AI-generated images and video from a brief using the company's connected generative media providers.

| Setting | Value |
| --- | --- |
| Agent ID | `com.csweet.generative-artist` |
| Agent version | `0.1.0` |
| Role | `artist` (core artist family; also fills `game-artist` seats) |
| Specializations | `generative-media`, `image-generation`, `video-generation` |
| Capabilities | `generative-art.create.v1`, `generative-art.result.v1` |
| Requires a project | Yes |
| Default activation | `OnDemand` |
| Web access | `None` |
| SDK | `CSweet.Agent.SDK` 5.53.0 |

## What it does

The Generative Artist is a generic, hireable artist for any business. It takes a brief, writes a
prompt for the connected provider, queues the generation, and reports the result. It produces AI
media only. People may hire human artists alongside it, so every output carries an explicit
AI-generated disclosure with the provider, operation, prompt and agent version.

- `generative-art.create.v1` queues an image or video for a project. Supplying `sourceAssetIds`
  turns the request into an edit. Returns the job ID, the prompt used, and the disclosure.
- `generative-art.result.v1` reads a queued job's status and produced assets, with the disclosure.

## Role family

The agent declares the core `artist` role. From SDK 5.53.0, `RoleTaxonomy` treats `game-artist` as
part of the `artist` family. A game studio's Producer hiring for `game-artist` can therefore select
either this agent or the specialized Video Game Artist. Preferred specializations such as
`video-game-development` still rank the specialized agent first. `technical-artist` and
`game-art-director` are separate roles.

## Division of work between code and model

Following the platform's model output contracts, code owns provider selection, the operation type
key, dimensions, idempotency and provenance. The configured reasoning model only rewrites the brief
into `prompt` and `negativePrompt`. Without a reasoning model, the brief is used as the prompt.

## Requested permissions

| Capability | Why |
| --- | --- |
| `platform.media-provider.catalog.read.v1` | Find a connected provider that offers the requested operation. |
| `platform.media-job.request.v1` | Queue a generation or edit for an assigned project. |
| `platform.media-job.read.v1` | Report job status and produced assets. |
| `platform.media-job.cancel.v1` | Cancel a generation the requester no longer wants. |
| `platform.media-asset.reference.v1` | Reference project media for edits and hand-off. |
| `platform.llm.chat-stream.v1` | Optional prompt writing and delegation replies. |

The template's standard delegation, tracking, coordination and calendar grants are also requested.
Manifest declarations never grant access; the owner approves them at hire time.

## Known platform dependencies

See `docs/implementation/features/generative-artist-agent.md` in the C-Sweet repository. In short:
media jobs must belong to a project, job completion does not yet raise an event, and generated
assets need their project recorded before an agent can reference them.

## Run locally

```powershell
dotnet test
dotnet run --project src/CSweet.Agent.GenerativeArtist -- --self-test
```

The tests and self-test run in memory without C-Sweet credentials. They need `CSweet.Agent.SDK`
5.53.0 from the configured NuGet feed.

## Install

Keep `csweet-plugin.json` at the repository root. Import a reviewed GitHub commit in C-Sweet, or
place the repository directly under the configured local agent catalog. Review the source, grants,
and activation mode before approving installation.

## Release notes

See [releases](releases/README.md). Add a matching note with every version change.
