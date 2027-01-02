using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Protocol;
using Server.Game;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>游戏内 IMGUI 控制面板：F9 开关（任何场景均可打开），F8 翻译开关。
    /// 界面语言跟随母语：母语为简体/繁体中文时中文界面，否则英文界面。</summary>
    internal static class ControlPanel
    {
        public static bool Visible;
        private static Rect _win = new Rect(40, 40, 760, 780);
        private static int _tab;
        private static Vector2 _scroll;
        private static Vector2 _scroll2;
        private static string _aliasEdit;
        private static bool _aliasLoaded;
        private static float _lastHotkeyAt;
        private static string _testText = "Hello, where is Rin? I think Black is the killer.";
        private static string _testResult = "";

        private static bool Zh
        {
            get
            {
                try { return Translation.IsChineseLang(Translation.NativeLang(Translation.Cfg)); }
                catch { return true; }
            }
        }

        private static string Z(string zh, string en)
        {
            return Zh ? zh : en;
        }

        private static string LangNameOf(TranslateLang l)
        {
            if (l == null) return "";
            return Zh ? l.Name : l.English;
        }

        private static string LangNameByCode(string code)
        {
            var l = Translation.FindLang(Translation.NormalizeLang(code));
            return l != null ? LangNameOf(l) : code;
        }

        public static void Tick()
        {
            if (Time.realtimeSinceStartup - _lastHotkeyAt < 0.2f) return;
            try
            {
                if (Input.GetKeyDown(KeyCode.F9))
                {
                    Visible = !Visible;
                    _lastHotkeyAt = Time.realtimeSinceStartup;
                    if (Visible) ReloadAliasText();
                }
            }
            catch { }
        }

        private static void ReloadAliasText()
        {
            try
            {
                _aliasEdit = Glossary.ToText();
                _aliasLoaded = true;
            }
            catch { _aliasEdit = ""; _aliasLoaded = true; }
        }

        /// <summary>在游戏原生设置菜单（UI_SettingWindow）打开时显示一个入口按钮，点击拉出本控制面板（解决 F9 被其他程序占用/冲突无法唤起）。</summary>
        public static void DrawSettingsEntry()
        {
            try
            {
                if (Visible) return;
                if (Managers.UI == null) return;
                var setting = Managers.UI.FindOpenKeyUI<UI_SettingWindow>();
                if (setting == null) return;
                string label = Z("打开翻译/变声器控制面板", "Open Translator Panel");
                var rect = new Rect(Screen.width - 310f, 86f, 280f, 46f);
                if (GUI.Button(rect, label))
                {
                    Visible = true;
                    ReloadAliasText();
                    DebugLog.Add("TRANS", "已通过游戏设置菜单按钮打开控制面板");
                }
            }
            catch { }
        }

        public static void Draw()
        {
            if (!Visible) return;
            var store = Plugin.Store;
            if (store == null) return;
            string title = Z("DeadlyTrickTranslator 控制面板 v", "DeadlyTrickTranslator Control Panel v") + Plugin.PluginVersion
                + Z("（F9 隐藏 / F8 翻译开关）", " (F9 hide / F8 toggle translation)");
            _win = GUI.Window(0x44545452, _win, DrawWindow, title);
        }

        private static void DrawWindow(int id)
        {
            var store = Plugin.Store;
            var cfg = store.Config;
            if (cfg == null) { GUI.DragWindow(new Rect(0, 0, 10000, 20)); return; }

            // 面板右上角关闭按钮（F9 被占用时也可关闭面板）
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Z("关闭面板", "Close"), GUILayout.Width(96), GUILayout.Height(22)))
            {
                Visible = false;
                return;
            }
            GUILayout.EndHorizontal();

            string[] tabs = Zh
                ? new[] { "翻译", "语音", "变声", "法庭AI", "API/赞助", "词典", "端点", "模型", "图片", "安全过滤", "管理", "重连", "日志", "声明" }
                : new[] { "Translation", "Voice", "Voice FX", "Trial AI", "API/Keys", "Glossary", "LLM", "Models", "Images", "Security", "Admin", "Reconnect", "Log", "Notice" };

            for (int rowStart = 0; rowStart < tabs.Length; rowStart += 7)
            {
                GUILayout.BeginHorizontal();
                for (int i = rowStart; i < rowStart + 7 && i < tabs.Length; i++)
                {
                    if (GUILayout.Toggle(_tab == i, tabs[i], GUI.skin.button)) _tab = i;
                }
                GUILayout.EndHorizontal();
            }

            try
            {
                if (_tab == 0) DrawTranslate(store, cfg);
                else if (_tab == 1) DrawVoiceConfig(store, cfg);
                else if (_tab == 2) DrawVoiceChanger(cfg);
                else if (_tab == 3) DrawTrialAISettings(store, cfg);
                else if (_tab == 4) DrawApiSettings(store, cfg);
                else if (_tab == 5) DrawGlossary(store);
                else if (_tab == 6) DrawEndpoints(store);
                else if (_tab == 7) DrawLocalModels(cfg);
                else if (_tab == 8) DrawImageSettings(store, cfg);
                else if (_tab == 9) DrawChatFilter(cfg);
                else if (_tab == 10) DrawAdminSettings(store, cfg);
                else if (_tab == 11) DrawReconnect(cfg);
                else if (_tab == 12) DrawLog();
                else DrawNotice();
            }
            catch (Exception e) { GUILayout.Label(Z("面板异常: ", "Panel error: ") + e.Message); }

            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        // ───────────────────────── 翻译 / Translation ─────────────────────────

        private static void DrawTranslate(ConfigStore store, ModConfig cfg) { DrawTranslateSections(store, cfg, 0); }
        private static void DrawApiSettings(ConfigStore store, ModConfig cfg) { DrawTranslateSections(store, cfg, 1); }
        private static void DrawVoiceConfig(ConfigStore store, ModConfig cfg) { DrawTranslateSections(store, cfg, 2); }

        private static void DrawTranslateSections(ConfigStore store, ModConfig cfg, int section)
        {
            if (cfg.Translate == null) cfg.Translate = new TranslateConfig();
            if (cfg.Stt == null) cfg.Stt = new SttConfig();
            var t = cfg.Translate;
            var stt = cfg.Stt;
            bool hadDeepL = !string.IsNullOrWhiteSpace(DeveloperKeys.GetUserDeepLKey(t));
            bool hadStt = !string.IsNullOrWhiteSpace(stt.ApiKey);
            _scroll = GUILayout.BeginScrollView(_scroll);
            bool changed = false;
            if (section == 0)
            {
            GUILayout.Label(Z(
                "翻译模块（任何客户端可用、非主机可用、不受游戏版本限制；聊天框右侧有语言按钮，F8 快速开关）",
                "Translation module (works for any client, non-host, any game version; language button on the right of chat box, F8 quick toggle)"));
            bool en = GUILayout.Toggle(t.Enabled, Z(t.Enabled ? "翻译：已开启" : "翻译：已关闭", t.Enabled ? "Translation: ON" : "Translation: OFF"));
            if (en != t.Enabled) { t.Enabled = en; changed = true; }
            bool o = GUILayout.Toggle(t.TranslateOutgoing, Z("发送时自动翻译为所选语言，并突破游戏字数上限", "Auto-translate outgoing messages to selected language and bypass the 100-char limit"));
            if (o != t.TranslateOutgoing) { t.TranslateOutgoing = o; changed = true; }
            bool inc = GUILayout.Toggle(t.TranslateIncoming, Z("别人发非母语消息时自动翻译为母语（保留原文并追加译文）", "Auto-translate incoming messages to my native language (keep original and append translation)"));
            if (inc != t.TranslateIncoming) { t.TranslateIncoming = inc; changed = true; }
            bool org = GUILayout.Toggle(t.SendOriginal, Z("原文直发：不翻译，直接发送我输入的内容（仍突破字数上限）", "Send original: send my input as-is without translation (still bypasses the char limit)"));
            if (org != t.SendOriginal) { t.SendOriginal = org; changed = true; }

            GUILayout.Space(6);
            string provider = Translation.NormalizedProvider(t);
            string eff = Translation.EffectiveTarget(t);
            var effLang = Translation.FindLang(eff);
            string effName = effLang != null ? LangNameOf(effLang) : eff;
            bool effSupported = effLang != null && Translation.Supports(effLang, t);
            GUILayout.Label(Z("发送目标语言：", "Outgoing target language: ") + effName + " (" + eff + ") "
                + (!string.IsNullOrWhiteSpace(t.CustomLanguage) ? Z("[自定义]", "[custom]") : Z("[快捷]", "[quick]"))
                + (effSupported ? "" : Z("  ⚠ 当前引擎不支持该语言，请切换引擎或语言", "  ! Not supported by current provider, switch provider or language")));

            // 快捷语言
            GUILayout.Label(Z(
                "快捷语言（F9 显示完整名称；聊天框右侧按钮循环且只显示一个汉字简称；仅显示当前引擎支持的语种）",
                "Quick languages (full names shown here; chat box button cycles and shows a one-character Chinese abbreviation only when UI is Chinese; only provider-supported languages listed)"));
            var quick = Translation.QuickLanguages(t);
            int perRow = 4;
            for (int row = 0; row < quick.Count; row += perRow)
            {
                GUILayout.BeginHorizontal();
                for (int c = row; c < row + perRow && c < quick.Count; c++)
                {
                    var l = quick[c];
                    bool sel = string.IsNullOrWhiteSpace(t.CustomLanguage) && string.Equals(Translation.NormalizeLang(t.TargetLanguage), l.Code, StringComparison.OrdinalIgnoreCase);
                    string label = (sel ? "● " : "") + LangNameOf(l) + (Zh ? "（" + l.ShortName + "）" : " (" + l.Code.ToUpperInvariant() + ")");
                    if (GUILayout.Button(label, GUILayout.Width(175)))
                    {
                        if (!string.IsNullOrWhiteSpace(t.CustomLanguage)) { t.CustomLanguage = ""; }
                        t.TargetLanguage = l.Code;
                        t.LastQuickLanguage = l.Code;
                        changed = true;
                    }
                }
                GUILayout.EndHorizontal();
            }

            // 自定义语言
            GUILayout.Label(Z(
                "自定义语言（F9 配置其他语种；配置后快捷按钮显示“自”/CUSTOM，再点快捷按钮取消自定义并继续按快捷语种循环）",
                "Custom language (other languages configured here; the chat button then shows CUSTOM; click the chat button again to cancel custom and resume quick cycling)"));
            var cands = Translation.CustomCandidates(t);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(30))) CycleCustom(t, -1, ref changed);
            string customCode = string.IsNullOrWhiteSpace(t.CustomLanguage) ? "" : Translation.NormalizeLang(t.CustomLanguage);
            GUILayout.Label(string.IsNullOrEmpty(customCode) ? Z("（未配置自定义）", "(no custom language)") : LangNameByCode(customCode) + " (" + customCode + ")", GUILayout.Width(260));
            if (GUILayout.Button(">", GUILayout.Width(30))) CycleCustom(t, 1, ref changed);
            if (GUILayout.Button(Z("取消自定义", "Clear custom"), GUILayout.Width(100))) { t.CustomLanguage = ""; changed = true; }
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("可选自定义语种（当前引擎支持）：", "Available custom languages (supported by current provider): ")
                + (cands.Count > 0 ? string.Join(Z("、", ", "), cands.Select(l => LangNameOf(l)).ToArray()) : Z("（无）", "(none)")));

            // 母语
            GUILayout.Space(6);
            GUILayout.Label(Z("母语（接收消息/语音翻译成的语言，默认简体中文；非简体/繁体中文时界面自动切换为英文）",
                "Native language (incoming messages/voice are translated into it; default Simplified Chinese; UI switches to English when native is not Simplified/Traditional Chinese)"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(30))) CycleNative(t, -1, ref changed);
            GUILayout.Label(LangNameByCode(Translation.NativeLang(t)) + " (" + Translation.NativeLang(t) + ")", GUILayout.Width(260));
            if (GUILayout.Button(">", GUILayout.Width(30))) CycleNative(t, 1, ref changed);
            GUILayout.EndHorizontal();

            // 引擎
            GUILayout.Space(6);
            GUILayout.Label(Z("翻译引擎（除 LLM 外，语言选项仅提供该服务商支持的语种）",
                "Translation engine (non-LLM providers only list languages supported by that provider)"));
            string[] provNames = Zh
                ? Translation.ProviderNames
                : new[] { "Google (free)", "Bing (free)", "DeepL Free", "DeepL Pro", "LLM model" };
            GUILayout.BeginHorizontal();
            for (int i = 0; i < Translation.Providers.Length; i++)
            {
                bool sel = string.Equals(provider, Translation.Providers[i], StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Toggle(sel, provNames[i], GUI.skin.button))
                {
                    if (!sel)
                    {
                        t.Provider = Translation.Providers[i];
                        t.UseLlm = Translation.Providers[i] == "llm";
                        var curEff = Translation.FindLang(Translation.EffectiveTarget(t));
                        if (curEff != null && !Translation.Supports(curEff, t))
                        {
                            t.CustomLanguage = "";
                            var q = Translation.QuickLanguages(t);
                            if (q.Count > 0) { t.TargetLanguage = q[0].Code; t.LastQuickLanguage = q[0].Code; }
                        }
                        changed = true;
                    }
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            string k;
            k = Field(Z("LLM 端点Id（仅当前翻译）", "LLM Endpoint Id (translation)"), t.LlmEndpointId); if (k != (t.LlmEndpointId ?? "")) { t.LlmEndpointId = k; changed = true; }
            k = Field(Z("LLM 模型（仅当前翻译）", "LLM Model (translation)"), t.LlmModel); if (k != (t.LlmModel ?? "")) { t.LlmModel = k; changed = true; }
            GUILayout.Label(Z("LLM 翻译留空端点/模型时，自动沿用「端点/LLM」页的默认端点与模型。",
                "Empty LLM endpoint/model falls back to the default endpoint/model on the Endpoints/LLM tab."));

            bool fastMode = GUILayout.Toggle(t.FastMode, Z(
                "快速模式（关闭 LLM 语音校准、FieldChat 回译校对等额外耗时环节，直接翻译以降低延迟）",
                "Fast mode (skip LLM voice calibration, FieldChat back-translation proofreading and other extra latency steps; translate directly)"));
            if (fastMode != t.FastMode) { t.FastMode = fastMode; changed = true; }
            }

            if (section == 1)
            {
            GUILayout.Label(Z("这里集中放置翻译 / 语音服务的凭据（DeepL Free、DeepL Pro、STT Ki 在「语音」页配置），以及与开发者赞助 Key 的冲突规则。",
                "All translation/voice service credentials are grouped here (DeepL Free, DeepL Pro; STT Key is on the Voice tab), together with developer-sponsored key conflict rules."));
            string k;
            k = Field(Z("DeepL API Key（自动识别 Free/Pro）", "DeepL API Key (auto Free/Pro)"), t.DeepLApiKey);
            if (k != (t.DeepLApiKey ?? "")) { t.DeepLApiKey = k; changed = true; }
            string deeplKind = string.IsNullOrWhiteSpace(t.DeepLApiKey) ? Z("（未配置）", "(not set)") : (DeveloperKeys.IsDeepLFreeKey(t.DeepLApiKey) ? Z("自动识别：DeepL Free（:fx 后缀）", "Detected: DeepL Free (:fx)") : Z("自动识别：DeepL Pro", "Detected: DeepL Pro"));
            GUILayout.Label(Z("当前 DeepL 配置：", "Current DeepL key type: ") + deeplKind + Z("；无需分别填写 Free/Pro，避免冲突。", "; no separate Free/Pro fields needed."));
            GUILayout.Label(Z("自己的 Key 不会上传到任何本项目服务器，仅保存在本地配置中。",
                "Your own keys are stored only in your local config and never uploaded to any project server."));

            // 开发者赞助 API Key（DeepL Free + 硅基流动 STT 默认模型）
            GUILayout.Space(4);
            bool hasOwnKey = DeveloperKeys.HasAnyOwnKey(t, stt);
            bool justConfiguredOwn = (!hadDeepL && !string.IsNullOrWhiteSpace(DeveloperKeys.GetUserDeepLKey(t)))
                || (!hadStt && !string.IsNullOrWhiteSpace(stt.ApiKey));
            // 用户刚配置自己的 Key：自动关闭赞助 Key；用户之后仍可手动打开（手动打开时不使用但不清除自己的 Key）
            if (justConfiguredOwn)
            {
                t.UseDeveloperSponsoredKeys = false;
                t.SponsoredManualOverride = false;
                changed = true;
            }
            if (hasOwnKey && t.UseDeveloperSponsoredKeys && !t.SponsoredManualOverride)
            {
                t.UseDeveloperSponsoredKeys = false;
                changed = true;
            }
            bool useDevKeys = GUILayout.Toggle(t.UseDeveloperSponsoredKeys, Z(
                "使用开发者赞助支持的 API Key（DeepL Free 翻译 + 硅基流动 STT 默认免费模型 SenseVoiceSmall，自动分流轮换；公益性质，不保证可用性/额度/稳定，可能随时失效）",
                "Use developer-sponsored API keys (DeepL Free + SiliconFlow default STT SenseVoiceSmall, auto-rotated; public-benefit keys, not guaranteed availability/quota/stability)"));
            if (useDevKeys != t.UseDeveloperSponsoredKeys)
            {
                t.UseDeveloperSponsoredKeys = useDevKeys;
                t.SponsoredManualOverride = useDevKeys && hasOwnKey;
                changed = true;
            }
            if (hasOwnKey && t.UseDeveloperSponsoredKeys)
                GUILayout.Label(Z("已手动启用开发者赞助 Key：将忽略并屏蔽你配置的自有 Key（不会清除配置）；关闭本开关后立即恢复使用你的自有 Key。",
                    "Developer-sponsored keys manually enabled: your own configured key is ignored (not deleted); turn this OFF to use your own key again."));
            else if (hasOwnKey)
                GUILayout.Label(Z("检测到你已配置自己的 DeepL Free / DeepL Pro / STT Key，赞助 Key 已自动关闭；仍可手动打开（打开后会忽略但不清除你的 Key）。",
                    "Your own DeepL Free / DeepL Pro / STT key was detected; sponsored keys are auto-disabled. You may still enable manually (your key is ignored but not deleted)."));
            GUILayout.Label(Z("开发者赞助 Key 为公益免费共享：不保证可用性、额度、速度与稳定性，可能随时耗尽/失效/更换；请勿滥用。所有请求会发送给对应第三方服务（DeepL / SiliconFlow）。",
                "Developer-sponsored keys are public-benefit free shared keys: availability, quota, speed and stability are NOT guaranteed and may expire/change at any time; do not abuse. Requests go to third-party services (DeepL / SiliconFlow)."));
            GUILayout.Label(Z("开发者赞助 Key 仅覆盖 DeepL Free 翻译与硅基流动 STT 默认免费模型 SenseVoiceSmall，不用于 LLM；启用后日志会提示使用的 Key 编号或回退来源。",
                "Developer-sponsored keys cover only DeepL Free translation and SiliconFlow default STT model SenseVoiceSmall; never used for LLM. Logs report the key number used or fallback source."));
            }

            if (section == 2)
            {
            bool hasOwnKey = DeveloperKeys.HasAnyOwnKey(t, stt);
            bool justConfiguredOwn = (!hadDeepL && !string.IsNullOrWhiteSpace(DeveloperKeys.GetUserDeepLKey(t)))
                || (!hadStt && !string.IsNullOrWhiteSpace(stt.ApiKey));
            if (justConfiguredOwn)
            {
                t.UseDeveloperSponsoredKeys = false;
                t.SponsoredManualOverride = false;
                changed = true;
            }
            if (hasOwnKey && t.UseDeveloperSponsoredKeys && !t.SponsoredManualOverride)
            {
                t.UseDeveloperSponsoredKeys = false;
                changed = true;
            }

            // STT
            GUILayout.Space(8);
            GUILayout.Box(Z("语音翻译（STT 语音识别）", "Voice translation (STT)"));
            bool sttEn = GUILayout.Toggle(stt.Enabled, Z(stt.Enabled ? "STT：已开启" : "STT：已关闭", stt.Enabled ? "STT: ON" : "STT: OFF"));
            if (sttEn != stt.Enabled) { stt.Enabled = sttEn; changed = true; }
            bool vIn = GUILayout.Toggle(t.TranslateVoiceIncoming, Z("识别并翻译其他玩家的语音消息为母语（区分说话玩家；不翻译自己的语音）",
                "Recognize and translate other players' voice messages into my native language (identifies the speaker; never translates my own voice)"));
            if (vIn != t.TranslateVoiceIncoming) { t.TranslateVoiceIncoming = vIn; if (vIn) stt.Enabled = true; changed = true; }
            bool vOwn = GUILayout.Toggle(t.TranslateOwnVoice, Z("识别我自己的语音 → LLM 结合词典与上下文校准 → 按所选翻译引擎翻译为发送目标语言 → 自动发送到聊天",
                "Recognize my own voice -> LLM calibration with glossary & context -> translate via selected engine to outgoing target language -> auto-send to chat"));
            if (vOwn != t.TranslateOwnVoice) { t.TranslateOwnVoice = vOwn; if (vOwn) stt.Enabled = true; changed = true; }
            if (!stt.Enabled) GUILayout.Label(Z("（以上语音翻译选项需先开启 STT）", "(voice translation options require STT enabled above)"));

            GUILayout.BeginHorizontal();
            GUILayout.Label("BaseUrl", GUILayout.Width(60));
            string sb = GUILayout.TextField(stt.BaseUrl ?? "", GUILayout.Width(260));
            if (sb != (stt.BaseUrl ?? "")) { stt.BaseUrl = sb; changed = true; }
            GUILayout.Label("Model", GUILayout.Width(46));
            string sm = GUILayout.TextField(stt.Model ?? "", GUILayout.Width(220));
            if (sm != (stt.Model ?? "")) { stt.Model = sm; changed = true; }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("ApiKey", GUILayout.Width(60));
            string sk = GUILayout.TextField(stt.ApiKey ?? "", GUILayout.Width(260));
            if (sk != (stt.ApiKey ?? "")) { stt.ApiKey = sk; changed = true; }
            GUILayout.Label(Z("Lang(空=自动)", "Lang(empty=auto)"), GUILayout.Width(100));
            string sl = GUILayout.TextField(stt.Language ?? "", GUILayout.Width(60));
            if (sl != (stt.Language ?? "")) { stt.Language = sl; changed = true; }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("静音阈值", "Silence thr."), GUILayout.Width(70));
            float sthr = GUILayout.HorizontalSlider(stt.SilenceThreshold, 0.005f, 0.2f, GUILayout.Width(140));
            if (Math.Abs(sthr - stt.SilenceThreshold) > 0.0005f) { stt.SilenceThreshold = sthr; changed = true; }
            GUILayout.Label(stt.SilenceThreshold.ToString("0.000"), GUILayout.Width(50));
            GUILayout.Label(Z("静音秒数", "Silence sec."), GUILayout.Width(70));
            float ssec = GUILayout.HorizontalSlider(stt.SilenceSeconds, 0.4f, 3f, GUILayout.Width(120));
            if (Math.Abs(ssec - stt.SilenceSeconds) > 0.01f) { stt.SilenceSeconds = ssec; changed = true; }
            GUILayout.Label(stt.SilenceSeconds.ToString("0.0"), GUILayout.Width(40));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("STT 并发上限", "STT concurrency"), GUILayout.Width(110));
            int mc = Mathf.RoundToInt(GUILayout.HorizontalSlider(stt.MaxConcurrent, 1, 4, GUILayout.Width(120)));
            if (mc != stt.MaxConcurrent) { stt.MaxConcurrent = mc; changed = true; }
            GUILayout.Label(stt.MaxConcurrent.ToString(), GUILayout.Width(30));
            GUILayout.Label(Z("失败重试次数", "Retries"), GUILayout.Width(90));
            int mr = Mathf.RoundToInt(GUILayout.HorizontalSlider(stt.MaxRetries, 0, 4, GUILayout.Width(100)));
            if (mr != stt.MaxRetries) { stt.MaxRetries = mr; changed = true; }
            GUILayout.Label(stt.MaxRetries.ToString(), GUILayout.Width(30));
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("自己语音翻译流程：STT 识别 →（非快速/非官方Key模式）LLM 校准识别错误（词典 + 最近对话上下文）→ 所选翻译引擎翻译 → 自动发送；快速模式或开发者官方 Key 模式下跳过独立 LLM 校准。",
                "Own-voice flow: STT -> (normal mode) LLM calibrates STT errors (glossary + recent context) -> selected translation engine -> auto-send. Fast Mode or developer-key mode skips separate LLM calibration."));
            }

            if (section == 0)
            {
            // 测试
            GUILayout.Space(6);
            string testEff = Translation.EffectiveTarget(t);
            var testLang = Translation.FindLang(testEff);
            string testEffName = testLang != null ? LangNameOf(testLang) : testEff;
            GUILayout.Label(Z("测试翻译（当前引擎，目标语言：", "Test translation (current engine, target language: ") + testEffName + "）");
            _testText = GUILayout.TextField(_testText ?? "");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("测试翻译", "Test"), GUILayout.Width(100)))
            {
                SaveCfg(store);
                _testResult = Z("翻译中…", "Translating...");
                Translation.TestTranslate(_testText, testEff, r => { _testResult = r; });
            }
            GUILayout.Label(Z("结果：", "Result: ") + (_testResult ?? ""));
            GUILayout.EndHorizontal();
            }

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) { SaveCfg(store); changed = false; }
            if (section == 0 && GUILayout.Button(Z("切换翻译总开关（F8）", "Toggle translation (F8)"))) { TranslationUI.ToggleEnabled(); }
            GUILayout.EndHorizontal();
            if (changed) GUILayout.Label(Z("（有未保存修改，点击「保存并热加载」生效）", "(unsaved changes: click Save & hot reload)"));
            GUILayout.EndScrollView();
        }

        private static void DrawTrialAISettings(ConfigStore store, ModConfig cfg)
        {
            if (cfg.Translate == null) cfg.Translate = new TranslateConfig();
            var t = cfg.Translate;
            bool changed = false;
            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Label(Z("法庭辩论 AI 分析（Trial/Discuss 阶段左上角按钮「AI 汇总分析 / 投票建议」）",
                "Trial debate AI analysis (button on top-left during Trial/Discuss: AI Debate Analysis)"), GUILayout.ExpandWidth(true));
            GUILayout.Label(Z("分析结果先显示【结论】（建议投票对象 + 0-100 置信度），再显示【分析】（发言摘要、矛盾疑点、可信度排序、理由、风险）。AI 分析使用「端点/LLM」页的 LLM 配置；未配置时尝试本地 llama 模型。",
                "Results show [Conclusion] first (recommended player + 0-100 confidence), then [Analysis] (speaker summaries, contradictions, credibility, reasons, risks). AI analysis uses the LLM configured on the Endpoints/LLM tab; falls back to local llama if available."), GUILayout.ExpandWidth(true));
            GUILayout.Space(8);
            bool trialAutoVote = GUILayout.Toggle(t.TrialAutoVote, Z(
                "投票托管：在投票阶段结合「辩论聊天中的讨论共识（大家讨论出投谁/归票谁）」与「AI 分析结论」加权自动投票，防止分票；AI 置信度 ≥90 时可投 AI 推理对象；仅使用辩论聊天内容，不读取投票结果/他人未公开投票数据",
                "Auto-vote concierge: in VotePhase, weight the debate-chat consensus (who players propose to vote out) with the AI analysis conclusion to auto-vote and avoid split votes; if AI confidence >=90 it may vote the AI-reasoned target; uses debate chat content only, never reads vote results/hidden ballots"));
            if (trialAutoVote != t.TrialAutoVote) { t.TrialAutoVote = trialAutoVote; changed = true; }
            GUILayout.Label(Z("托管必须手动打开才生效；若辩论阶段未点分析，进入投票阶段会自动触发一次分析。投票前会扫描辩论聊天中明确提议投/归票的玩家（排除“不投/别投”否定句）并计入权重；不读取游戏投票箱、TrialMirror 等未公开投票数据。",
                "Auto-vote only works when manually enabled. If no analysis was run during discussion, one is triggered automatically in VotePhase. Before voting it scans debate chat for explicit vote proposals (excluding negations like don't vote) and weights them; it never reads vote boxes, TrialMirror or other non-public ballot data."), GUILayout.ExpandWidth(true));
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) { SaveCfg(store); changed = false; }
            GUILayout.EndHorizontal();
            if (changed) GUILayout.Label(Z("（有未保存修改，点击「保存并热加载」生效）", "(unsaved changes: click Save & hot reload)"));
            GUILayout.EndScrollView();
        }

        private static void CycleCustom(TranslateConfig t, int dir, ref bool changed)
        {
            var cands = Translation.CustomCandidates(t);
            if (cands.Count == 0) return;
            int idx = -1;
            string cur = string.IsNullOrWhiteSpace(t.CustomLanguage) ? "" : Translation.NormalizeLang(t.CustomLanguage);
            for (int i = 0; i < cands.Count; i++)
                if (string.Equals(cands[i].Code, cur, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            int nidx;
            if (idx < 0)
                nidx = dir > 0 ? 0 : cands.Count - 1;
            else
                nidx = ((idx + dir) % cands.Count + cands.Count) % cands.Count;
            if (string.IsNullOrWhiteSpace(t.CustomLanguage))
            {
                string curTarget = Translation.NormalizeLang(t.TargetLanguage);
                var l = Translation.FindLang(curTarget);
                if (l != null && l.Quick) t.LastQuickLanguage = l.Code;
            }
            t.CustomLanguage = cands[nidx].Code;
            changed = true;
        }

        private static void CycleNative(TranslateConfig t, int dir, ref bool changed)
        {
            var list = Translation.AllSupportedLanguages(t);
            if (list.Count == 0) return;
            string cur = Translation.NativeLang(t);
            int idx = 0;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Code, cur, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            idx = ((idx + dir) % list.Count + list.Count) % list.Count;
            if (t.NativeLanguage != list[idx].Code) { t.NativeLanguage = list[idx].Code; changed = true; }
        }

        private static void SaveCfg(ConfigStore store)
        {
            try { store.SaveConfig(); } catch { }
        }

        // ───────────────────────── 词典 / Glossary ─────────────────────────

        private static void DrawGlossary(ConfigStore store)
        {
            GUILayout.BeginVertical();
            GUILayout.Label(Z("游戏名词词典（每行：标准名=英文=别名1=别名2…）", "Game glossary (one per line: StandardName=English=alias1=alias2...)"));
            GUILayout.Label(Z(
                "非 LLM 引擎：发送前自动把游戏名词替换为词典英文再翻译；收到的译文/原文先用词典中文校准（含英文名、别名→标准中文名），译文再校准一次。LLM 引擎：词典写入提示词按词典翻译。",
                "Non-LLM engines: replace Chinese game terms with dictionary English before translating; incoming text/results are calibrated to the dictionary's Chinese standard names (English names/aliases -> standard Chinese name). LLM: glossary is injected into the prompt."));
            if (!_aliasLoaded) ReloadAliasText();
            _aliasEdit = GUILayout.TextArea(_aliasEdit ?? "", GUILayout.ExpandHeight(true));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存词典并热加载", "Save glossary & hot reload")))
            {
                try
                {
                    store.Lexicon = Glossary.ParseText(_aliasEdit);
                    store.SaveAliases();
                    store.LoadAll();
                    ReloadAliasText();
                    DebugLog.Add("TRANS", "词典已保存");
                }
                catch (Exception e) { Plugin.LogOnce("savealias", e); }
            }
            if (GUILayout.Button(Z("从文件重新载入", "Reload from file"))) { try { store.LoadAll(); ReloadAliasText(); } catch { } }
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("文件：", "File: ") + store.AliasesPath);
            GUILayout.EndVertical();
        }

        // ───────────────────────── 端点/LLM ─────────────────────────

        private static void DrawEndpoints(ConfigStore store)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (store.Endpoints == null || store.Endpoints.Endpoints == null)
            {
                GUILayout.Label(Z("端点配置尚未加载", "Endpoint config not loaded"));
                GUILayout.EndScrollView();
                return;
            }

            GUILayout.Label(Z("默认端点 Id（LLM 翻译未指定端点时使用）", "Default endpoint Id (used by LLM translation when none specified)"));
            store.Config.DefaultEndpointId = GUILayout.TextField(store.Config.DefaultEndpointId ?? "");

            bool changed = false;
            for (int i = 0; i < store.Endpoints.Endpoints.Count; i++)
            {
                var ep = store.Endpoints.Endpoints[i];
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.BeginHorizontal();
                GUILayout.Label(Z("端点 #", "Endpoint #") + (i + 1), GUILayout.Width(90));
                if (GUILayout.Button(Z("删除", "Delete"), GUILayout.Width(60)))
                {
                    store.Endpoints.Endpoints.RemoveAt(i);
                    changed = true;
                    break;
                }
                GUILayout.EndHorizontal();

                string v;
                v = Field("Id", ep.Id); if (v != (ep.Id ?? "")) { ep.Id = v; changed = true; }
                v = Field("BaseUrl", ep.BaseUrl); if (v != (ep.BaseUrl ?? "")) { ep.BaseUrl = v; changed = true; }
                v = Field("ApiKey", ep.ApiKey); if (v != (ep.ApiKey ?? "")) { ep.ApiKey = v; changed = true; }
                v = Field("Model", ep.Model); if (v != (ep.Model ?? "")) { ep.Model = v; changed = true; }
                bool dt = GUILayout.Toggle(ep.DisableThinking, Z("关闭思考模式（Qwen3 等思考模型自动附加 enable_thinking=false，避免正文为空）",
                    "Disable thinking (adds enable_thinking=false / DeepSeek thinking:disabled to avoid empty content)"));
                if (dt != ep.DisableThinking) { ep.DisableThinking = dt; changed = true; }

                GUILayout.BeginHorizontal();
                GUILayout.Label("Temperature", GUILayout.Width(90));
                float t = GUILayout.HorizontalSlider((float)ep.Temperature, 0f, 2f);
                if (Math.Abs(t - ep.Temperature) > 0.001) { ep.Temperature = (float)Math.Round(t, 2); changed = true; }
                GUILayout.Label(ep.Temperature.ToString("0.00"), GUILayout.Width(40));
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label("MaxTokens", GUILayout.Width(90));
                int mt = (int)GUILayout.HorizontalSlider(ep.MaxTokens, 16, 2048);
                if (mt != ep.MaxTokens) { ep.MaxTokens = mt; changed = true; }
                GUILayout.Label(ep.MaxTokens.ToString(), GUILayout.Width(40));
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label("TimeoutSec", GUILayout.Width(90));
                int to = (int)GUILayout.HorizontalSlider(ep.TimeoutSec, 5, 120);
                if (to != ep.TimeoutSec) { ep.TimeoutSec = to; changed = true; }
                GUILayout.Label(ep.TimeoutSec.ToString(), GUILayout.Width(40));
                GUILayout.EndHorizontal();

                GUILayout.EndVertical();
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("新增端点", "Add endpoint"), GUILayout.Width(120)))
            {
                store.Endpoints.Endpoints.Add(new LlmEndpoint { Id = "ep" + (store.Endpoints.Endpoints.Count + 1), BaseUrl = "https://api.openai.com/v1", Model = "gpt-4o-mini" });
                changed = true;
            }
            if (GUILayout.Button(Z("保存端点并热加载", "Save endpoints & reload")))
            {
                SaveEndpoints(store);
                SaveCfg(store);
                changed = false;
            }
            GUILayout.EndHorizontal();
            if (changed) GUILayout.Label(Z("（有未保存修改，点击「保存端点并热加载」生效）", "(unsaved changes: click Save endpoints & reload)"));
            GUILayout.EndScrollView();
        }

        private static void SaveEndpoints(ConfigStore store)
        {
            try
            {
                string p = store.EndpointsPath;
                System.IO.File.WriteAllText(p, Newtonsoft.Json.JsonConvert.SerializeObject(store.Endpoints, Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
                store.LoadAll();
            }
            catch (Exception e) { Plugin.LogOnce("saveep", e); }
        }

        private static string Field(string label, string val)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(90));
            string v = GUILayout.TextField(val ?? "", GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
            return v;
        }

        // ───────────────────────── 本地模型 / Local Models ─────────────────────────

        private static int _sttPresetIdx;
        private static int _llmPresetIdx;

        private static void DrawLocalModels(ModConfig cfg)
        {
            if (cfg.Translate == null) cfg.Translate = new TranslateConfig();
            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Label(Z("本地模型：未配置云 API 或云端调用失败时自动作为备用（本地 Whisper 语音识别 / 本地 GGUF 翻译 LLM）",
                "Local models: automatically used as fallback when cloud APIs are unconfigured or fail (local Whisper STT / local GGUF translation LLM)"));
            bool lf = GUILayout.Toggle(cfg.LocalFallbackEnabled, Z("启用本地模型备用（未配置或云端失败时自动切换）", "Enable local model fallback (auto when cloud unconfigured or fails)"));
            if (lf != cfg.LocalFallbackEnabled) cfg.LocalFallbackEnabled = lf;

            bool zhCn = string.Equals(Translation.NormalizeLang(Translation.NativeLang(cfg.Translate)), "zh-CN", StringComparison.OrdinalIgnoreCase);
            GUILayout.Label(Z("下载源：", "Download source: ") + (zhCn
                ? Z("母语为简体中文 → 优先镜像站 hf-mirror.com，失败回退原站 huggingface.co", "Native zh-CN -> mirror hf-mirror.com first, fallback to huggingface.co")
                : Z("母语非简体中文 → 原站 huggingface.co", "Native language is not zh-CN -> original huggingface.co")));
            bool dirChanged = false;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("模型保存路径（留空 = mod 根目录/models）", "Model save path (empty = <mod root>/models)"), GUILayout.Width(320));
            // 多线程断点续传说明
            string md = GUILayout.TextField(cfg.LocalModelDir ?? "", GUILayout.ExpandWidth(true));
            if (md != (cfg.LocalModelDir ?? "")) { cfg.LocalModelDir = md; dirChanged = true; }
            if (GUILayout.Button(Z("恢复默认", "Default"), GUILayout.Width(90))) { cfg.LocalModelDir = ""; dirChanged = true; }
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("当前实际目录：", "Effective folder: ") + LocalModels.ModelsDir);
            GUILayout.Label(Z("下载方式：多线程分块 Range 下载 + 断点续传（自动并发线程数 ", "Download: multi-thread range + resumable (auto threads: ")
                + LocalModels.DownloadThreads + " / " + Environment.ProcessorCount + Z(" 核），游戏关闭或断网后再次点击可继续。", " cores); resumes after game exit or network loss."));
            if (dirChanged) GUILayout.Label(Z("（路径已修改，点击页面底部「保存并热加载」生效）", "(path changed: click Save & hot reload at bottom)"));

            // STT
            GUILayout.Space(6);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("本地语音识别模型（whisper.cpp ggml）", "Local speech recognition model (whisper.cpp ggml)"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(30)) && !LocalModels.Busy)
                _sttPresetIdx = (_sttPresetIdx - 1 + LocalModels.SttPresets.Length) % LocalModels.SttPresets.Length;
            var sp = LocalModels.SttPresets[Mathf.Clamp(_sttPresetIdx, 0, LocalModels.SttPresets.Length - 1)];
            GUILayout.Label((Zh ? sp.NameZh : sp.NameEn) + "  " + sp.SizeText, GUILayout.Width(320));
            if (GUILayout.Button(">", GUILayout.Width(30)) && !LocalModels.Busy)
                _sttPresetIdx = (_sttPresetIdx + 1) % LocalModels.SttPresets.Length;
            GUILayout.EndHorizontal();
            bool prevEnabled = GUI.enabled;
            GUI.enabled = prevEnabled && !LocalModels.Busy;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("下载该 STT 模型", "Download this STT model"), GUILayout.Width(190)))
                LocalModels.DownloadModel(true, _sttPresetIdx);
            if (GUILayout.Button(Z("下载/更新 Whisper 运行时", "Download/update Whisper runtime"), GUILayout.Width(240)))
                LocalModels.DownloadRuntime(true);
            GUILayout.EndHorizontal();
            GUI.enabled = prevEnabled;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("当前选择：", "Selected: ") + (string.IsNullOrWhiteSpace(cfg.LocalSttModel) ? Z("（自动）", "(auto)") : cfg.LocalSttModel), GUILayout.Width(340));
            if (GUILayout.Button(Z("切换已下载 STT 模型", "Cycle downloaded STT"), GUILayout.Width(190)))
                CycleLocalModel(cfg, true);
            GUILayout.EndHorizontal();
            string wExe = LocalModels.FindWhisperExe();
            GUILayout.Label(Z("运行时：", "Runtime: ") + (wExe != null ? wExe : Z("未安装", "not installed")));
            GUILayout.Label(Z("模型文件：", "Model file: ") + (LocalModels.ResolveSttModelPath(cfg) ?? Z("未下载", "not downloaded")));
            GUILayout.EndVertical();

            // LLM
            GUILayout.Space(6);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("本地翻译 LLM 模型（GGUF，llama.cpp llama-server）", "Local translation LLM model (GGUF, llama.cpp llama-server)"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", GUILayout.Width(30)) && !LocalModels.Busy)
                _llmPresetIdx = (_llmPresetIdx - 1 + LocalModels.LlmPresets.Length) % LocalModels.LlmPresets.Length;
            var lp = LocalModels.LlmPresets[Mathf.Clamp(_llmPresetIdx, 0, LocalModels.LlmPresets.Length - 1)];
            GUILayout.Label((Zh ? lp.NameZh : lp.NameEn) + "  " + lp.SizeText, GUILayout.Width(320));
            if (GUILayout.Button(">", GUILayout.Width(30)) && !LocalModels.Busy)
                _llmPresetIdx = (_llmPresetIdx + 1) % LocalModels.LlmPresets.Length;
            GUILayout.EndHorizontal();
            prevEnabled = GUI.enabled;
            GUI.enabled = prevEnabled && !LocalModels.Busy;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("下载该 LLM 模型", "Download this LLM model"), GUILayout.Width(190)))
                LocalModels.DownloadModel(false, _llmPresetIdx);
            if (GUILayout.Button(Z("下载/更新 LLaMA 运行时", "Download/update LLaMA runtime"), GUILayout.Width(240)))
                LocalModels.DownloadRuntime(false);
            GUILayout.EndHorizontal();
            GUI.enabled = prevEnabled;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("当前选择：", "Selected: ") + (string.IsNullOrWhiteSpace(cfg.LocalLlmModel) ? Z("（自动）", "(auto)") : cfg.LocalLlmModel), GUILayout.Width(340));
            if (GUILayout.Button(Z("切换已下载 LLM 模型", "Cycle downloaded LLM"), GUILayout.Width(190)))
                CycleLocalModel(cfg, false);
            GUILayout.EndHorizontal();
            string lExe = LocalModels.FindLlamaServerExe();
            GUILayout.Label(Z("运行时：", "Runtime: ") + (lExe != null ? lExe : Z("未安装", "not installed")));
            GUILayout.Label(Z("模型文件：", "Model file: ") + (LocalModels.ResolveLlmModelPath(cfg) ?? Z("未下载", "not downloaded")));
            GUILayout.EndVertical();

            // RVC 资源下载 / 简易配置
            GUILayout.Space(6);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("RVC 变声器资源（保存到 models/rvc）", "RVC voice changer resources (saved to models/rvc)"));
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("下载地址", "Download URL"), GUILayout.Width(90));
            string rvcUrl = GUILayout.TextField(cfg.RvcDownloadUrl ?? "", GUILayout.ExpandWidth(true));
            if (rvcUrl != (cfg.RvcDownloadUrl ?? "")) cfg.RvcDownloadUrl = rvcUrl;
            if (GUILayout.Button(Z("下载", "Download"), GUILayout.Width(100)))
                LocalModels.DownloadRvcFile(cfg.RvcDownloadUrl);
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("支持 HuggingFace 链接（简体中文优先 hf-mirror，失败回退 huggingface；其他语言用原站）或直接链接；使用多线程断点续传。",
                "Supports HuggingFace links (zh-CN prefers hf-mirror, falls back to huggingface; other languages use original) or direct links; multi-thread resumable."));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("生成简易 RVC 配置文件/说明/启动脚本", "Generate simple RVC config / README / launcher"), GUILayout.Width(360)))
            {
                string d = VoiceChanger.GenerateRvcConfigFiles(cfg);
                if (!string.IsNullOrEmpty(d)) _rvcGenMsg = Z("已生成: ", "Generated: ") + d;
            }
            GUILayout.Label(_rvcGenMsg ?? "");
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("已下载 RVC 文件：", "Downloaded RVC files: ") + RvcFileListText());
            GUILayout.EndVertical();

            // 状态
            GUILayout.Space(6);
            if (LocalModels.Busy)
            {
                GUILayout.Label(LocalModels.ActiveLabel + "  " + (LocalModels.Progress * 100f).ToString("0.0") + "%");
                float w = Mathf.Max(0f, 360f * Mathf.Clamp01(LocalModels.Progress));
                GUILayout.Box("", GUILayout.Width(w), GUILayout.Height(10));
            }
            GUILayout.Label(Z("状态：", "Status: ") + (LocalModels.Status ?? ""));
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) SaveCfg(Plugin.Store);
            GUILayout.EndHorizontal();
            GUILayout.EndScrollView();
        }

        private static void CycleLocalModel(ModConfig cfg, bool stt)
        {
            try
            {
                var list = LocalModels.DownloadedModels(stt ? ".bin" : ".gguf");
                if (list.Count == 0)
                {
                    if (stt) cfg.LocalSttModel = ""; else cfg.LocalLlmModel = "";
                    SaveCfg(Plugin.Store);
                    return;
                }
                string cur = stt ? cfg.LocalSttModel : cfg.LocalLlmModel;
                int idx = -1;
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals(list[i], cur, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                idx = (idx + 1) % list.Count;
                if (stt) cfg.LocalSttModel = list[idx]; else cfg.LocalLlmModel = list[idx];
                SaveCfg(Plugin.Store);
            }
            catch { }
        }

        // ───────────────────────── 变声器 / Voice Changer ─────────────────────────

        private static string _rvcGenMsg;
        private static string _adminMsg;

        private static List<string> RvcFiles(string ext)
        {
            var list = new List<string>();
            try
            {
                string dir = VoiceChanger.DefaultRvcDir;
                if (!Directory.Exists(dir)) return list;
                foreach (var f in Directory.GetFiles(dir, "*" + ext))
                    if (string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase))
                        list.Add(Path.GetFileName(f));
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return list;
        }

        private static string RvcFileListText()
        {
            var all = new List<string>();
            all.AddRange(RvcFiles(".pth"));
            all.AddRange(RvcFiles(".index"));
            return all.Count > 0 ? string.Join(", ", all.ToArray()) : Z("（无）", "(none)");
        }

        private static void CycleRvcName(ModConfig cfg, bool index)
        {
            var list = RvcFiles(index ? ".index" : ".pth");
            string cur = index ? cfg.RvcIndex : cfg.RvcModel;
            if (list.Count == 0) { if (index) cfg.RvcIndex = ""; else cfg.RvcModel = ""; SaveCfg(Plugin.Store); return; }
            int idx = -1;
            for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], cur, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            idx = (idx + 1) % list.Count;
            if (index) cfg.RvcIndex = list[idx]; else cfg.RvcModel = list[idx];
            SaveCfg(Plugin.Store);
        }

        private static void DrawVoiceChanger(ModConfig cfg)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Label(Z("变声器：只处理发送给其他玩家的语音（Dissonance 发送管线），不影响语音识别（STT）使用的原始麦克风音频。",
                "Voice changer: only processes the audio sent to other players (Dissonance send pipeline); STT still uses the raw microphone audio."));

            bool vc = GUILayout.Toggle(cfg.VoiceChangerEnabled, Z(cfg.VoiceChangerEnabled ? "变声器：已开启" : "变声器：已关闭", cfg.VoiceChangerEnabled ? "Voice changer: ON" : "Voice changer: OFF"));
            if (vc != cfg.VoiceChangerEnabled) cfg.VoiceChangerEnabled = vc;

            GUILayout.Space(4);
            GUILayout.Label(Z("内置简易变声声色（默认少女）：", "Built-in simple voice presets (default Girl):"));
            GUILayout.BeginHorizontal();
            foreach (var p in VoiceChanger.Presets)
            {
                bool sel = string.Equals(cfg.VoiceChangerPreset, p.Key, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button((sel ? "● " : "") + (Zh ? p.Zh : p.En), GUILayout.Width(110)))
                    cfg.VoiceChangerPreset = p.Key;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("额外升降调（半音）", "Pitch offset (semitones)"), GUILayout.Width(170));
            float po = GUILayout.HorizontalSlider(cfg.VoiceChangerPitchOffset, -6f, 6f, GUILayout.Width(200));
            if (Math.Abs(po - cfg.VoiceChangerPitchOffset) > 0.01f) cfg.VoiceChangerPitchOffset = Mathf.Round(po * 2f) / 2f;
            GUILayout.Label(cfg.VoiceChangerPitchOffset.ToString("0.0"), GUILayout.Width(50));
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("RVC 自定义变声模型（勾选后覆盖内置变声；需本地 RVC HTTP 桥接服务）",
                "RVC custom voice model (overrides built-in presets; requires a local RVC HTTP bridge service)"));
            bool rvc = GUILayout.Toggle(cfg.RvcEnabled, Z(cfg.RvcEnabled ? "启用 RVC：已开启" : "启用 RVC：已关闭", cfg.RvcEnabled ? "Enable RVC: ON" : "Enable RVC: OFF"));
            if (rvc != cfg.RvcEnabled) cfg.RvcEnabled = rvc;
            bool auto = GUILayout.Toggle(cfg.RvcAutoStart, Z("启用 RVC 时自动随 mod 启动 RVC（使用下方启动路径，留空则执行 models/rvc/start_rvc.bat）",
                "Auto-start RVC with the mod when RVC is enabled (uses launch path below; empty = models/rvc/start_rvc.bat)"));
            if (auto != cfg.RvcAutoStart) cfg.RvcAutoStart = auto;

            string v;
            v = Field(Z("RVC 服务地址", "RVC API URL"), cfg.RvcApiUrl); if (v != (cfg.RvcApiUrl ?? "")) cfg.RvcApiUrl = v;
            v = Field(Z("RVC 接口路径", "RVC API path"), cfg.RvcApiPath); if (v != (cfg.RvcApiPath ?? "")) cfg.RvcApiPath = v;
            v = Field(Z("RVC 启动路径", "RVC launch path"), cfg.RvcLaunchPath); if (v != (cfg.RvcLaunchPath ?? "")) cfg.RvcLaunchPath = v;
            v = Field(Z("RVC 启动参数", "RVC launch args"), cfg.RvcLaunchArgs); if (v != (cfg.RvcLaunchArgs ?? "")) cfg.RvcLaunchArgs = v;

            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("RVC 模型(.pth)：", "RVC model (.pth): ") + (string.IsNullOrWhiteSpace(cfg.RvcModel) ? Z("（未选择）", "(none)") : cfg.RvcModel), GUILayout.Width(360));
            if (GUILayout.Button(Z("切换模型", "Cycle model"), GUILayout.Width(120))) CycleRvcName(cfg, false);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("RVC 索引(.index)：", "RVC index (.index): ") + (string.IsNullOrWhiteSpace(cfg.RvcIndex) ? Z("（无）", "(none)") : cfg.RvcIndex), GUILayout.Width(360));
            if (GUILayout.Button(Z("切换索引", "Cycle index"), GUILayout.Width(120))) CycleRvcName(cfg, true);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("变调（半音）", "Pitch (semitones)"), GUILayout.Width(120));
            int rp = Mathf.RoundToInt(GUILayout.HorizontalSlider(cfg.RvcPitch, -12f, 12f, GUILayout.Width(160)));
            if (rp != cfg.RvcPitch) cfg.RvcPitch = rp;
            GUILayout.Label(cfg.RvcPitch.ToString(), GUILayout.Width(40));
            GUILayout.Label("Index Rate", GUILayout.Width(80));
            float ir = GUILayout.HorizontalSlider(cfg.RvcIndexRate, 0f, 1f, GUILayout.Width(120));
            if (Math.Abs(ir - cfg.RvcIndexRate) > 0.005f) cfg.RvcIndexRate = Mathf.Round(ir * 100f) / 100f;
            GUILayout.Label(cfg.RvcIndexRate.ToString("0.00"), GUILayout.Width(40));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("算法", "Method"), GUILayout.Width(60));
            foreach (var m in new[] { "rmvpe", "harvest", "pm" })
            {
                bool sel = string.Equals(cfg.RvcMethod, m, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button((sel ? "● " : "") + m, GUILayout.Width(90))) cfg.RvcMethod = m;
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("RVC 状态：", "RVC status: ") + (VoiceChanger.RvcProcessRunning ? Z("进程运行中", "process running") : Z("进程未运行", "process not running"))
                + (string.IsNullOrWhiteSpace(VoiceChanger.RvcLastError) ? "" : "  " + Z("错误：", "error: ") + VoiceChanger.RvcLastError));
            GUILayout.Label(Z("提示：RVC 模型/配置下载与简易配置文件生成在「本地模型」页；音频以 0.5 秒分块发送到 RVC 服务，延迟取决于推理速度。",
                "Tip: download RVC files and generate simple config on the Local Models tab. Audio is sent to RVC in 0.5s chunks; latency depends on inference speed."));
            GUILayout.EndVertical();

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) SaveCfg(Plugin.Store);
            if (GUILayout.Button(Z("生成简易 RVC 配置文件", "Generate simple RVC config files"), GUILayout.Width(240)))
            {
                string d = VoiceChanger.GenerateRvcConfigFiles(cfg);
                if (!string.IsNullOrEmpty(d)) _rvcGenMsg = Z("已生成: ", "Generated: ") + d;
            }
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_rvcGenMsg)) GUILayout.Label(_rvcGenMsg);
            GUILayout.EndScrollView();
        }

        // ───────────────────────── 重连 / Reconnect ─────────────────────────

        private static void DrawReconnect(ModConfig cfg)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Label(Z("断线重连接管（仅房主生效；游戏版本不一致时自动兼容性自检，通过则继续生效，否则自动屏蔽且不影响其它功能与正常游玩）",
                "Reconnect takeover (host only; on version mismatch a compatibility self-check runs: if compatible it stays enabled, otherwise it is auto-disabled without affecting other features or gameplay)"));
            cfg.ReconnectTakeoverEnabled = GUILayout.Toggle(cfg.ReconnectTakeoverEnabled, Z(
                "允许掉线变假人的玩家凭相同 SteamId/账号 id 重新接管原角色并补发完整对局状态",
                "Allow a disconnected (dummy) player with the same SteamId/account id to take over the original character and receive full game state"));
            cfg.ModuleLlmLog = GUILayout.Toggle(cfg.ModuleLlmLog, Z("调试日志同步写入 BepInEx\\LogOutput.log", "Also write debug logs to BepInEx\\LogOutput.log"));
            GUILayout.Space(8);
            GUILayout.Label(Z("当前状态：", "Status: ") + StatusText());
            GUILayout.Space(8);
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) SaveCfg(Plugin.Store);
            GUILayout.EndScrollView();
        }

        private static string StatusText()
        {
            try
            {
                var room = GameRoom.Instance;
                if (room == null) return Z("未在对局中（不在房间）", "not in a room");
                return Z("房间状态=", "room state=") + room.State + Z(" 人数=", " players=") + room.Players.Count
                    + Z(" 重连兼容=", " reconnect ok=") + Plugin.VersionOk + Z(" 房主=", " is host=") + Gate.HostActive();
            }
            catch { return Z("未知", "unknown"); }
        }

        // ───────────────────────── 屏蔽词 / Chat Word Filter ─────────────────────────

        private static void DrawChatFilter(ModConfig cfg) { DrawChatFilterSections(cfg, 0); }
        private static void DrawImageSettings(ConfigStore store, ModConfig cfg) { DrawChatFilterSections(cfg, 1); }
        private static void DrawAdminSettings(ConfigStore store, ModConfig cfg) { DrawChatFilterSections(cfg, 2); }

        private static void DrawChatFilterSections(ModConfig cfg, int section)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            bool isHost = false;
            try { isHost = Gate.HostActive(); } catch { }
            if (section == 0)
            {
            // ── 安全检测（主机端优先处理 + 客户端可选二次检查） ──
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("安全检测（链接 / 外链图片 / 图片文件）", "Security scanning (links / external images / image files)"), GUILayout.ExpandWidth(true));
            if (isHost)
            {
                GUILayout.Label(Z("当前为主机端：安全检查强制开启（不可关闭），主机端检查通过后才转发给客户端。",
                    "Host mode: security scan is always ON (cannot disable); content is forwarded only after host check."), GUILayout.ExpandWidth(true));
            }
            else
            {
                bool cli = GUILayout.Toggle(cfg.ClientSecurityCheckEnabled, Z("客户端二次安全检查（取消勾选 = 仅信任主机端检查结果，不再重复检查）",
                    "Client secondary security check (uncheck = trust host result only, skip re-check)"));
                if (cli != cfg.ClientSecurityCheckEnabled) cfg.ClientSecurityCheckEnabled = cli;
            }
            GUILayout.Label(Z("当前调用安全软件（优先级：卡巴斯基 > 360 > 火绒 > Windows Defender，仅选一个）：",
                "Active security software (priority Kaspersky > 360 > Huorong > Defender, one only): ") + AvScanner.ActiveName
                + (AvScanner.AmsiReady ? Z("（AMSI 无感知检测就绪）", " (AMSI ready)") : Z("（AMSI 不可用，使用本地规则/情报库）", " (AMSI unavailable)")), GUILayout.ExpandWidth(true));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("重新检测已安装安全软件", "Re-detect security software"), GUILayout.Width(200))) AvScanner.Refresh();
            GUILayout.EndHorizontal();
            bool feeds = GUILayout.Toggle(cfg.SecurityOnlineFeeds, Z("启用 Phishing Army 免费威胁情报库（自动缓存，每 6 小时更新）",
                "Enable free Phishing Army threat feed (cached, refreshed every 6h)"));
            if (feeds != cfg.SecurityOnlineFeeds) cfg.SecurityOnlineFeeds = feeds;
            GUILayout.BeginHorizontal();
            GUILayout.Label("VirusTotal API Key", GUILayout.Width(140));
            string vtKey = GUILayout.TextField(cfg.SecurityVirusTotalApiKey ?? "", GUILayout.ExpandWidth(true));
            if (vtKey != (cfg.SecurityVirusTotalApiKey ?? "")) cfg.SecurityVirusTotalApiKey = vtKey;
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("可选：填写免费申请的 VirusTotal API Key（virustotal.com 免费注册），对 URL/文件哈希做信誉查询（同步等待结果后再显示内容，只查询不上传文件）。",
                "Optional: free VirusTotal API key; URL/file-hash reputation lookup (waits for result before showing content; queries only, never uploads files)."), GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            }

            if (section == 1)
            {
            // 主机端图片开关
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(Z("图片发送功能（图片/图床）", "Image sending (images / image host)"), GUILayout.ExpandWidth(true));
            bool imageHostEn = GUILayout.Toggle(cfg.ImageHostEnabled, Z("启用第三方图床（freeimage.host / iili.io，其他玩家从外链下载；上传失败自动回退 Steam/局域网）",
                "Enable third-party image host (freeimage.host / iili.io; others download from URL; falls back to Steam/LAN on failure)"));
            if (imageHostEn != cfg.ImageHostEnabled) cfg.ImageHostEnabled = imageHostEn;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("图床 API Key", "Image host API key"), GUILayout.Width(220));
            string hostKey = GUILayout.TextField(cfg.ImageHostApiKey ?? "", GUILayout.Width(260));
            if (hostKey != (cfg.ImageHostApiKey ?? "")) cfg.ImageHostApiKey = hostKey;
            GUILayout.Label(Z("（freeimage.host 免费申请；留空使用内置公共演示 Key）", "(free at freeimage.host; blank = built-in demo key)"));
            GUILayout.EndHorizontal();
            if (isHost)
            {
                bool imgEn = GUILayout.Toggle(cfg.ChatImageEnabled, Z("允许玩家发送图片（关闭后主机拦截所有图片消息并提示“主机已关闭图片发送功能”）",
                    "Allow players to send images (when OFF host blocks all image messages and shows notice)"));
                if (imgEn != cfg.ChatImageEnabled) cfg.ChatImageEnabled = imgEn;
                GUILayout.BeginHorizontal();
                GUILayout.Label(Z("本机公网/DDNS 图片地址", "Public/DDNS image address"), GUILayout.Width(220));
                string pubIp = GUILayout.TextField(cfg.ChatImagePublicIP ?? "", GUILayout.Width(220));
                if (pubIp != (cfg.ChatImagePublicIP ?? "")) cfg.ChatImagePublicIP = pubIp;
                GUILayout.Label(Z("（可填 IP 或 DDNS 域名；主机优先提供，主机没有则发送者自己；之后虚拟局域网）", "(IP or DDNS domain; host preferred, then sender, then virtual LAN)"));
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label(Z("当前图片发送由主机端开关控制（本地无法修改）。", "Image sending is controlled by the host's toggle."), GUILayout.ExpandWidth(true));
            }
            GUILayout.EndVertical();
            }

            if (section == 2)
            {
            GUILayout.BeginVertical(GUI.skin.box);
            // 管理员名单
            GUILayout.Label(Z("管理员名单（每行一个玩家名；仅主机可设置；按添加顺序为继承顺位；管理员可在聊天输入 !kick 玩家名 或 !start，或直接在下方列表操作）",
                "Admin list (one player name per line; host editable; order = priority; admins can use !kick/!start or buttons below)"), GUILayout.ExpandWidth(true));
            if (isHost)
            {
                cfg.AdminPlayers = GUILayout.TextArea(cfg.AdminPlayers ?? "", GUILayout.MinHeight(50), GUILayout.ExpandWidth(true));
                var adminList = AdminManager.GetAdmins();
                GUILayout.Label(Z("当前管理员顺位：", "Admins in order: ") + (adminList.Count > 0 ? string.Join(" > ", adminList.ToArray()) : Z("（无）", "(none)")), GUILayout.ExpandWidth(true));
                for (int i = 0; i < adminList.Count; i++)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label((i + 1) + ". " + adminList[i], GUILayout.Width(220));
                    if (GUILayout.Button("↑", GUILayout.Width(28)) && i > 0) AdminManager.MoveAdmin(i, -1);
                    if (GUILayout.Button("↓", GUILayout.Width(28)) && i < adminList.Count - 1) AdminManager.MoveAdmin(i, 1);
                    if (GUILayout.Button(Z("移除", "Remove"), GUILayout.Width(70))) AdminManager.RemoveAdmin(adminList[i]);
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                var adminList = AdminManager.GetAdmins();
                GUILayout.Label(Z("当前管理员顺位：", "Admins in order: ") + (adminList.Count > 0 ? string.Join(" > ", adminList.ToArray()) : Z("（无）", "(none)")), GUILayout.ExpandWidth(true));
            }

            // 当前房间玩家：主机/管理员可直接操作
            var roomPlayers = AdminManager.GetRoomPlayers();
            GUILayout.Space(4);
            GUILayout.Label(Z("当前房间玩家（主机可直接添加/移除管理员并踢人；管理员可直接踢人/开始游戏）：",
                "Room players (host can add/remove admins and kick; admins can kick/start):"), GUILayout.ExpandWidth(true));
            bool localAdmin = AdminManager.IsLocalAdmin();
            string localName = AdminManager.LocalPlayerName();
            if (roomPlayers.Count == 0)
                GUILayout.Label(Z("（当前不在房间/无玩家）", "(not in a room)"), GUILayout.ExpandWidth(true));
            foreach (var rp in roomPlayers)
            {
                GUILayout.BeginHorizontal();
                string tag = (rp.IsHost ? Z("[主机] ", "[Host] ") : "") + rp.Name + (rp.IsAdmin ? Z(" [管理员]", " [Admin]") : "");
                GUILayout.Label(tag, GUILayout.ExpandWidth(true));
                if (isHost)
                {
                    if (rp.IsAdmin) { if (GUILayout.Button(Z("移除管理员", "Remove admin"), GUILayout.Width(100))) AdminManager.RemoveAdmin(rp.Name); }
                    else { if (GUILayout.Button(Z("设为管理员", "Add admin"), GUILayout.Width(100))) AdminManager.AddAdmin(rp.Name); }
                }
                bool canKick = (isHost && !rp.IsHost) || (!isHost && localAdmin && !rp.IsHost && !string.Equals(rp.Name, localName, StringComparison.OrdinalIgnoreCase));
                if (canKick)
                {
                    if (GUILayout.Button(Z("踢出", "Kick"), GUILayout.Width(60)))
                    {
                        string msg;
                        AdminManager.RequestKick(rp.Name, rp.Pid, out msg);
                        _adminMsg = msg;
                    }
                }
                GUILayout.EndHorizontal();
            }
            if (isHost || localAdmin)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Z("开始游戏（主机/管理员）", "Start game (host/admin)"), GUILayout.Width(220)))
                {
                    string msg;
                    AdminManager.RequestStartGame(out msg);
                    _adminMsg = msg;
                }
                GUILayout.Label(_adminMsg ?? "", GUILayout.ExpandWidth(true));
                GUILayout.EndHorizontal();
            }
            GUILayout.Label(Z("聊天指令：!help 查看指令（! 与 ！均可）；!kick 玩家名 / !start 管理员可用；!img on|off 主机可用。",
                "Chat commands: !help; !kick <name> / !start for admins; !img on|off for host."), GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            }

            if (section == 0)
            {
            GUILayout.Space(6);
            GUILayout.Label(Z("主机端自定义屏蔽词（仅房主对局生效，覆盖普通聊天 / 设备聊天 / 队伍内通信）",
                "Host-side custom blocked words (host only; applies to normal chat / device chat / team radio)"));
            bool en = GUILayout.Toggle(cfg.ChatBlockEnabled, Z(cfg.ChatBlockEnabled ? "屏蔽词拦截：已开启" : "屏蔽词拦截：已关闭", cfg.ChatBlockEnabled ? "Word filter: ON" : "Word filter: OFF"));
            if (en != cfg.ChatBlockEnabled) cfg.ChatBlockEnabled = en;

            GUILayout.Space(4);
            GUILayout.Label(Z("自定义屏蔽词（每行一个，或用逗号分隔）", "Custom blocked words (one per line or comma-separated)"));
            cfg.ChatBlockWords = GUILayout.TextArea(cfg.ChatBlockWords ?? "", GUILayout.MinHeight(140), GUILayout.ExpandWidth(true));
            GUILayout.Label(Z("当前自定义词数量：", "Custom words: ") + ChatWordFilter.CustomCount);

            GUILayout.Space(6);
            GUILayout.Label(Z("拦截提示（留空 = 使用游戏官方提示）", "Block prompt (empty = official game prompt)"));
            GUILayout.Label(Z("官方提示预览：", "Official prompt preview: ") + ChatWordFilter.OfficialPromptPreview(), GUILayout.ExpandWidth(true));
            cfg.ChatBlockPrompt = GUILayout.TextField(cfg.ChatBlockPrompt ?? "", GUILayout.ExpandWidth(true));

            GUILayout.Space(8);
            GUILayout.BeginVertical(GUI.skin.box);
            bool clear = GUILayout.Toggle(cfg.ChatBlockClearOfficial, Z("清空官方屏蔽词（游戏 ChatFilter 列表；取消勾选可恢复）",
                "Clear official blocked words (game ChatFilter list; unchecking restores)"));
            if (clear != cfg.ChatBlockClearOfficial) cfg.ChatBlockClearOfficial = clear;
            GUILayout.Label(Z("当前官方屏蔽词数量：", "Official words: ") + ChatWordFilter.OfficialCount()
                + (ChatWordFilter.OfficialCleared ? Z("（已清空）", " (cleared)") : ""));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) SaveCfg(Plugin.Store);
            if (GUILayout.Button(Z("立即清空官方屏蔽词", "Clear official now"), GUILayout.Width(180)))
            {
                cfg.ChatBlockClearOfficial = true;
                SaveCfg(Plugin.Store);
                ChatWordFilter.ClearOfficial();
            }
            if (GUILayout.Button(Z("恢复官方屏蔽词", "Restore official"), GUILayout.Width(160)))
            {
                cfg.ChatBlockClearOfficial = false;
                SaveCfg(Plugin.Store);
                ChatWordFilter.RestoreOfficial();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Label(Z("说明：自定义屏蔽词命中时，主机端会把该消息内容替换为拦截提示后再广播（默认使用游戏官方 ChatFiltered 提示文本，也可自定义）；清空官方屏蔽词仅影响主机端本机的官方 ChatFilter 列表。",
                "Note: when a custom blocked word hits, the host replaces the message with the block prompt before broadcasting (defaults to the official ChatFiltered text). Clearing official words only affects the official ChatFilter list on the host."), GUILayout.ExpandWidth(true));
            }
            if (section != 0)
            {
                GUILayout.Space(8);
                if (GUILayout.Button(Z("保存并热加载", "Save & hot reload"))) SaveCfg(Plugin.Store);
            }
            GUILayout.EndScrollView();
        }

        // ───────────────────────── 声明/指南 / Notice & Guide ─────────────────────────

        private const string NoticeZh =
