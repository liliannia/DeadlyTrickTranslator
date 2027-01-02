# DeadlyTrickTranslator

Fan-made BepInEx 5 mod for **Deadly Trick 0.2.6b (Steam; 0.2.5a compatibility logic kept where possible)** — chat/radio/device/voice translation, STT, local model fallback, voice changer (DSP + optional RVC), in-game music player, image sharing, link/emoji enhancement, chat moderation, admin commands, security checks, and Trial debate AI analysis.

Version: **1.0.8-beta（DLL MD5 `16A632000682DB432AAF50D66BBC6DFB`）**  
GitHub: https://github.com/liliannia/DeadlyTrickTranslator  
Source/release packaging: **source-available package（源码公开版）**. This is not distributed as an OSI-approved open-source repository because the project license contains a No-Claude restriction; no game files, no BepInEx binaries, no compiled DLL/EXE are included in the source package.

> Independent fan project. Not affiliated with or endorsed by the Deadly Trick developers/publishers, Steam, Unity, BepInEx, or any third-party service.

## Repository Contents

```text
src/                         C# source files (namespace DeadlyTrickTranslator), including FieldChatTranslation.cs
DeadlyTrickTranslator.csproj Project file (references game/BepInEx DLLs by path)
installer/                   Installer source (Installer.cs, app.manifest) + install/uninstall scripts
config_template/             Default config.json / endpoints.json / aliases.json (no secrets)
build_pack.ps1               Build + package script (expects local BepInEx core + game)
build_installer.ps1          Build 安装.exe from installer source
LICENSE                      MIT-No-Claude License (MIT + No-Claude Addendum)
NOTICE                       Project/upstream notice
THIRD_PARTY_NOTICES.md       Third-party components, licenses, LGPL-2.1 compliance notes
THIRD_PARTY/                 Full license texts (BepInEx, Doorstop, HarmonyX, MonoMod, Cecil, Steamworks.NET, Newtonsoft.Json, Protobuf)
THIRD_PARTY_SERVICES.md      External APIs / optional downloads and their terms
PRIVACY.md                   Local data and network transmission notes
AI_DISCLOSURE.md             AI-assisted development disclosure
```

## Features (v1.0.8-beta highlights)

- **Deadly Trick 0.2.6b adaptation**: added **FieldChat** translation for task/investigation phases (Survive/Detective) where `UI_FieldChat` / `FieldChatBubbles` show temporary world bubbles with no chat-history box:
  - incoming non-native messages are translated to native language and replace the sender's bubble (pure numbers/symbols/emoji/URLs skipped);
  - outgoing messages are translated to target language; local own bubble appends `【译文】` = a back-translation of the sent target-language output into native language for proofreading (NOT the original native input; local-only, never sent);
  - per-player sequence discards stale translations.
- **Trial debate AI assistant (redesigned)**: during Trial/Discuss a top-left `AI 汇总分析 / 投票建议` button collects current debate chat messages and asks the configured LLM (or local llama fallback). Result window shows **Conclusion first** (recommended player + 0-100 confidence bar in green/yellow/red) and **Analysis** below (speaker summaries, contradictions, credibility ranking, reasons, risk notes); local-only, nothing sent to chat.
- **Auto-vote concierge (`TrialAutoVote`, default OFF in F9 Translation)**: when enabled and the local player has voting rights in VotePhase, auto-weights the debate-chat discussion consensus with the AI analysis conclusion (recommended player + confidence) via the game's native submit path. It does **not** read or exploit other players' votes (vote results are hidden until all votes finish; no hidden-information use / no cheating).
- **Developer-sponsored API keys (default ON in F9 Translation)**:
  - 5 developer DeepL Free keys + 5 developer SiliconFlow STT keys, stored as AES-256-CBC + HMAC-SHA256 ciphertext with fragmented/obfuscated runtime key reconstruction;
  - auto-rotation/load distribution with cooldowns: invalid developer keys are skipped (429 -> 20s; 5xx/network -> 10s; 401/403/456 -> 300s then auto-retry) and logged once by key number (e.g., `开发者 DeepL Free Key #3 失效`), no repeated log spam;
  - on service enable logs whether developer key #N, user key, or fallback is used;
  - developer keys are **public-benefit free shared keys, provided as-is with NO guarantee of availability, quota, speed, or stability**; they may expire or be rotated at any time — do not abuse;
  - SiliconFlow developer keys are used **only for STT** and **only for the default free model `FunAudioLLM/SenseVoiceSmall`** (never for LLM); all failing falls back to local Whisper. DeepL failure falls back to Google/Bing;
  - F9 API/Keys tab toggle behavior: default ON; auto-disables **once** when the user configures their own DeepL Free/DeepL Pro/STT key; user may manually re-enable it — when manually ON, developer keys are used and the user's own configured key is ignored but **not deleted**; turning the toggle OFF immediately restores use of the user's own key;
  - Security note: 256-bit symmetric encryption provides ~128-bit post-quantum (Grover) strength for stored ciphertext, but a standalone BepInEx client must decrypt keys locally, so a determined reverse engineer can still extract them. True server-side secrecy requires a proxy service; do not treat embedded keys as unextractable.
