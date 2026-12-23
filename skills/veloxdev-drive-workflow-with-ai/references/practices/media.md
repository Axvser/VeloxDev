# Multimodal messages

Media belongs in a **user message**. An OpenAI-compatible chat-completions tool message has a text channel only, so an image returned by an `AIFunction` reaches the model as base64 JSON, not as pixels. A screenshot tool returns its report (or a path) and the host sends the payload back as a user turn.

```csharp
using Microsoft.Agents.AI;
using VeloxDev.AI;

// agent: AIAgent
var media = await AgentMedia.FromFileAsync("frame.png");
var options = AgentMediaOptions.CreateDefault();
var message = await AgentMessage.CreateUserAsync(
    "What is wrong with this frame?", new[] { media }, options);

var session = await agent.CreateSessionAsync();
var response = await agent.RunAsync(message, session);

// One call: validate, build the user message, run.
var response2 = await agent.RunWithMediaAsync("Describe it", new[] { media }, options, session);
```

## The types

| Type | Role |
|---|---|
| `AgentMedia` | A validated payload. `FromBytes` / `FromFile` / `FromFileAsync` / `FromStream` / `FromStreamAsync` / `FromDataUri`; exposes `Bytes`, `Kind`, `Format`, `MediaType`, `Name`, `Width` / `Height`, `ByteCount`, `IsAnimated`, `ToContent()`. |
| `AgentMediaOptions` | The limits and the codec seam: `AllowedKinds`, `AllowedMediaTypes`, `MaxBytesByKind`, `MaxBytes`, `MaxWidth` / `MaxHeight`, `StrictMediaType`, `AllowAnimated`, `Transcoder`, `TranscodeFormat`, `TranscodeMediaType`, `TranscodeQuality`. `CreateDefault()` and `CreateVisionDefault()` ship presets. |
| `IAgentMediaContent` | What a message accepts: `AgentMedia` for local bytes, `AgentMediaReference.FromUrl(...)` for a remote URL. |
| `AgentAttachment` | The transcript's display record — name, media type, byte count, URI — not the bytes. |
| `IAgentMediaTranscoder` | The host's codec. `DelegateAgentMediaTranscoder` wraps a lambda; `AgentMediaTranscodeRequest` carries the reason and the target limits. |
| `AgentMessage` | Builds the user `ChatMessage`: `User(text, media)`, `FromContents(contents...)`, `CreateUser(text, media, options)`, `CreateUserAsync(text, media, options, ct)`. |
| `AgentMediaAgentExtensions` | `RunWithMediaAsync` / `RunStreamingWithMediaAsync` on `AIAgent`, validating before the request is sent. |
| `AgentMediaException` | Carries `AgentMediaError` (`Empty`, `UnknownFormat`, `UnsupportedKind`, `UnsupportedMediaType`, `MediaTypeMismatch`, `TooLarge`, `TooWide`, `Animated`, `InvalidDataUri`, `InvalidUrl`, `TranscoderRequired`, `TranscodeFailed`, `InvalidTranscoderResult`). |

## Rules

⚙ **Bytes win over the declared media type.** `FromBytes` / `FromFile` sniff the container, canonicalise the media type and read image dimensions. A wrong `mediaType` is corrected; setting `AgentMediaOptions.StrictMediaType` turns the contradiction into `AgentMediaException` instead. Declaring an image whose bytes are not a recognised image throws `UnknownFormat` at construction.

⚙ **Defaults.** `MaxBytesByKind`: 10 MiB images, 25 MiB audio/documents, 100 MiB video, 2 MiB text, 10 MiB binary; `MaxBytes` 25 MiB is the fallback; `MaxWidth` / `MaxHeight` 4096; `AllowedKinds` contains image/audio/video/document/text (binary is opt-in); `StrictMediaType` and `AllowAnimated` are off; no transcoder is configured.

⚙ **The library ships no codec.** A payload that exceeds a kind's bytes, the dimensions, the allowed media type, or the animation policy needs a transcode. `Normalize(options)` validates synchronously and returns this payload when acceptable; otherwise it throws `AgentMediaException` with the specific `AgentMediaError` (`TooLarge`, `TooWide`, `Animated`, …), or `TranscoderRequired` when a transcoder is configured but a synchronous call cannot run it. `NormalizeAsync(options, ct)` converts or shrinks through `AgentMediaOptions.Transcoder` and throws `AgentMediaException` when no transcoder is configured or the result still breaks a limit. `CreateUser` uses `Normalize`; `CreateUserAsync` and `RunWithMediaAsync` use `NormalizeAsync`.

⚙ **Text is inlined, not sent as a data file.** `ToContent()` sends `Kind == Text` as `TextContent` with a short name header, because the OpenAI adapter drops a non-image/audio/PDF `DataContent`. `CreateVisionDefault()` sets the image limits to 1280×720; pair it with a transcoder to shrink larger frames.

⚙ **A graph-scope transcoder is picked up by `scope.CreateMediaOptions(options)`.** It fills `options.Transcoder` from an `IAgentMediaTranscoder` registered in the tree's graph scope (`GraphServices.AddSingleton<IAgentMediaTranscoder, ...>`); an explicit `options.Transcoder` wins.

⚙ **A remote reference skips the download.** `AgentMediaReference` implements `IAgentMediaContent` as `UriContent`; only `http` / `https` are accepted, and the media type must be known (explicit or from the extension).
