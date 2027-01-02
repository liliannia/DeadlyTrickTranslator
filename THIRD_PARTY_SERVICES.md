# Third-Party Services, API Keys, and Optional Runtime Downloads

None of these services or downloads are authored or controlled by this
project. They are optional integrations; use is subject to each provider's
terms, privacy policy, and local law. API keys are stored only in the user's
local BepInEx config unless the user shares them.

## API Acquisition and Official Links

| Service | Purpose | Key acquisition | Official website / docs | Config |
|---|---|---|---|---|
| Google Translate free web endpoint | Free translation provider | No key required. Uses the public `translate.googleapis.com` web endpoint; not an official paid Cloud Translation API integration. Official paid API: create a Google Cloud project, enable Cloud Translation API, create an API key. | https://translate.google.com/ · https://cloud.google.com/translate/docs · https://console.cloud.google.com/apis/credentials | F9 Translation → Provider Google |
| Bing / Microsoft Translator free endpoint | Free translation provider | No key required; uses public Edge auth/translate endpoints. Official Azure AI Translator key: create a Translator resource in Azure Portal → Keys and Endpoint. | https://azure.microsoft.com/products/ai-translator · https://learn.microsoft.com/azure/ai-services/translator/ · https://portal.azure.com/ | F9 Translation → Provider Bing |
| DeepL API Free / Pro | Translation provider | Sign up for DeepL account → activate DeepL API Free/Pro → copy Authentication Key from account API key page. | https://www.deepl.com/ · https://www.deepl.com/pro-api · https://www.deepl.com/your-account/summary · https://developers.deepl.com/docs | F9 Translation → DeepL; `DeepLFreeApiKey` / `DeepLProApiKey` |
| SiliconFlow | STT (default SenseVoiceSmall) and default LLM endpoint | Register/verify account → console API Keys → create key (`sk-...`). Account balance/free quota applies. | https://cloud.siliconflow.cn/ · https://cloud.siliconflow.cn/account/ak · https://docs.siliconflow.cn/ | `config.json` → `Stt.ApiKey` / `Stt.BaseUrl`; `endpoints.json` → `default.ApiKey` |
| OpenAI-compatible LLM endpoints (OpenAI, DeepSeek, etc.) | LLM translation / voice calibration | Create API key in each provider console; fill Base URL (usually ending in `/v1`) and Model. OpenAI: https://platform.openai.com/api-keys; DeepSeek: https://platform.deepseek.com/api_keys. | OpenAI https://platform.openai.com/ · https://platform.openai.com/docs · DeepSeek https://www.deepseek.com/ · https://api-docs.deepseek.com/ | F9 Translation → LLM endpoints; `endpoints.json` |
| Ollama (local LLM) | Local OpenAI-compatible LLM | No key. Install Ollama, run e.g. `ollama pull qwen2.5:7b`; Base URL `http://localhost:11434/v1`. | https://ollama.com/ · https://ollama.com/library | `endpoints.json` (`local-ollama`) |
| freeimage.host / iili.io | Image upload and short direct links | Register on freeimage.host to obtain your own free API key (recommended). A public demo key is built in for convenience; do not use it for high-volume/commercial traffic. | https://freeimage.host/ · https://freeimage.host/api · https://iili.io/ | F9 Image/Moderation → `ImageHostEnabled` / `ImageHostApiKey` |
| VirusTotal | Optional URL/file-hash reputation lookup | Create free VirusTotal account → profile menu → API Key. Free tier has rate limits. | https://www.virustotal.com/ · https://www.virustotal.com/gui/my-apikey · https://docs.virustotal.com/reference/overview | F9 Security → `SecurityVirusTotalApiKey` |
| Phishing Army | Phishing/malware URL blocklist | No key; public blocklist downloaded and cached locally. | https://phishing.army/ · https://phishing.army/download/phishing_army_blocklist_extended.txt | F9 Security → `SecurityOnlineFeeds` |
| NetEase Cloud Music | Search, playlist import, stream/cache playback | No key; uses public web endpoints (not an official open API). Only use content you are legally entitled to access; comply with NetEase terms and copyright law. | https://music.163.com/ | F9 Music → `MusicQuality`, `MusicCacheDir`, etc. |
| Hugging Face / hf-mirror | Local Whisper/LLM model downloads | No token required for public models; zh-CN users try hf-mirror first and fall back to huggingface.co. | https://huggingface.co/ · https://hf-mirror.com/ · https://huggingface.co/ggerganov/whisper.cpp · https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF · https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF | F9 Local Models → `LocalModelDir` |
| whisper.cpp / llama.cpp runtimes | Local STT / LLM executables | No key; downloaded from official GitHub Releases. | https://github.com/ggml-org/whisper.cpp · https://github.com/ggml-org/whisper.cpp/releases · https://github.com/ggml-org/llama.cpp · https://github.com/ggml-org/llama.cpp/releases | F9 Local Models → download runtime |
| RVC (Retrieval-based Voice Conversion) | Optional local voice conversion bridge | No online API key; user installs RVC WebUI/API locally and supplies models (.pth/.index) subject to their licenses. | https://github.com/RVC-Project/Retrieval-based-Voice-Conversion-WebUI | F9 Voice Changer → `RvcEnabled`, `RvcApiUrl`, `RvcLaunchPath` |
| FLAC reference encoder (`flac.exe`) | Decode FLAC streams to WAV | No key; downloaded from official GitHub release `flac-1.4.3-win.zip`. | https://github.com/xiph/flac/releases/tag/1.4.3 | Auto-download to `BepInEx/config/DeadlyTrickTranslator/tools/flac` |
| Steamworks / Steam P2P | Steam client integration and optional image transport compatibility | No extra API key; provided by Steam client and the owned game. | https://steamcommunity.com/dev · Steam client | Auto-initialized; falls back on failure |
| Windows AMSI / local antivirus | Local URL scanning | No key; uses installed Kaspersky/360/Huorong/Windows Defender. | Windows Security / vendor sites | Auto-detected |