@"Deadly Trick Translator（以下简称“本模组”）免责声明与简易使用指南

一、性质与用途
1. 本模组为个人技术学习项目，仅供学习、研究和技术交流使用，不得用于任何商业用途、盈利目的或违反法律法规的活动。
2. 本模组不修改游戏本体文件，仅通过 BepInEx 框架以插件方式运行。使用前请确认您已合法购买并拥有正版《Deadly Trick》游戏，并遵守游戏用户协议、Steam 服务条款及您所在地区的法律法规。
3. 本模组与游戏开发商、发行商、Steam 及其他第三方服务商无任何关联、赞助或授权关系。

二、人工智能生成声明
4. 本模组的源代码、配置、文案及相关内容完全依靠人工智能生成。参与生成的模型包括：Qwen4-Max、DeepSeek V4.1 Flash 1214、DeepSeek V4 Pro。
5. 人工智能生成内容可能存在错误、遗漏或不准确之处，本模组不保证其完整性、准确性和适用性，请使用者自行评估并承担使用风险。

三、第三方服务与数据
6. 本模组提供 Google、Bing、DeepL、LLM 及本地语音/翻译模型等可选接入能力。相关 API Key、模型与配置均保存在使用者本地设备中，本模组不会主动收集或上传使用者的个人信息。
7. 使用第三方在线翻译、语音识别或大模型服务时，相关请求会发送至对应服务商，请自行遵守该服务商的服务条款、隐私政策及所在地法律法规；因使用第三方服务产生的费用、数据或合规问题由使用者自行承担。本地模型、Whisper/LLaMA 运行时、RVC 模型及第三方变声服务由使用者自行选择与下载，须遵守相应模型许可、服务条款及法律法规；本模组不附带任何第三方模型文件。

