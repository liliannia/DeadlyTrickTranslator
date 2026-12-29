# Third-Party Notices and Compliance

This project is an independent fan-made mod. It does not include game files,
Unity runtime files, or proprietary third-party DLLs in its source repository.
The table below lists the third-party components referenced, bundled by the
binary installer/package, or otherwise used, together with their licenses and
compliance notes.

## 1. Distributed / Referenced Components

| Component | Version | License | How used | Distribution status | License text |
|---|---:|---|---|---|---|
| BepInEx | 5.4.23.2 | GNU LGPL-2.1 | Runtime mod loader and build reference | Source repository excludes binaries; binary packages/installers may copy unmodified BepInEx core files | `THIRD_PARTY/BepInEx-LGPL-2.1.txt` |
| UnityDoorstop (Doorstop) | BepInEx 5.4.23.2 bundle | GNU LGPL-2.1 | `winhttp.dll` / `doorstop_config.ini` runtime bootstrap | Same as above; unmodified | `THIRD_PARTY/Doorstop-LGPL-2.1.txt` |
| HarmonyX (`0Harmony.dll`) | 2.9.0.0 (bundled with BepInEx) | MIT | Runtime method patching | Bundled only with BepInEx runtime; not in source repository | `THIRD_PARTY/HarmonyX-MIT.txt` |
| MonoMod (`MonoMod.RuntimeDetour`, `MonoMod.Utils`) | BepInEx bundle | MIT | Dependency of HarmonyX/BepInEx | Bundled only with BepInEx runtime | `THIRD_PARTY/MonoMod-MIT.txt` |
| Mono.Cecil (`Mono.Cecil*.dll`) | BepInEx bundle | MIT | Dependency of MonoMod/BepInEx | Bundled only with BepInEx runtime | `THIRD_PARTY/Mono.Cecil-MIT.txt` |
| Steamworks.NET (`com.rlabrecque.steamworks.net`) | Game-provided assembly | MIT | Compile-time reference for optional Steam networking/API calls | Not redistributed by this project; supplied by the game installation | `THIRD_PARTY/Steamworks.NET-MIT.txt` |
| Newtonsoft.Json | 13.0.2 | MIT | JSON configuration/cache parsing | Not redistributed by this project; compile reference to game-provided assembly | `THIRD_PARTY/Newtonsoft.Json-MIT.txt` |
| Google.Protobuf | 3.23.4.0 | BSD-3-Clause | Compile reference for protobuf types | Not redistributed by this project; compile reference to game-provided assembly | `THIRD_PARTY/Google.Protobuf-BSD-3-Clause.txt` |

### BepInEx / Doorstop LGPL-2.1 Compliance

BepInEx and UnityDoorstop are licensed under GNU LGPL-2.1. If you distribute a
binary package built with this source that contains BepInEx or Doorstop files:

1. Keep the full LGPL-2.1 license texts in `THIRD_PARTY/BepInEx-LGPL-2.1.txt`
   and `THIRD_PARTY/Doorstop-LGPL-2.1.txt` with the distribution.
2. Preserve the upstream copyright and license notices; do not claim the
   BepInEx/Doorstop binaries are original project code.
3. Provide corresponding source access for the exact upstream version:
   - BepInEx v5.4.23.2: https://github.com/BepInEx/BepInEx/tree/v5.4.23.2
   - UnityDoorstop: https://github.com/NeighTools/UnityDoorstop
   - BepInEx release archive: https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2
4. This project does not modify BepInEx or Doorstop. If you modify them, you
   must comply with LGPL-2.1 relinking/source requirements for your modified
   versions.
5. Do not remove or replace the LGPL notices in BepInEx/Doorstop files.

## 2. Game / Proprietary Components (Not Redistributed)

| Component | Rights holder / source | License / terms | Note |
|---|---|---|---|
| Deadly Trick game and `Assembly-CSharp.dll`, `Server.Game`, `Protocol`, `UI_*` types | Deadly Trick developers/publishers | Proprietary / Steam terms | Not included. User must own and install the game. |
| Dissonance Voice Chat (`DissonanceVoip.dll`) | Placeholder Software / Unity Asset Store | Proprietary / Unity Asset Store terms | Not included. Compile-time/runtime dependency supplied by the game. No Dissonance source or binaries are redistributed. |
| Unity Engine, `UnityEngine.*.dll`, `Unity.TextMeshPro.dll` | Unity Technologies | Unity Companion License / Unity terms | Not included. Supplied by the game/Unity installation. |
| Steam client/Steamworks | Valve Corporation | Steam terms | Not included. |

This project is not affiliated with or endorsed by the above rightsholders.

## 3. Source-Level Open-Source Reference Notices

The project source uses APIs from Unity, TextMeshPro, Steamworks.NET,
DissonanceVoip, Newtonsoft.Json, Google.Protobuf, and the game assembly.
Open-source libraries among these remain under their own licenses:

- Steamworks.NET — MIT: https://github.com/rlabrecque/Steamworks.NET
- Newtonsoft.Json — MIT: https://github.com/JamesNK/Newtonsoft.Json
- Google.Protobuf — BSD-3-Clause: https://github.com/protocolbuffers/protobuf
- HarmonyX — MIT: https://github.com/BepInEx/HarmonyX
- MonoMod — MIT: https://github.com/MonoMod/MonoMod
- Mono.Cecil — MIT: https://github.com/jbevain/cecil
- UnityDoorstop — LGPL-2.1: https://github.com/NeighTools/UnityDoorstop
- BepInEx — LGPL-2.1: https://github.com/BepInEx/BepInEx

The original project code is licensed under `LICENSE` (MIT-No-Claude).

## 4. External Services and Optional Downloads

External APIs, websites, models, and tools are not bundled in this repository.
Their use is optional and governed by their own terms. See
`THIRD_PARTY_SERVICES.md` for the service/download list, and `PRIVACY.md` for
what data may leave the user's machine.

## 5. No Warranty / No Unlawful Use

The Software is provided "AS IS" without warranty. Users are responsible for
complying with game terms, Steam terms, translation/API provider terms,
copyright law, privacy law, and local law. Do not use the Software to
distribute malware, bypass access controls, infringe copyright, or violate
privacy rights.
