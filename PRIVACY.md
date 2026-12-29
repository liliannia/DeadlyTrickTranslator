# Privacy and Data Handling

DeadlyTrickTranslator runs locally inside the game process. It does not include
telemetry, analytics, accounts, or a project-operated backend.

## Data stored locally

Under `BepInEx/config/DeadlyTrickTranslator/` and the mod directory, the mod
may store:

- `config.json`, `endpoints.json`, `aliases.json` (including API keys entered
  by the user in plain text in the local config; protect this folder).
- Translation cache snapshot/journal (`translation_cache.json`,
  `translation_cache.journal`) containing recent chat/voice translations.
- `chat_images/` downloaded/sent images (cache size configurable; optional
  clear on host exit).
- `music_cache/` and `music_playlist.json` for the optional music player.
- Downloaded local models/runtime files when the user requests them.
- Debug logs in `BepInEx/LogOutput.log` (may include chat text/voice
  transcription when debug logging is enabled; review before sharing logs).

## Network transmissions (only when the related feature is enabled)

- Translation/STT/LLM: selected message or voice text is sent to the
  configured provider (Google/Bing/DeepL/SiliconFlow/custom OpenAI-compatible
  endpoint/local model). Local fallback keeps processing on-device.
- Images: when `ImageHostEnabled` is true, the selected/compressed image is
  uploaded to freeimage.host/iili.io and a public link is posted in chat.
  Disable it in F9 or use the Steam/LAN fallback if images must not leave the
  local network.
- Security checks: URLs may be checked against the locally cached Phishing
  Army feed; optional VirusTotal lookups use the user's key. AMSI uses the
  locally installed antivirus.
- Music: search/playlist/stream requests go to NetEase Cloud Music endpoints;
  optional FLAC encoder download goes to its upstream release host.
- Steam networking: if enabled by the feature, Steamworks P2P/messages may be
  used; governed by Steam's privacy policy.

## Sharing logs / configs

Logs and configs can contain player names, Steam IDs, chat content, voice
transcriptions, and API keys. Before posting logs or configs publicly, redact
API keys, personal names, Steam IDs, and private messages.

## Children / sensitive data

Do not use the mod to process or upload sensitive personal data, private
images, or content you are not authorized to share. Users are responsible for
obtaining consent from people whose voice/chat/images may be processed or
uploaded.
