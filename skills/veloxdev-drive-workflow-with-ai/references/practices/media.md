# Multimodal messages

Media belongs in a **user message**. An OpenAI-compatible chat-completions tool message has a text channel only, so an image returned by an `AIFunction` reaches the model as base64 JSON, not as pixels. A screenshot tool returns its report (or a path) and the host sends the payload back as a user turn.

```csharp
using VeloxDev.AI;

var media = await AgentMedia.FromFileAsync("frame.png");
var message = await AgentMessage.CreateUserAsync(
    "What is wrong with this frame?", [media], AgentMediaOptions.CreateDefault());

var response = await agent.RunAsync(message, session);

// The same, one call: validate, build the user message, run.
var response2 = await agent.RunWithMediaAsync("Describe it", [media], options);
```

## The types

| Type | Role |
|---|---|
| `AgentMedia` | A validated payload. `FromBytes` / `FromFile` / `FromFileAsync` / `FromStream` / `FromStreamAsync` / `FromDataUri`; exposes `Kind`, `Format`, `MediaType`, `Width` / `Height`, `ByteCount`, `ToContent()`. |
| `AgentMediaOptions` | The limits and the codec seam: `AllowedKinds`, `AllowedMediaTypes`, `MaxBytesByKind`, `MaxBytes`, `MaxWidth` / `MaxHeight`, `StrictMediaType`, `AllowAnimated`, `Transcoder`, `TranscodeFormat`, `TranscodeQuality`. `CreateDefault()` and `CreateVisionDefault()` ship presets. |
| `IAgentMediaContent` | What a message accepts: `AgentMedia` for local bytes, `AgentMediaReference.FromUrl(...)` for a remote URL. |
| `AgentAttachment` | The transcript's display record — name, media type, byte count, URI — not the bytes. |
| `IAgentMediaTranscoder` | The host's codec. `DelegateAgentMediaTranscoder` wraps a lambda; `AgentMediaTranscodeRequest` carries the reason and the target limits. |
| `AgentMessage` | Builds the user `ChatMessage`: `User(text, media)`, `CreateUser(text, media, options)`, `CreateUserAsync(text, media, options, ct)`. |
| `AgentMediaAgentExtensions` | `RunWithMediaAsync` / `RunStreamingWithMediaAsync` on `AIAgent`, validating before the request is sent. |

## Rules

⚙ **Bytes win over the declared media type.** `FromBytes` / `FromFile` sniff the container, canonicalise the media type and read image dimensions. A wrong `mediaType` is corrected; setting `AgentMediaOptions.StrictMediaType` turns the contradiction into `AgentMediaException` instead. Declaring an image whose bytes are not a recognised image throws at construction.

⚙ **The library ships no codec.** A payload that exceeds a kind's bytes, the dimensions, the allowed media type, or the animation policy is rejected (`AgentMediaError.TranscoderRequired`) unless `AgentMediaOptions.Transcoder` is set. `Normalize(options)` validates synchronously; `NormalizeAsync(options, ct)` converts or shrinks through the transcoder.

⚙ **Text is inlined, not sent as a data file.** `ToContent()` sends `Kind == Text` as `TextContent` with a short name header, because the OpenAI adapter drops a non-image/audio/PDF `DataContent`. `CreateVisionDefault()` caps images at 1280×720 for cost.

⚙ **A remote reference skips the download.** `AgentMediaReference` implements `IAgentMediaContent` as `UriContent`; only `http` / `https` are accepted, and the media type must be known (explicit or from the extension).