四、免责条款
8. 本模组按“现状”（AS IS）提供，不作任何明示或默示的保证，包括但不限于适销性、特定用途适用性及不侵权保证。
9. 在适用法律允许的最大范围内，本模组的作者及贡献者对因使用或无法使用本模组而产生的任何直接、间接、附带、特殊或后果性损失（包括但不限于账号封禁、数据丢失、设备故障、第三方索赔等）不承担责任。
10. 使用者应合法、合理使用本模组，不得利用本模组制作、传播违法违规信息，不得侵犯他人合法权益，不得从事危害网络安全、破坏计算机信息系统等违反《中华人民共和国网络安全法》《数据安全法》《个人信息保护法》《民法典》《著作权法》等法律法规的行为。因使用者违规使用产生的一切法律责任由使用者自行承担。
11. 如本模组任何内容侵犯了您的合法权益，请及时联系作者核实并删除。
12. 本声明适用中华人民共和国法律（如适用）。如本声明任何条款与法律法规相冲突，以法律法规为准，其余条款继续有效。

五、简易使用指南
1. 安装/更新：先退出游戏，运行安装包内的“安装.exe”（自动读取 Steam 注册表与库目录识别 Deadly Trick 安装路径并部署 BepInEx 与插件；检测到旧版本或相同版本自动覆盖更新，配置保留；检测到旧版 DeadlyTrickAI 自动移出并备份以防冲突；国内环境下载使用镜像站并支持原站回退，也可回退使用“安装.ps1 / 安装.bat”），完成后从 Steam 正常启动游戏。
2. 按 F9 打开控制面板（若 F9 被其他程序占用/冲突，可打开游戏原生设置菜单，点击右上方「打开翻译/变声器控制面板」按钮），按 F8 切换翻译总开关；聊天框右侧语言按钮左键下一个语言、右键上一个语言。
3. 翻译页：开启翻译，选择引擎（Google / Bing / DeepL Free / DeepL Pro / LLM）和发送目标语言、母语；其他语种在 F9 配置为自定义语言后，快捷按钮显示“自”。游戏内电脑/设备聊天以及黑/黑幕队伍内通信（Radio）的收发消息也使用同一套翻译配置（输入框不新增按钮；队伍内译文追加在原文后同一气泡显示，气泡已解除行数/宽高限制）；翻译结果有内存+磁盘缓存（最多 4000 条），避免重复消耗额度。
4. 端点/LLM 页：填写 LLM 端点 BaseUrl、ApiKey、Model（OpenAI 兼容接口，如硅基流动、本地 Ollama 等）。
5. 语音翻译：在翻译页开启 STT 并填写 BaseUrl/ApiKey/Model；可开启“翻译其他玩家语音”和“识别我的语音 → LLM 校准 → 翻译 → 自动发送”。自己的语音仅在翻译开启且未勾选“原文直发”时识别/翻译/发送。
6. 本地模型：在“本地模型”页点击下载 Whisper/LLaMA 运行时与模型（多线程分块下载 + 断点续传，自动按 CPU 核心调整并发；简体中文优先镜像站 hf-mirror 失败回退原站，其他语言原站），或循环选择已下载模型；模型保存路径可配置，留空默认为 mod 根目录下的 models 文件夹。云端未配置或调用失败时自动使用本地模型作为备用。
7. 词典：在“词典”页编辑游戏专有名词的中英文对照；非 LLM 翻译会自动把游戏名词替换为词典英文，并在译为中文时校准为标准中文名。
8. 变声器：在“变声器”页勾选启用，默认可选少女/萝莉/正太/大叔/御姐等预设（只处理发给其他玩家的语音，不影响 STT 原始音频）；可启用 RVC 自定义模型并在本地模型页下载 RVC 资源/生成简易配置与启动脚本，勾选后自动随 mod 启动 RVC。
9. 断线重连：仅房主生效；游戏版本号不一致时会自动执行兼容性自检，兼容则继续生效，不兼容则自动屏蔽该功能，不影响翻译、变声器、面板等其它功能，也不影响游戏正常游玩。
10. 音乐与聊天增强：F7 显示/隐藏网易云音乐播放器悬浮窗（可展开为完整播放器，支持搜索/歌单导入/缓存上限/音质/播放给其他玩家）；F6 打开图片发送窗口（客户端/主机端，支持剪贴板截图 Ctrl+V、本地/外链图片）；普通聊天支持 emoji 与蓝色超链接（Ctrl+点击打开），队伍/电脑消息支持 emoji。
11. 安全检测：发送/显示超链接、外链图片、图片文件前检测。主机端强制检查（不可关闭）并在转发前处理，客户端可在 F9「屏蔽词」页选择是否二次检查（默认开启）；检测引擎为本地规则 + 系统已安装杀毒软件（通过 AMSI 无感知调用，按卡巴斯基 > 360 > 火绒 > Windows Defender 只选一个）+ Phishing Army 免费情报库 + 可选的 VirusTotal 免费 API Key（F9 填写，填后同步查询）。风险内容自动屏蔽并提示“XXX安全工具检测到风险内容（具体内容），本次屏蔽由（主机端/客户端）进行”，检查结束前不显示链接/图片内容。
12. 屏蔽词（主机端）：F9「屏蔽词」页可开关自定义屏蔽词（每行或逗号分隔）与自定义拦截提示（留空使用游戏官方 ChatFiltered 提示）；可勾选/按钮清空官方屏蔽词并可随时恢复；命中时消息内容替换为拦截提示后广播。
13. 图片：客户端/主机端均可发送（截图 Ctrl+V 或 F6 导入本地/外链），发送端自动压缩至目标大小（最长边 800px、≤ChatImageMaxKB 默认 512KB），过大图片自动降分辨率/质量；接收端默认显示缩略图，点击放大，放大后点图片右上角 X 或点击图片外空白处关闭；图片缓存上限 ChatImageCacheMaxMB 默认 64MB（超出按最旧依次清理），主机关闭游戏可自动清空。
14. 音乐播放器：F7 悬浮窗可展开；网易云搜索/歌单导入、歌曲缓存（上限可调）、音质选择（默认无损 WAV：从 FLAC 经 flac.exe 解码，失败自动回退最高可用 MP3）、可勾选播放给其他玩家。
15. 变声器：F9「变声器」页；内置少女/萝莉/正太/大叔/御姐预设与升降调；可配置 RVC 本地桥接服务并随 mod 自动启动；只处理 Dissonance 发送帧，不影响语音识别 STT。
16. 本地模型：F9「模型」页下载/选择 Whisper STT 与 Qwen GGUF 本地模型，自动按 CPU 核心多线程分块下载并断点续传（简体中文优先 hf-mirror 镜像失败回退 huggingface，其他语言原站）；云端未配置或失败时自动使用本地模型备用；模型保存路径可配置（默认 mod 根目录下 models 文件夹）。";

        private const string NoticeEn =