## Translation / LLM / STT Notes

- **Developer-sponsored keys**: v1.0.8-beta embeds encrypted developer-sponsored DeepL Free keys (5, auto-rotated with cooldown; fallback Google/Bing if all fail) and SiliconFlow keys (5, auto-rotated; **only for STT with the default free model `FunAudioLLM/SenseVoiceSmall`, never used for LLM**; fallback local Whisper if all fail). Keys are stored as AES-256-CBC + HMAC-SHA256 ciphertext with fragmented runtime key reconstruction; 256-bit symmetric crypto gives ~128-bit quantum resistance (Grover), but a client-side mod must decrypt locally, so determined reverse engineering can still extract them. True secrecy requires a server-side proxy. These developer keys are **public-benefit free shared keys, not guaranteed for availability/quota/speed/stability**, may expire or be rotated at any time, and must not be abused. F9 API/Keys tab toggle: default ON; auto-disabled once when the user configures their own key, but can be manually re-enabled; manual ON ignores (without deleting) the user's configured key; OFF restores the user's key. Invalid developer keys are skipped/logged by number (no user key is auto-disabled).
- Google/Bing free endpoints are public web endpoints without an SLA and may
  change or break; users can switch to DeepL, LLM, or local models in F9.
- API keys and tokens are not committed to this repository; `config_template`
  contains only empty/default placeholders (and the public freeimage demo key).
- Local Whisper/llama.cpp runtimes and model files are downloaded at the
  user's request; their licenses remain with their respective upstream
  authors (whisper.cpp and llama.cpp are MIT; model licenses are on each model
  card).

## Image Hosting Notes

- When `ImageHostEnabled` is true, selected/compressed images are uploaded to
  freeimage.host and a public link (`https://iili.io/...`) is posted in chat.
- A public demo API key is provided for convenience; obtain your own key at
  https://freeimage.host/api. Uploaded images may be retained/deleted per the
  host's policy. Disable `ImageHostEnabled` in F9 to avoid third-party uploads.
- Image uploads are a direct transfer of user-selected content to a third
  party; users are responsible for ensuring they have the right to share the
  image and any personal data in it.

## Security / Risk Intelligence Notes

- Phishing Army is a public feed; attribution and feed terms belong to the
  Phishing Army project.
- VirusTotal is optional and requires the user's own API key; the mod is
  designed to query URL/file hashes without uploading local image files.
- AMSI scanning uses the locally installed antivirus provider and is subject
  to that vendor's terms.

## Music Notes

- NetEase Cloud Music integration uses public web endpoints and is not an
  official NetEase API integration; no API key is required. Users must comply
  with NetEase's terms and copyright law and only access content they are
  entitled to use. No DRM circumvention is included.
- `flac.exe` is downloaded from the official FLAC release at runtime; its
  upstream license applies.

## General Notes

- The mod does not run a public server and does not collect telemetry.
- If a service changes or discontinues an API, the corresponding optional
  feature may fail; no warranty of availability is provided.
- Never commit real API keys, cookies, tokens, logs containing player data,
  or personal configuration to the public repository.