- **Fast Mode (F9 Translation toggle, default OFF)**: skips LLM voice calibration, FieldChat back-translation proofreading and other extra latency steps; when using developer-sponsored keys, the separate LLM calibration step is always skipped (STT does not require an LLM to be configured). STT timeout is 12s; failure attempts are capped at 2 (Fast Mode) / 3 (normal); key cooldowns shortened (429=20s, 5xx/network=10s, 401/403/456=300s then auto-retry); DeepL tries at most 2 keys per request before falling back to Google/Bing to avoid long serial waits.
- **GitHub & update checker**: Notice page adds GitHub button (https://github.com/liliannia/DeadlyTrickTranslator), manual `Check for Updates` button, and automatic startup check (GitHub latest release tag vs `PluginVersion`); GitHub release packages from v1.0.8-beta onward must use matching tags such as `v1.0.8-beta`.
- **SteamNetworkingMessages no-image spam fix**: host DTI2 announcements are skipped when `ImageHostEnabled` is true; Steamworks-not-initialized ticks return silently; failed sends use 15s per-peer backoff and 30s log throttle to prevent queue/log flooding.
- **FieldChat hotfix**: registered `Patch_FieldChatBubbleShow` in the Harmony patch list (fixes solo practice / normal matches showing no appended translation hint).
- **Reconnect fix for 0.2.6b**: send `S_ENTER_GAME` before `RevertDummy`/roster broadcast to prevent the new `S_PLAYER_ROSTER`/`ApplyRoster` path from inserting self into `PlayerManager._cache` before MyPlayer spawn (which broke input/Space tablet and UI); resend native private/body state (`SoloLabResendBodyState` / `SoloLabResendOwnerState`), scoreboard, black notifications, cooldowns, area/arrows, etc.
- **Own voice speed/accuracy optimization**:
  - LLM translation mode now performs STT correction + translation in **one LLM request** (`LlmTranslateVoiceCombined`) instead of two serial calls;
  - non-LLM modes use a short 4-second LLM correction timeout, no local fallback for correction, tighter max tokens, and automatically use raw STT text if correction times out;
  - own voice has a separate queue/worker so it is no longer blocked behind other players' voice translations;
  - output token cap and timeout are trimmed for voice translations; detailed elapsed-time diagnostics are logged.
- **Chat translation**: outgoing/incoming normal chat, device/computer chat, Radio/SecretChat, and FieldChat; preserves original text and appends translation; 100-char chunking; cache snapshot + journal persistence.
- **Voice**: per-player STT (Dissonance playback taps), multi-speaker VAD/queue, LLM context calibration for own voice, optional local Whisper/llama.cpp fallback.
- **Translation filter**: pure numbers, pure symbols/punctuation, and pure emoji are no longer sent to translation APIs (avoids spam/API calls).
- **Voice changer**: built-in DSP presets/pitch and optional RVC HTTP bridge.
- **Music player**: NetEase search/playlist import/cache/playback (optional lossless FLAC → WAV).
- **Images**: inline chat images, click-to-enlarge, retry, cache limits, host image toggle, **freeimage.host/iili.io upload with `[IMG:url]` compatibility** and Steam/LAN fallback.
- **Chat enhancement**: emoji shortcodes, Ctrl+click links, bare-domain detection, image tokens excluded from translation.
- **Moderation/admin**: host word filter, admin list, `!kick` / `!start` / `!help` commands.
- **Security**: local rules, Phishing Army feed, optional VirusTotal key, Windows AMSI antivirus checks.

## Requirements

- Windows 10/11 x64, Steam copy of **Deadly Trick 0.2.5a**.
- .NET SDK (project targets `netstandard2.1`; built with `dotnet build`).
- BepInEx 5.4.23.2 x64 (download separately from https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2).
- At runtime the game supplies `Assembly-CSharp.dll`, Unity assemblies, TextMeshPro, Steamworks.NET, DissonanceVoip, Newtonsoft.Json, and Google.Protobuf.

This source repository does **not** redistribute game files, Unity DLLs, Dissonance, or BepInEx/Doorstop binaries.

## Build from Source

1. Install/download BepInEx 5.4.23.2 and locate its `BepInEx/core` folder.
2. Edit `DeadlyTrickTranslator.csproj`:
   - `GameManaged` → path to `Deadly Trick/DeadlyTrick_Data/Managed`
   - `BepCore` → path to your `BepInEx/core`
3. Build:

```powershell
dotnet build -c Release
```

Output: `bin/Release/DeadlyTrickTranslator.dll`.

### Packaging / installer (optional)

- `build_pack.ps1` builds and creates a mod package. It expects a local `bepinex_pkg/` containing BepInEx core files and a `pack_template/` with package README/scripts/config; those binary files are intentionally not included in this repository. Add them yourself from the official BepInEx release.
- `build_installer.ps1` compiles `installer/Installer.cs` with `csc` (.NET Framework 4.8) into `安装.exe`.
- If you distribute a package containing BepInEx/Doorstop, follow the LGPL-2.1 compliance checklist in `THIRD_PARTY_NOTICES.md`.

## Configuration

Runtime config directory: `BepInEx/config/DeadlyTrickTranslator/`.

- `config.json`: translation/STT/LLM/UI/voice changer/music/image/security settings.
- `endpoints.json`: LLM endpoints (`BaseUrl`, `ApiKey`, `Model`, timeout, etc.).
- `aliases.json`: game terminology glossary.

API keys are stored locally in plain text config; never commit your real `config.json`/logs/API keys. See `PRIVACY.md`.

Important image/upload setting:

```json
"ChatImageEnabled": true,
"ImageHostEnabled": true,
"ImageHostApiKey": "6d207e02198a847aa98d0a2a901485a5"
```

`ImageHostApiKey` defaults to a public demo key for convenience; obtain your own free key at freeimage.host and replace it if needed. When `ImageHostEnabled` is true, selected images are uploaded to freeimage.host/iili.io and a public link is sent to chat; disable it in F9 to avoid third-party uploads.

## API 获取方式与官网链接 / API Setup & Official Links

所有 API Key 均只保存在本地 `BepInEx/config/DeadlyTrickTranslator/` 配置中，不会上传到本项目服务器。除特别说明外，下列服务都需要用户自行注册并遵守其服务条款。

| API / 服务 | 用途 | 是否需要 Key 与获取方式 | 官网 / 申请链接 | 配置位置 |
|---|---|---|---|---|
| Google Translate（免费网页端点） | 普通翻译（免费 Google） | 无需 Key，开箱即用；本模组不使用付费 Cloud Translation Key。如需官方付费 API：在 Google Cloud Console 创建项目 → 启用 Cloud Translation API → 创建 API Key | 官网 https://translate.google.com/ ；官方 API https://cloud.google.com/translate/docs ；Key 控制台 https://console.cloud.google.com/apis/credentials | F9「翻译」→ 引擎选 Google |
| Bing / Microsoft Translator（免费端点） | 普通翻译（免费 Bing） | 无需 Key，模组自动获取公开 endpoint 的临时 token；官方 Azure AI Translator 付费 Key：Azure Portal 创建 Translator 资源 → Keys and Endpoint | 产品官网 https://azure.microsoft.com/products/ai-translator ；文档 https://learn.microsoft.com/azure/ai-services/translator/ ；Azure Portal https://portal.azure.com/ | F9「翻译」→ 引擎选 Bing |
| DeepL API Free / Pro | 高质量翻译 | 注册 DeepL 账号 → 开通 API Free（每月免费额度）或 API Pro → 在账号的 API 密钥页复制 Authentication Key；F9「API/赞助」页统一填一个 Key（以 :fx 结尾自动识别 Free，否则 Pro） | 官网 https://www.deepl.com/ ；API 产品 https://www.deepl.com/pro-api ；账号密钥页 https://www.deepl.com/your-account/summary ；开发文档 https://developers.deepl.com/docs | F9「翻译」→ 引擎 DeepL Free/Pro，填 `DeepLFreeApiKey` / `DeepLProApiKey` |
| SiliconFlow（硅基流动） | STT 语音识别（默认 SenseVoiceSmall）、默认 LLM 翻译端点 | 注册并实名后 → 控制台「API 密钥」新建密钥，复制 `sk-...`；需要账户余额/免费额度 | 官网 https://cloud.siliconflow.cn/ ；API Key 页 https://cloud.siliconflow.cn/account/ak ；文档 https://docs.siliconflow.cn/ | `config.json` → `Stt.ApiKey` / `Stt.BaseUrl`；`endpoints.json` → `default.ApiKey` |
| OpenAI / DeepSeek / 其他 OpenAI 兼容 LLM | LLM 翻译、语音校准、本地/自定义端点 | 在各厂商控制台创建 API Key，把 Base URL（通常以 `/v1` 结尾）和 Model 填入 F9 的 LLM 端点。OpenAI Key：https://platform.openai.com/api-keys ；DeepSeek Key：https://platform.deepseek.com/api_keys | OpenAI 官网 https://platform.openai.com/ ；DeepSeek 官网 https://www.deepseek.com/ ；OpenAI 文档 https://platform.openai.com/docs ；DeepSeek 文档 https://api-docs.deepseek.com/ | F9「翻译」→ LLM 端点；`endpoints.json` |
| Ollama（本地 LLM） | 本地 OpenAI 兼容翻译/校准 | 无需 API Key；安装 Ollama 后 `ollama pull qwen2.5:7b`，Base URL 填 `http://localhost:11434/v1` | 官网/下载 https://ollama.com/ ；模型库 https://ollama.com/library | `endpoints.json`（默认含 `local-ollama`） |
| freeimage.host / iili.io | 聊天图片上传并生成外链 | 可在官网注册后获取自己的 API Key（免费）；也可先使用内置公共演示 Key。不要把公共 Key 用于高频/商业用途 | 官网 https://freeimage.host/ ；API 文档/申请页 https://freeimage.host/api ；生成的外链域名 https://iili.io/ | F9「图片/屏蔽词」→ `ImageHostEnabled` / `ImageHostApiKey` |
| VirusTotal | 可选 URL/文件哈希信誉查询 | 注册免费账号 → 头像菜单「API Key」复制 Key（免费档有速率限制） | 官网 https://www.virustotal.com/ ；API Key 页 https://www.virustotal.com/gui/my-apikey ；API 文档 https://docs.virustotal.com/reference/overview | F9「安全」→ `SecurityVirusTotalApiKey` |
| Phishing Army | 钓鱼/恶意 URL 情报库（本地缓存） | 无需 Key，模组直接下载公开 blocklist | 官网 https://phishing.army/ ；数据源 https://phishing.army/download/phishing_army_blocklist_extended.txt | 自动启用；F9「安全」→ `SecurityOnlineFeeds` |
| NetEase Cloud Music（网易云音乐） | 音乐搜索、歌单导入、播放/缓存 | 无需 Key；使用公开 Web 端点（非官方开放 API）。仅用于你合法有权访问的内容，遵守网易云条款和著作权法 | 官网 https://music.163.com/ | F9「音乐」相关设置；`MusicQuality` / `MusicCacheDir` |
| Hugging Face / hf-mirror | 本地 Whisper/LLM 模型下载 | 公开模型无需 Token；国内环境可自动优先 `hf-mirror.com`，失败回退 `huggingface.co` | 官网 https://huggingface.co/ ；镜像 https://hf-mirror.com/ ；Whisper ggml 模型 https://huggingface.co/ggerganov/whisper.cpp ；Qwen GGUF https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF 、https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF | F9「本地模型」→ 模型目录 `LocalModelDir` |
| whisper.cpp / llama.cpp 运行时 | 本地 STT / 本地 LLM 运行时可执行文件 | 无需 Key；模组从官方 GitHub Release 下载 | whisper.cpp https://github.com/ggml-org/whisper.cpp ；releases https://github.com/ggml-org/whisper.cpp/releases ；llama.cpp https://github.com/ggml-org/llama.cpp ；releases https://github.com/ggml-org/llama.cpp/releases | F9「本地模型」→ 下载运行时 |
| RVC（Retrieval-based Voice Conversion） | 可选本机变声桥接 | 无需在线 API Key；用户自行安装 RVC WebUI/API 并配置 `RvcApiUrl`，模型(.pth/.index)由用户自行准备并遵守模型许可证 | 项目 https://github.com/RVC-Project/Retrieval-based-Voice-Conversion-WebUI | F9「变声器」→ `RvcEnabled` / `RvcApiUrl` / `RvcLaunchPath` |
| FLAC 参考编码器（flac.exe） | 无损 FLAC 流解码为 WAV | 无需 Key；模组从官方 GitHub Release 下载 `flac-1.4.3-win.zip` | https://github.com/xiph/flac/releases/tag/1.4.3 | 自动下载到 `BepInEx/config/DeadlyTrickTranslator/tools/flac` |
| Steamworks / Steam P2P | Steam 连接与可选图片传输兼容 | 无需额外 API Key；由 Steam 客户端和已购买游戏提供 | https://steamcommunity.com/dev ；Steam 客户端 | 自动初始化；失败自动回退 |
| Windows AMSI / 本机杀毒软件 | 本地 URL 安全扫描 | 无需 Key；使用已安装的卡巴斯基/360/火绒/Windows Defender | Windows 安全中心 / 各杀毒软件官网 | 自动检测 |

> 说明：
> - 免费 Google/Bing 端点属于公开 Web 端点，不是带 SLA 的官方付费 API，可能因服务商调整而失效；失效时请在 F9 切换到 DeepL/LLM 等其他引擎。
> - 公共演示图床 Key 仅用于方便测试；生产使用请到 freeimage.host 申请自己的 Key，并注意图片会被上传到第三方服务器（见 `PRIVACY.md`）。
> - API Key、Token、Cookie 等敏感信息请勿提交到 GitHub issue、日志或公开配置中。

## License and Compliance

- **Project code**: `LICENSE` — **MIT-No-Claude License** (MIT terms + No-Claude Addendum). Because of the No-Claude restriction it is **not an OSI-approved open-source license and this package is not an OSI open-source release**; it is a source-available release（源码公开版）governed only by the terms in `LICENSE`. SPDX custom identifier: `LicenseRef-MIT-No-Claude`. If you need an OSI-approved license or need to use the code with Claude/Anthropic tools, do not use this package without separate permission from the copyright holders.
- **Third-party components**: see `THIRD_PARTY_NOTICES.md` and `THIRD_PARTY/`.
  - BepInEx / Doorstop: LGPL-2.1 (unmodified binaries only where a binary package includes them; corresponding source links provided).
  - HarmonyX, MonoMod, Mono.Cecil, Steamworks.NET, Newtonsoft.Json: MIT.
  - Google.Protobuf: BSD-3-Clause.
  - DissonanceVoip, Unity/TextMeshPro, Deadly Trick game files: proprietary; not redistributed.
- **External services**: see `THIRD_PARTY_SERVICES.md`. Translation/music/image/security APIs are optional and governed by their own terms.
- **Privacy**: see `PRIVACY.md`.
- **AI disclosure**: see `AI_DISCLOSURE.md`.

Nothing in this repository grants rights to the Deadly Trick game, Unity, Dissonance, or third-party trademarks/assets.
