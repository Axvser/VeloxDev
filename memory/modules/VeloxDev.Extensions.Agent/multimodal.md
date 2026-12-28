# VeloxDev.Extensions.Agent — 多模态输入

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Media/`（入口 `AgentMedia.cs`、`AgentMessage.cs`、`AgentMediaOptions.cs`；其余为识别、附件、转码契约与异常）。
> 测试：`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Media/`。

---

## 一、解决什么，不解决什么

MAF / M.E.AI 把多模态内容当普通 `AIContent`：本地字节用 `DataContent(bytes, mediaType)`，远程用 `UriContent(url, mediaType)`，放进 **user** `ChatMessage`。这一层补宿主边界：按字节识别容器与种类、纠正错误 MIME、读取图片尺寸、按种类执行格式/字节/尺寸策略、发送前经过宿主转码器。

支持的 kind：Image / Audio / Video / Document / Text / Binary。识别范围见 `AgentMediaFormats.Detect`：图片 PNG/JPEG/WebP/GIF/BMP/TIFF/AVIF/HEIC/SVG；音频 MP3/WAV/FLAC/Ogg/AAC/M4A；视频 MP4/WebM/MKV/AVI/MPEG/QuickTime/FLV；文档 PDF/RTF/Office/OpenDocument/EPUB；文本 plain/Markdown/HTML/CSV/JSON/XML；其余为 Binary（默认不在 `AllowedKinds`）。

它**不做**像素/音频/视频编解码。编解码归宿主（WPF、Avalonia/SkiaSharp、MAUI、ffmpeg 各有），转码走 `IAgentMediaTranscoder`。

---

## 二、契约

- **字节胜过声明。** `AgentMedia.FromBytes` 嗅探容器；`image/jpg` 等归一化，冲突时 `MediaType` 取字节结论，声明留在 `DeclaredMediaType`；`StrictMediaType = true` 时冲突抛 `MediaTypeMismatch`。声明为 image 但字节是另一类可识别容器（如 PDF）⇒ `FromBytes` 抛 `UnknownFormat`。
- **只放 user 消息。** OpenAI 兼容 chat-completions 的 tool 消息只有文本通道；`AIFunction` 返回的 `DataContent` 到模型那里是一段 base64 JSON，不是像素/声音/文档。截图或音频工具返回报告/路径，宿主用 `AgentMessage` 把载荷作为 user 轮发回。
- **不认识的容器**：声明为 image 但字节没有可识别魔数 ⇒ 仍记为 Image、`Format = Unknown`；`Normalize` 要求转码（`UnrecognizedFormat`），没有转码器就抛 `UnknownFormat`，不按声明类型直接发。非图片声明且无魔数 ⇒ 信任声明，仍受 kind/类型/字节策略约束。无声明 ⇒ 合法 UTF-8 文本记 `text/plain`，不是合法 UTF-8 文本时记 `application/octet-stream` / Binary（`AllowedKinds` 需显式加入）。`AgentMediaReference` 不下载 URL，字节正确性归 provider；只接受 http/https。
- **后缀是提示，不是事实**：`FromFile` 把 `.md` 映射到 `text/markdown`，常见源码/配置后缀（`.cs`、`.py`、`.ts`、`.yaml` 等）映射到 `text/plain`；文本类提示只在字节真的像文本时接受，二进制文件改名 `.md` 会落回 Binary。显式 `mediaType` 压过后缀；已识别魔数压过两者；未知后缀交内容启发式。
- **按 kind 的策略**（`AgentMediaOptions`）：`AllowedKinds`（Binary 需显式加入）、`AllowedMediaTypes`（`null` = 该 kind 任意类型；默认是各 provider 常见子集）、`MaxBytesByKind`（Image 10 MiB / Audio 25 / Video 100 / Document 25 / Text 2；Binary 10）、图片的 `MaxWidth` / `MaxHeight`（默认 4096）与 `AllowAnimated`（默认 false）。
- **转码目标**（`ChooseTarget`）：JPEG 源保持 JPEG；静止 WebP 在允许时保持 WebP；动画取首个允许的 PNG/JPEG/WebP；其余图片走 `TranscodeFormat`（默认 PNG）或首个允许格式；非图片走 `TranscodeMediaType`（`null` = 源类型重编码，目标 kind 不在 `AllowedKinds` 时拒绝）。转码结果再次校验 kind/类型/字节/尺寸/动画。
- **附件是显示记录**：`AgentTurnStarted.Attachments` / `AgentTranscriptEntry.Attachments` 只携带 name / mediaType / byteCount / uri；`AgentAttachment.Kind` 从 mediaType 推导；`ToMarkdown` 渲染 `附件：…`。
- **`AgentMessage.FromContents`** 是未包装 `AIContent` 的逃生口（自定义内容、`FunctionResultContent`），不做校验。

---

## 三、踩过的坑（依据在代码与下列 URI）

| 坑 | 事实 |
|---|---|
| 没有 `ImageContent` | M.E.AI 只有 `TextContent` / `DataContent` / `UriContent` |
| 工具结果带媒体无效 | tool 消息只有文本通道；载荷由宿主作为 user 消息补发 |
| MIME 必须正确 | `image/png` / `image/jpeg` / `audio/mpeg` / `application/pdf` 等，不要统一 `application/octet-stream` |
| 容器与 kind 可能多义 | ISO BMFF / EBML 同时承载音频和视频，ZIP 同时是压缩包与 OOXML/ODF；用声明类型细化，字节仍决定容器 |
| base64 膨胀 | 约 +33%；字节上限量原始字节，请求体更大 |
| 会话历史重复计费 | 媒体留在 `AgentSession` 历史里，后续每轮可能再次计费；长会话只发必要载荷 |
| 模型未必消费该模态 | endpoint 接受 `image_url` / 音频 / 文件块 ≠ 模型支持；按模型确认能力 |
| 动画 | GIF/WebP 动画默认拒绝；转成静帧或显式 `AllowAnimated` |
| 远程载荷 | 只接受 http/https；`file:` 由宿主读字节后走 `FromBytes` |
| 逐字视频/长音频 | 转码是宿主职责；库只提供目标 kind/类型、字节与尺寸限制 |

外部协议事实的 URI 来源：
- OpenAI file inputs: <https://developers.openai.com/api/docs/guides/file-inputs>
- OpenAI Chat Completions reference: <https://platform.openai.com/docs/api-reference/chat/create>
- Anthropic vision: <https://docs.anthropic.com/en/docs/vision>
- Anthropic PDF support: <https://platform.claude.com/en/build-with-claude/pdf-support>
- MAF multimodal: <https://learn.microsoft.com/agent-framework/agents/multimodal>
- M.E.AI AIContent: <https://learn.microsoft.com/dotnet/api/microsoft.extensions.ai.aicontent>