@"Deadly Trick Translator (""this mod"") Disclaimer and Quick Start Guide

1. Nature and Purpose
1) This mod is a personal technical learning project, provided for study, research and technical exchange only. It must not be used for commercial purposes, profit, or any activity that violates laws or regulations.
2) This mod does not modify the game's original files; it runs as a BepInEx plugin. You must own a legitimate copy of Deadly Trick and comply with the game's terms of service, Steam's terms and the laws of your jurisdiction.
3) This mod is not affiliated with, sponsored by, or authorized by the game developer, publisher, Steam or any third-party service provider.

2. AI-Generated Content Statement
4) The source code, configuration, texts and related content of this mod are entirely generated by artificial intelligence. The participating models include: Qwen4-Max, DeepSeek V4.1 Flash 1214, DeepSeek V4 Pro.
5) AI-generated content may contain errors, omissions or inaccuracies. This mod makes no guarantee of completeness, accuracy or fitness; users must evaluate and bear the risks themselves.

3. Third-Party Services and Data
6) This mod optionally connects to Google, Bing, DeepL, LLM and local speech/translation models. API keys, models and configurations are stored locally on the user's device; this mod does not actively collect or upload personal information.
7) When using third-party online translation, speech recognition or LLM services, requests are sent to the respective providers. You must comply with their terms, privacy policies and local laws. Fees, data or compliance issues arising from third-party services are borne by the user. Local models, Whisper/LLaMA runtimes, RVC models and third-party voice services are chosen and downloaded by the user, who must comply with their licenses, terms and applicable laws; this mod bundles no third-party model files.

