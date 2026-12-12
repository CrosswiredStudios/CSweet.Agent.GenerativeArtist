# Generative Artist

Creates AI-generated images and video from a brief using the company's connected generative media providers.

| Setting | Value |
| --- | --- |
| Agent ID | `com.csweet.generative-artist` |
| Agent version | `0.2.0` |
| Role | `artist` (core artist family; also fills `game-artist` seats) |
| Specializations | `generative-media`, `image-generation`, `video-generation` |
| Capabilities | `generative-art.create.v1`, `generative-art.result.v1`, `work.execution.run` |
| Requires a project | No |
| Default activation | `OnDemand` |
| Web access | `None` |
| SDK | `CSweet.Agent.SDK` 5.55.0 |

## What it does

The Generative Artist is a generic, hireable artist for any business. It takes a brief, writes a
prompt for the connected provider, queues the generation, and reports the result. It produces AI
media only. People may hire human artists alongside it, so every output carries an explicit
AI-generated disclosure with the provider, operation, prompt and agent version.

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
key, dimensions, idempotency and provenance. The required reasoning model interprets requests, drafts prompts and asks for clarification. Code resolves one attached or recent image from the authorized conversation.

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

## Run locally

```powershell
dotnet test
dotnet run --project src/CSweet.Agent.GenerativeArtist -- --self-test
```

The tests and self-test run in memory without C-Sweet credentials. They need `CSweet.Agent.SDK`
5.55.0 from the configured NuGet feed.

## Install

Select Kai in the first-party catalog and install the reviewed release. Use Installed Agents to update an existing installation. Approve the listed capabilities and configure reasoning before activating Kai.

## Release notes

See [releases](releases/README.md). Add a matching note with every version change.