4. Disclaimer
8) This mod is provided ""AS IS"" without any express or implied warranty, including but not limited to merchantability, fitness for a particular purpose and non-infringement.
9) To the maximum extent permitted by applicable law, the authors and contributors are not liable for any direct, indirect, incidental, special or consequential damages (including account bans, data loss, device failure, third-party claims, etc.) arising from the use of or inability to use this mod.
10) Users must use this mod lawfully and reasonably, must not create or spread illegal content, infringe others' rights, or endanger cybersecurity or computer information systems in violation of the Cybersecurity Law, Data Security Law, Personal Information Protection Law, Civil Code, Copyright Law of the People's Republic of China and other applicable laws. Users bear all legal responsibility for their misuse.
11) If any content of this mod infringes your lawful rights, please contact the author for verification and removal.
12) This notice is governed by the laws of the People's Republic of China where applicable. If any clause conflicts with law, the law prevails and the remaining clauses remain valid.

5. Quick Start Guide
1) Install/update: exit the game and run Install.exe in the package. It reads the Steam registry and library folders to locate Deadly Trick automatically, then deploys BepInEx and the plugin. Older or same versions are overwritten automatically with config preserved; legacy DeadlyTrickAI is moved to a backup folder to avoid conflicts. Downloads use a mirror first with original-site fallback for Chinese locale; Install.ps1 / Install.bat remain as fallback. Then launch from Steam.
2) Press F9 to open the control panel (if F9 conflicts with other software, open the game's native Settings menu and click the ""Open Translator Panel"" button at the top-right); press F8 to toggle translation. Left-click / right-click the language button beside the chat box to cycle languages.
3) Translation tab: enable translation, choose engine (Google / Bing / DeepL Free / DeepL Pro / LLM), outgoing target language and native language. Other languages configured as Custom in F9 make the quick button show CUSTOM. In-game computer/device chats and Black/Mastermind team radio messages use the same translation config for both incoming and outgoing messages; no extra buttons are added to input fields. Team radio translations are appended to the original message in the same bubble, with line/width/height limits removed. Translation results are cached in memory and on disk (up to 4000 entries) to avoid repeated quota usage.
4) Endpoints/LLM tab: fill in BaseUrl, ApiKey and Model of an OpenAI-compatible endpoint.
5) Voice translation: enable STT and fill in BaseUrl/ApiKey/Model; enable translating other players' voices and/or ""recognize my own voice -> LLM calibration -> translate -> auto send"". Own voice is recognized/translated/sent only when translation is enabled and Send Original is not checked.
6) Local Models tab: download Whisper/LLaMA runtimes and models (multi-thread range download with resume; auto threads by CPU cores; zh-CN prefers hf-mirror with huggingface fallback, other languages use huggingface), or cycle downloaded models. The model save path is configurable; empty means the models folder under the mod root. Local models are used automatically when cloud APIs are unconfigured or fail.
7) Glossary tab: edit game term mappings (Chinese=English=aliases). Non-LLM translation replaces game terms with dictionary English and calibrates Chinese results to standard names.
8) Voice Changer tab: enable simple presets (Girl default / Loli / Shota / Uncle / Mature) that only affect outgoing voice sent to other players (STT raw audio is unaffected); optionally enable an RVC model and download RVC resources / generate simple config and launcher on the Local Models tab; RVC can auto-start with the mod.
9) Reconnect tab: host only. On a game version mismatch a compatibility self-check runs; if compatible it stays enabled, otherwise only reconnect is auto-disabled without affecting other features or gameplay.
10) Music & chat enhancements: press F7 to show/hide the NetEase music player overlay (expand to full player; search/import playlist/cache limit/quality/play to others); press F6 for the image sender window (client/host; clipboard screenshot via Ctrl+V, local/external image); normal chat supports emoji and blue hyperlinks (Ctrl+click to open); team/device messages support emoji.
11) Security scanning: the host always scans (cannot disable) before forwarding; clients may optionally re-check (F9 Filter tab, default on). Engines: local rules + installed antivirus via AMSI (one selected by priority Kaspersky > 360 > Huorong > Windows Defender) + Phishing Army feed + optional VirusTotal free API key entered in F9 (synchronous lookup). Risky content is blocked with chat notice ""XXX security tool detected risky content (...), blocked by host/client"" and content is not shown before scanning finishes.
12) Blocked words (host): F9 Filter tab toggles custom blocked words (one per line or comma-separated) and a custom block prompt (empty = official ChatFiltered prompt); official filtered words can be cleared/restored with a checkbox or buttons; matching messages are replaced by the prompt before broadcast.
13) Images: client and host can both send (Ctrl+V paste a screenshot or F6 to import local/external image); the sender auto-compresses to target size (max edge 800px, <= ChatImageMaxKB default 512KB), reducing resolution/quality as needed; receivers see a thumbnail by default, click to enlarge, close via the X at the image top-right or by clicking blank space outside; image cache limit ChatImageCacheMaxMB default 64MB (oldest cleared first) and can be cleared automatically when the host exits.
14) Music player: F7 overlay expandable to a full player; NetEase search/playlist import, song cache with configurable limit, quality selection (default Lossless WAV decoded from FLAC via flac.exe, fallback to highest MP3), optional play-to-other-players.
15) Voice changer: F9 Voice tab; built-in Girl/Loli/Shota/Uncle/Mature presets and pitch offset; optional RVC local bridge service with auto-start; only processes Dissonance outgoing frames and never affects STT.
16) Local models: F9 Models tab to download/select Whisper STT and Qwen GGUF local models with auto CPU-based multi-thread range download and resume (zh-CN prefers hf-mirror then huggingface, other languages use huggingface); used automatically as fallback when cloud APIs are unconfigured or fail; model folder configurable (default models under mod root).";

        private static void DrawNotice()
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            var style = new GUIStyle(GUI.skin.label);
            style.wordWrap = true;
            style.richText = false;
            GUILayout.Label(Z(NoticeZh, NoticeEn), style);
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("GitHub 项目主页", "GitHub Repository"), GUILayout.Width(180)))
                UpdateChecker.OpenGitHub();
            if (GUILayout.Button(UpdateChecker.Checking ? Z("检查中...", "Checking...") : Z("检查更新", "Check for Updates"), GUILayout.Width(150)))
                UpdateChecker.CheckAsync(true);
            if (!string.IsNullOrWhiteSpace(UpdateChecker.LatestUrl) && GUILayout.Button(Z("打开 Release 页面", "Open Release Page"), GUILayout.Width(190)))
                UpdateChecker.OpenReleasePage();
            GUILayout.EndHorizontal();
            GUILayout.Label("GitHub: " + UpdateChecker.GitHubUrl, style);
            string updateStatus = Z(UpdateChecker.StatusZh, UpdateChecker.StatusEn);
            if (!string.IsNullOrWhiteSpace(updateStatus))
                GUILayout.Label((UpdateChecker.HasUpdate ? Z("【发现新版本】", "[Update available] ") : "") + updateStatus, style);
            GUILayout.Space(8);
            if (GUILayout.Button(Z("返回顶部", "Back to top"), GUILayout.Width(140))) _scroll = Vector2.zero;
            GUILayout.EndScrollView();
        }

        // ───────────────────────── 日志 / Log ─────────────────────────

        private static bool _logShowAll;
        private static string _logFilter = "";

        private static void DrawLog()
        {
            _scroll2 = GUILayout.BeginScrollView(_scroll2);
            GUILayout.Label(Z(
                "调试日志（最新在上）：翻译请求/失败、语音识别与翻译、断线重连。完整文件日志见 BepInEx\\LogOutput.log",
                "Debug log (newest first): translation requests/failures, STT and voice translation, reconnect. Full file log: BepInEx\\LogOutput.log"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Z("清空日志", "Clear"), GUILayout.Width(90))) DebugLog.Clear();
            if (GUILayout.Button(Z("刷新", "Refresh"), GUILayout.Width(70))) { }
            _logShowAll = GUILayout.Toggle(_logShowAll, Z("显示全部(400条)", "Show all (400)"), GUILayout.Width(150));
            GUILayout.Label(Z("筛选:", "Filter:"), GUILayout.Width(50));
            _logFilter = GUILayout.TextField(_logFilter ?? "", GUILayout.Width(120));
            GUILayout.Label(Z("共 ", "Total ") + DebugLog.Count + Z(" 条", ""), GUILayout.Width(90));
            GUILayout.EndHorizontal();
            var lines = DebugLog.Snapshot();
            int shown = 0;
            int maxShown = _logShowAll ? 400 : 120;
            string filter = (_logFilter ?? "").Trim();
            for (int i = lines.Count - 1; i >= 0 && shown < maxShown; i--)
            {
                string l = lines[i];
                if (filter.Length > 0 && l.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                GUILayout.Label(l);
                shown++;
            }
            if (lines.Count == 0) GUILayout.Label(Z("（暂无日志）", "(no logs)"));
            GUILayout.EndScrollView();
        }
    }
}
