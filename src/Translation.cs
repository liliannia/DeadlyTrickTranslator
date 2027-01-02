using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Server.Game;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>可选的翻译语言。</summary>
    public sealed class TranslateLang
    {
        public string Code;
        public string ShortName;   // 快捷按钮单字简称
        public string Name;        // F9 中显示的完整名称
        public string English;     // 给 LLM 的英文名
        public string DeeplCode;
        public string BingCode;
        public bool Quick;         // 是否出现在聊天框快捷按钮
        public bool GoogleSupported;
        public bool BingSupported;
        public bool DeepLSupported;

        public TranslateLang(string code, string shortName, string name, string english, string deepl, string bing, bool quick, bool google, bool bingSup, bool deeplSup)
        {
            Code = code; ShortName = shortName; Name = name; English = english;
            DeeplCode = deepl; BingCode = bing; Quick = quick;
            GoogleSupported = google; BingSupported = bingSup; DeepLSupported = deeplSup;
        }
    }

    /// <summary>
    /// 翻译模块：
    /// 1) 发送时把内容翻译为玩家所选语言，并分块突破游戏原生 100 字符上限；
    /// 2) 收到非母语消息时自动译为母语（默认简体中文），保留原文并追加译文；
    /// 3) 支持 DeepL Free/Pro、免费 Google / Bing、LLM 翻译；
    /// 4) 调用 STT 识别并区分玩家语音消息，翻译为母语；可选同时识别自己的语音并译为发送目标语言；
    /// 5) 使用词库（aliases.json）保证游戏专有名词翻译准确：非 LLM 引擎自动把中文名词替换为词典英文再翻译，译文再还原标准名；LLM 则注入词典提示词。
    /// </summary>
    internal static class Translation
    {
        private const bool G = true, B = true, D = true;

        public static readonly TranslateLang[] Languages =
        {
            // ── 聊天框快捷按钮保留的语种（简称仅一个汉字） ──
            new TranslateLang("zh-CN", "简", "简体中文", "Simplified Chinese", "ZH", "zh-Hans", true, G, B, D),
            new TranslateLang("zh-TW", "繁", "繁体中文", "Traditional Chinese", "ZH-HANT", "zh-Hant", true, G, B, D),
            new TranslateLang("en",    "英", "英语", "English", "EN", "en", true, G, B, D),
            new TranslateLang("ja",    "日", "日语", "Japanese", "JA", "ja", true, G, B, D),
            new TranslateLang("ko",    "韩", "韩语", "Korean", "KO", "ko", true, G, B, D),
            new TranslateLang("es",    "西", "西班牙语", "Spanish", "ES", "es", true, G, B, D),
            new TranslateLang("de",    "德", "德语", "German", "DE", "de", true, G, B, D),
            new TranslateLang("fr",    "法", "法语", "French", "FR", "fr", true, G, B, D),
            new TranslateLang("ru",    "俄", "俄语", "Russian", "RU", "ru", true, G, B, D),
            new TranslateLang("eo",    "世", "世界语", "Esperanto", "", "", true, G, false, false),
            new TranslateLang("it",    "意", "意大利语", "Italian", "IT", "it", true, G, B, D),
            new TranslateLang("ar",    "阿", "阿拉伯语", "Arabic", "AR", "ar", true, G, B, D),
            new TranslateLang("id",    "印", "印尼语", "Indonesian", "ID", "id", true, G, B, D),

            // ── 其他语种：不在快捷按钮里，仅可在 F9 中配置为自定义语言（配置后快捷按钮显示“自”） ──
            new TranslateLang("pt",    "", "葡萄牙语", "Portuguese", "PT", "pt", false, G, B, D),
            new TranslateLang("vi",    "", "越南语", "Vietnamese", "VI", "vi", false, G, B, D),
            new TranslateLang("th",    "", "泰语", "Thai", "TH", "th", false, G, B, D),
            new TranslateLang("tr",    "", "土耳其语", "Turkish", "TR", "tr", false, G, B, D),
            new TranslateLang("nl",    "", "荷兰语", "Dutch", "NL", "nl", false, G, B, D),
            new TranslateLang("pl",    "", "波兰语", "Polish", "PL", "pl", false, G, B, D),
            new TranslateLang("uk",    "", "乌克兰语", "Ukrainian", "UK", "uk", false, G, B, D),
            new TranslateLang("cs",    "", "捷克语", "Czech", "CS", "cs", false, G, B, D),
            new TranslateLang("sv",    "", "瑞典语", "Swedish", "SV", "sv", false, G, B, D),
            new TranslateLang("el",    "", "希腊语", "Greek", "EL", "el", false, G, B, D),
            new TranslateLang("he",    "", "希伯来语", "Hebrew", "HE", "he", false, G, B, D),
            new TranslateLang("ro",    "", "罗马尼亚语", "Romanian", "RO", "ro", false, G, B, D),
            new TranslateLang("hu",    "", "匈牙利语", "Hungarian", "HU", "hu", false, G, B, D),
            new TranslateLang("bg",    "", "保加利亚语", "Bulgarian", "BG", "bg", false, G, B, D),
            new TranslateLang("da",    "", "丹麦语", "Danish", "DA", "da", false, G, B, D),
            new TranslateLang("fi",    "", "芬兰语", "Finnish", "FI", "fi", false, G, B, D),
            new TranslateLang("no",    "", "挪威语", "Norwegian", "NB", "nb", false, G, B, D),
            new TranslateLang("sk",    "", "斯洛伐克语", "Slovak", "SK", "sk", false, G, B, D),
            new TranslateLang("sl",    "", "斯洛文尼亚语", "Slovenian", "SL", "sl", false, G, B, D),
            new TranslateLang("et",    "", "爱沙尼亚语", "Estonian", "ET", "et", false, G, B, D),
            new TranslateLang("lv",    "", "拉脱维亚语", "Latvian", "LV", "lv", false, G, B, D),
            new TranslateLang("lt",    "", "立陶宛语", "Lithuanian", "LT", "lt", false, G, B, D),
            new TranslateLang("hi",    "", "印地语", "Hindi", "", "hi", false, G, B, false),
            new TranslateLang("fa",    "", "波斯语", "Persian", "", "fa", false, G, B, false),
            new TranslateLang("ms",    "", "马来语", "Malay", "", "ms", false, G, B, false),
            new TranslateLang("bn",    "", "孟加拉语", "Bengali", "", "bn", false, G, B, false),
            new TranslateLang("ca",    "", "加泰罗尼亚语", "Catalan", "", "ca", false, G, B, false),
            new TranslateLang("sr",    "", "塞尔维亚语", "Serbian", "", "sr", false, G, B, false),
            new TranslateLang("hr",    "", "克罗地亚语", "Croatian", "", "hr", false, G, B, false),
            new TranslateLang("sw",    "", "斯瓦希里语", "Swahili", "", "sw", false, G, B, false),
            new TranslateLang("af",    "", "南非语", "Afrikaans", "", "af", false, G, B, false),
            new TranslateLang("tl",    "", "菲律宾语", "Filipino", "", "fil", false, G, B, false),
        };

        public static readonly string[] Providers = { "google", "bing", "deepl", "llm" };
        public static readonly string[] ProviderNames = { "Google（免费）", "Bing（免费）", "DeepL（自动识别 Free/Pro）", "LLM 模型" };

        private static readonly HttpClient Http = CreateHttp();
        private static HttpClient CreateHttp()
        {
            try { var c = new HttpClient(); c.Timeout = TimeSpan.FromSeconds(20); return c; }
            catch { return null; }
        }

        private sealed class CacheEntry { public string k; public string v; }

        private static readonly ConcurrentDictionary<string, string> Cache = new ConcurrentDictionary<string, string>();
        private static readonly ConcurrentQueue<string> CacheOrder = new ConcurrentQueue<string>();
        private const int CacheMaxEntries = 4000;
        private static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();

        // 磁盘持久化：快照 translation_cache.json + 追加日志 translation_cache.journal。
        // - 平时只把新增条目追加到 journal（每批 ≤50 条 / 15 秒防抖），不在每次翻译时重写全量文件；
        // - journal 达到 256KB 或 1000 条时压缩重写快照并清空 journal（写放大被均摊，文件大小有界）；
        // - 启动时载入快照并回放 journal 到内存；退出时 flush 未写 journal。
        private static readonly object CacheIoLock = new object();
        private static readonly List<string> PendingJournalLines = new List<string>();
        private static long _journalBytes;
        private static int _journalLines;
        private static float _pendingSince = -1f;
        private static volatile float _nowCache;
        private const long JournalCompactBytes = 256 * 1024;
        private const int JournalCompactLines = 1000;
        private const int JournalBatchFlushCount = 50;
        private const float JournalFlushIntervalSec = 15f;

        private static string CacheDirPath
        {
            get
            {
                try { return LocalModels.AppDir; }
                catch { return "."; }
            }
        }
        private static string CacheFilePath => Path.Combine(CacheDirPath, "translation_cache.json");
        private static string JournalPath => Path.Combine(CacheDirPath, "translation_cache.journal");

        /// <summary>启动时载入：快照 + 追加日志回放，重启游戏后仍命中缓存。</summary>
        public static void LoadCache()
        {
            try
            {
                lock (CacheIoLock)
                {
                    if (File.Exists(CacheFilePath))
                    {
                        try
                        {
                            var dict = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(CacheFilePath, Encoding.UTF8));
                            if (dict != null)
                            {
                                foreach (var kv in dict)
                                {
                                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                                    if (Cache.TryAdd(kv.Key, kv.Value)) CacheOrder.Enqueue(kv.Key);
                                }
                            }
                        }
                        catch (Exception e) { Plugin.LogOnce("trans.cache.loadsnapshot", e); }
                    }
                    if (File.Exists(JournalPath))
                    {
                        try
                        {
                            string[] lines = File.ReadAllLines(JournalPath, Encoding.UTF8);
                            foreach (var line in lines)
                            {
                                if (string.IsNullOrWhiteSpace(line)) continue;
                                try
                                {
                                    var e = Newtonsoft.Json.JsonConvert.DeserializeObject<CacheEntry>(line);
                                    if (e == null || string.IsNullOrEmpty(e.k) || e.v == null) continue;
                                    bool existed = Cache.ContainsKey(e.k);
                                    Cache[e.k] = e.v;
                                    if (!existed) CacheOrder.Enqueue(e.k);
                                }
                                catch { }
                            }
                            _journalBytes = new FileInfo(JournalPath).Length;
                            _journalLines = lines.Length;
                        }
                        catch (Exception e) { Plugin.LogOnce("trans.cache.loadjournal", e); }
                    }
                    TrimCache();
                    if (Cache.Count > 0) DebugLog.Add("TRANS", "已加载翻译缓存 " + Cache.Count + " 条（快照+日志）");
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.cache.load", e); }
        }

        private static void CacheStore(string key, string value)
        {
            if (string.IsNullOrEmpty(key) || value == null) return;
            lock (CacheIoLock)
            {
                bool existed = Cache.ContainsKey(key);
                Cache[key] = value;
                if (!existed) CacheOrder.Enqueue(key);
                TrimCache();
                PendingJournalLines.Add(Newtonsoft.Json.JsonConvert.SerializeObject(new CacheEntry { k = key, v = value }));
                if (_pendingSince < 0f) _pendingSince = _nowCache;
            }
        }

        private static void TrimCache()
        {
            try
            {
                while (Cache.Count > CacheMaxEntries)
                {
                    string old;
                    if (!CacheOrder.TryDequeue(out old)) break;
                    string removed;
                    Cache.TryRemove(old, out removed);
                }
            }
            catch { }
        }

        private static void FlushJournalLocked(bool forceCompactCheck)
        {
            if (PendingJournalLines.Count == 0)
            {
                if (forceCompactCheck && (_journalBytes >= JournalCompactBytes || _journalLines >= JournalCompactLines)) CompactCacheLocked();
                return;
            }
            try
            {
                string dir = CacheDirPath;
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                foreach (var l in PendingJournalLines) sb.Append(l).Append('\n');
                byte[] bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
                using (var fs = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                _journalBytes += bytes.Length;
                _journalLines += PendingJournalLines.Count;
                PendingJournalLines.Clear();
                _pendingSince = -1f;
                if (_journalBytes >= JournalCompactBytes || _journalLines >= JournalCompactLines) CompactCacheLocked();
            }
            catch (Exception e) { Plugin.LogOnce("trans.cache.journal", e); }
        }

        private static void CompactCacheLocked()
        {
            try
            {
                string dir = CacheDirPath;
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var dict = new Dictionary<string, string>();
                foreach (var kv in Cache) dict[kv.Key] = kv.Value;
                string tmp = CacheFilePath + ".tmp";
                File.WriteAllText(tmp, Newtonsoft.Json.JsonConvert.SerializeObject(dict), new UTF8Encoding(false));
                if (File.Exists(CacheFilePath)) File.Delete(CacheFilePath);
                File.Move(tmp, CacheFilePath);
                if (File.Exists(JournalPath)) File.Delete(JournalPath);
                _journalBytes = 0;
                _journalLines = 0;
                DebugLog.Add("TRANS", "翻译缓存已压缩写盘（" + Cache.Count + " 条）");
            }
            catch (Exception e) { Plugin.LogOnce("trans.cache.compact", e); }
        }

        /// <summary>退出/手动保存：只 flush 未写入 journal 的增量条目（必要时触发压缩）。</summary>
        public static void SaveCache()
        {
            try { lock (CacheIoLock) { FlushJournalLocked(true); } }
            catch (Exception e) { Plugin.LogOnce("trans.cache.save", e); }
        }

        private static void FlushJournalIfDue()
        {
            try
            {
                int pending;
                lock (CacheIoLock) pending = PendingJournalLines.Count;
                if (pending == 0)
                {
                    _pendingSince = -1f;
                    return;
                }
                float now = _nowCache;
                if (_pendingSince < 0f) _pendingSince = now;
                if (pending < JournalBatchFlushCount && now - _pendingSince < JournalFlushIntervalSec) return;
                lock (CacheIoLock) { FlushJournalLocked(false); }
            }
            catch (Exception e) { Plugin.LogOnce("trans.cache.flush", e); }
        }

        // ── 发送队列（玩家所选语言翻译；支持普通聊天与设备/电脑聊天） ──
        private sealed class OutJob { public string Text; public string Target; public Protocol.EChatType ChatType = Protocol.EChatType.NormalChat; public int DeviceId; }
        private struct OutChunk { public string Text; public Protocol.EChatType ChatType; public int DeviceId; }
        private static readonly ConcurrentQueue<OutJob> PendingOut = new ConcurrentQueue<OutJob>();
        private static readonly Queue<OutChunk> ChunkQueue = new Queue<OutChunk>();
        private static float _nextChunkAt;
        private static volatile bool _translatingOut;
        public static bool SendingChunk;   // 供 Prefix 放行分块发送

        // ── 入站队列（译文缓存 + 待追加译文；支持普通聊天与设备/电脑聊天） ──
        private sealed class InJob
        {
            public int Pid;
            public string Name;
            public string Text;
            public bool IsDead;
            public string Target;
            public bool IsDevice;
            public UI_ChatDevicePopup DeviceUi;
            public int DeviceId;
            public int DeviceTime;
        }
        private static readonly ConcurrentQueue<InJob> PendingIn = new ConcurrentQueue<InJob>();
        /// <summary>正在向设备聊天 UI 注入译文行时的重入保护。</summary>
        public static volatile bool AddingDeviceTranslation;

        // ── 语音翻译队列（FIFO 串行翻译/显示，保证多人同时说话时译文顺序与说话顺序一致） ──
        private sealed class VoiceJob
        {
            public bool IsOwn;
            public int Pid;
            public string Speaker;
            public string Text;
            public string Target;
        }
        private static readonly ConcurrentQueue<VoiceJob> PendingVoice = new ConcurrentQueue<VoiceJob>();
        private static readonly ConcurrentQueue<VoiceJob> PendingOwnVoice = new ConcurrentQueue<VoiceJob>();
        private static volatile bool _voiceTranslating;
        private static volatile bool _ownVoiceTranslating;

        private static float _nextCleanAt;

        // ── 最近对话上下文（供语音 STT 文本的 LLM 上下文校准使用） ──
        private static readonly List<string> RecentContext = new List<string>();
        private static readonly object ContextLock = new object();
        private const int RecentContextMax = 8;

        private static void PushContext(string who, string text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                string line = (who ?? "?") + ": " + text.Trim();
                if (line.Length > 200) line = line.Substring(0, 200) + "…";
                lock (ContextLock)
                {
                    RecentContext.Add(line);
                    while (RecentContext.Count > RecentContextMax) RecentContext.RemoveAt(0);
                }
            }
            catch { }
        }

        private static string GetContextText()
        {
            return GetContextText(RecentContextMax);
        }

        private static string GetContextText(int maxLines)
        {
            try
            {
                lock (ContextLock)
                {
                    if (RecentContext.Count == 0) return "";
                    int take = Math.Max(1, Math.Min(maxLines, RecentContext.Count));
                    return string.Join("\n", RecentContext.Skip(RecentContext.Count - take).ToArray());
                }
            }
            catch { return ""; }
        }

        public static TranslateConfig Cfg
        {
            get
            {
                try { return Plugin.Store != null && Plugin.Store.Config != null ? Plugin.Store.Config.Translate : null; }
                catch { return null; }
            }
        }

        // ───────────────────────── 语言与引擎支持 ─────────────────────────

        public static TranslateLang FindLang(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            code = code.Trim();
            foreach (var l in Languages) if (string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) return l;
            return null;
        }

        /// <summary>兼容：把旧/短代码（如 "zh"、"EN"）规整为完整代码。</summary>
        public static string NormalizeLang(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "";
            code = code.Trim();
            if (string.Equals(code, "zh", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "zh-Hans", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (string.Equals(code, "zh-Hant", StringComparison.OrdinalIgnoreCase)) return "zh-TW";
            var l = FindLang(code);
            return l != null ? l.Code : code;
        }

        public static string LangName(string code)
        {
            var l = FindLang(NormalizeLang(code));
            return l != null ? l.Name : code;
        }

        public static bool IsLlmMode(TranslateConfig cfg)
        {
            if (cfg == null) return false;
            if (cfg.UseLlm) return true;
            return string.Equals((cfg.Provider ?? "").Trim(), "llm", StringComparison.OrdinalIgnoreCase);
        }

        public static string NormalizedProvider(TranslateConfig cfg)
        {
            if (cfg == null) return "google";
            if (IsLlmMode(cfg)) return "llm";
            string p = (cfg.Provider ?? "google").Trim().ToLowerInvariant();
            if (p == "deepl-free" || p == "deepl-pro") return "deepl";
            if (p == "deepl" || p == "bing" || p == "google") return p;
            return "google";
        }

        /// <summary>除 LLM 外，只允许服务商实际支持的语言选项。</summary>
        public static bool Supports(TranslateLang lang, TranslateConfig cfg)
        {
            if (lang == null) return false;
            string p = NormalizedProvider(cfg);
            if (p == "llm") return true;
            if (p == "google") return lang.GoogleSupported;
            if (p == "bing") return lang.BingSupported;
            if (p == "deepl" || p == "deepl-free" || p == "deepl-pro") return lang.DeepLSupported;
            return true;
        }

        public static List<TranslateLang> QuickLanguages(TranslateConfig cfg)
        {
            var list = new List<TranslateLang>();
            foreach (var l in Languages) if (l.Quick && Supports(l, cfg)) list.Add(l);
            return list;
        }

        public static List<TranslateLang> AllSupportedLanguages(TranslateConfig cfg)
        {
            var list = new List<TranslateLang>();
            foreach (var l in Languages) if (Supports(l, cfg)) list.Add(l);
            return list;
        }

        public static List<TranslateLang> CustomCandidates(TranslateConfig cfg)
        {
            var list = new List<TranslateLang>();
            foreach (var l in Languages) if (!l.Quick && Supports(l, cfg)) list.Add(l);
            return list;
        }

        /// <summary>当前实际发送目标语言（自定义语言优先）。</summary>
        public static string EffectiveTarget(TranslateConfig cfg)
        {
            if (cfg == null) return "en";
            if (!string.IsNullOrWhiteSpace(cfg.CustomLanguage)) return NormalizeLang(cfg.CustomLanguage.Trim());
            return NormalizeLang(cfg.TargetLanguage);
        }

        public static string NativeLang(TranslateConfig cfg)
        {
            if (cfg == null) return "zh-CN";
            string n = NormalizeLang(cfg.NativeLanguage);
            return string.IsNullOrEmpty(n) ? "zh-CN" : n;
        }

        // ───────────────────────── 钩子入口 ─────────────────────────

        /// <summary>出站聊天拦截：玩家按下发送时由 Prefix 调用。返回 true 表示已接管（跳过原生发送）。</summary>
        public static bool OnPlayerSend(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            if (ChatSecurity.BlockOutgoingMessage(message)) return true;
            string expanded = ChatEnhance.ExpandEmoji(message);
            bool emojiChanged = !string.Equals(expanded, message, StringComparison.Ordinal);
            message = expanded;
            bool tooLong = message.Length > 100;
            var cfg = Cfg;
            bool enabled = cfg != null && cfg.Enabled;
            if (enabled && cfg.SendOriginal)
            {
                if (tooLong || emojiChanged) { EnqueueChunks(message); return true; }
                return false;
            }
            string target = enabled && cfg.TranslateOutgoing ? EffectiveTarget(cfg) : "";
            if (!string.IsNullOrEmpty(target))
            {
                bool alreadyChinese = target == "zh-CN" && IsChinese(message);
                if (!alreadyChinese && HasTranslatableText(message))
                {
                    PendingOut.Enqueue(new OutJob { Text = message, Target = target });
                    return true;
                }
            }
            if (tooLong)
            {
                EnqueueChunks(message);
                return true;
            }
            if (emojiChanged)
            {
                EnqueueChunks(message);
                return true;
            }
            return false;
        }

        /// <summary>设备/电脑聊天出站拦截：配置与普通聊天框完全一致（翻译开关/发送翻译/原文直发/目标语言/自定义语言/分块）。</summary>
        public static bool OnDevicePlayerSend(int deviceId, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            if (ChatSecurity.BlockOutgoingMessage(message)) return true;
            string expanded = ChatEnhance.ExpandEmoji(message);
            bool emojiChanged = !string.Equals(expanded, message, StringComparison.Ordinal);
            message = expanded;
            bool tooLong = message.Length > 100;
            var cfg = Cfg;
            bool enabled = cfg != null && cfg.Enabled;
            if (enabled && cfg.SendOriginal)
            {
                if (tooLong || emojiChanged) { EnqueueChunks(message, Protocol.EChatType.DeviceChat, deviceId); return true; }
                return false;
            }
            string target = enabled && cfg.TranslateOutgoing ? EffectiveTarget(cfg) : "";
            if (!string.IsNullOrEmpty(target))
            {
                bool alreadyChinese = target == "zh-CN" && IsChinese(message);
                if (!alreadyChinese && HasTranslatableText(message))
                {
                    PendingOut.Enqueue(new OutJob { Text = message, Target = target, ChatType = Protocol.EChatType.DeviceChat, DeviceId = deviceId });
                    return true;
                }
            }
            if (tooLong)
            {
                EnqueueChunks(message, Protocol.EChatType.DeviceChat, deviceId);
                return true;
            }
            if (emojiChanged)
            {
                EnqueueChunks(message, Protocol.EChatType.DeviceChat, deviceId);
                return true;
            }
            return false;
        }

        /// <summary>设备/电脑聊天显示后调用：非母语则异步翻译成母语并追加译文行（配置与聊天框一致）。</summary>
        public static void OnDeviceChatDisplayed(UI_ChatDevicePopup ui, int deviceId, int time, string message)
        {
            try
            {
                if (AddingDeviceTranslation) return;
                var cfg = Cfg;
                if (cfg == null || !cfg.Enabled || !cfg.TranslateIncoming) return;
                if (ui == null || string.IsNullOrWhiteSpace(message)) return;
                string translateText = ChatEnhance.StripImageTokens(message);
                if (string.IsNullOrWhiteSpace(translateText)) return;
                if (IsUrlOrCode(translateText)) return;
                if (!HasTranslatableText(translateText)) return;
                string target = NativeLang(cfg);
                if (IsNativeText(translateText, target)) return;
                PendingIn.Enqueue(new InJob { IsDevice = true, DeviceUi = ui, DeviceId = deviceId, DeviceTime = time, Text = translateText, Target = target });
            }
            catch { }
        }

        /// <summary>入站聊天显示后调用：非母语则异步翻译成母语，保留原文并追加译文。</summary>
        public static void OnChatDisplayed(int pid, string name, string message, bool isDead)
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null || !cfg.Enabled) return;
                if (!cfg.TranslateIncoming) return;
                if (string.IsNullOrWhiteSpace(message)) return;
                // 图片 token 不参与翻译（只翻译其中的文字部分）
                string translateText = ChatEnhance.StripImageTokens(message);
                if (string.IsNullOrWhiteSpace(translateText)) return;
                PushContext(name, translateText);
                if (FieldChatTranslation.IsFieldState()) return; // Survive/Detective 野外聊天气泡由 FieldChatTranslation 专用处理
                string target = NativeLang(cfg);
                if (IsNativeText(translateText, target)) return;
                if (IsUrlOrCode(translateText)) return;
                if (!HasTranslatableText(translateText)) return;
                PendingIn.Enqueue(new InJob { Pid = pid, Name = name, Text = translateText, IsDead = isDead, Target = target });
            }
            catch { }
        }

        /// <summary>黑/黑幕队伍内通信（SecretChat/Radio）出站拦截：配置与聊天框一致。</summary>
        public static bool OnRadioPlayerSend(string message)
        {
            _radioOutOrig = null;
            _radioOutTrans = null;
            _radioOutSentRaw = null;
            if (string.IsNullOrWhiteSpace(message)) return false;
            if (ChatSecurity.BlockOutgoingMessage(message)) return true;
            string expanded = ChatEnhance.ExpandEmoji(message);
            bool emojiChanged = !string.Equals(expanded, message, StringComparison.Ordinal);
            message = expanded;
            bool tooLong = message.Length > 100;
            var cfg = Cfg;
            bool enabled = cfg != null && cfg.Enabled;
            if (enabled && cfg.SendOriginal)
            {
                if (tooLong || emojiChanged) { EnqueueChunks(message, Protocol.EChatType.SecretChat, 0); _radioOutSentRaw = message; return true; }
                _radioOutSentRaw = message;
                return false;
            }
            string target = enabled && cfg.TranslateOutgoing ? EffectiveTarget(cfg) : "";
            if (!string.IsNullOrEmpty(target))
            {
                bool alreadyChinese = target == "zh-CN" && IsChinese(message);
                if (!alreadyChinese && HasTranslatableText(message))
                {
                    PendingOut.Enqueue(new OutJob { Text = message, Target = target, ChatType = Protocol.EChatType.SecretChat, DeviceId = 0 });
                    return true;
                }
            }
            _radioOutSentRaw = message;
            if (tooLong)
            {
                EnqueueChunks(message, Protocol.EChatType.SecretChat, 0);
                return true;
            }
            if (emojiChanged)
            {
                EnqueueChunks(message, Protocol.EChatType.SecretChat, 0);
                return true;
            }
            return false;
        }

        private static string _lastRadioSeenText;
        private static int _lastRadioSeenFrom;
        private static string _lastRadioBubbleLogged;
        // 当前 Radio 原文 -> 原文+译文 合并显示文本（供 Bubble.Show Prefix 替换显示，不修改 RadioLatest 本身）
        private static volatile string _radioOrig;
        private static volatile string _radioCombined;
        // 己方发送 Radio 的原文与译文（发送后服务器回显的是译文，气泡里合并显示为 原文+【译文】译文）
        private static volatile string _radioOutOrig;
        private static volatile string _radioOutTrans;
        private static volatile string _radioOutSentRaw;
        private static volatile string _radioEchoText;

        private static void LogRadioBubbleOnce(string kind, string display)
        {
            try
            {
                if (string.IsNullOrEmpty(display) || display == _lastRadioBubbleLogged) return;
                _lastRadioBubbleLogged = display;
                DebugLog.Add("TRANS", "Radio 气泡显示(" + kind + ")：「" + display.Replace("\n", " / ") + "」");
            }
            catch { }
        }

        /// <summary>气泡显示前调用：如果该消息已有译文，返回“原文\n【译文】译文”合并文本。</summary>
        public static bool TryGetRadioDisplay(string original, out string display)
        {
            display = null;
            try
            {
                if (string.IsNullOrEmpty(original)) return false;
                // 己方发送回声（不以 IsRadioLatestMine 判断，单机切换角色时它与接收冲突）
                string echo = _radioEchoText;
                if (echo != null && string.Equals(echo, original, StringComparison.Ordinal))
                {
                    string oo = _radioOutOrig;
                    string ot = _radioOutTrans;
                    if (!string.IsNullOrEmpty(oo) && !string.IsNullOrEmpty(ot))
                    {
                        display = oo + "\n" + (UiIsChinese() ? "【译文】" : "[Translation] ") + ot;
                        LogRadioBubbleOnce("sent", display);
                        return true;
                    }
                    return false;
                }
                string orig = _radioOrig;
                string comb = _radioCombined;
                if (comb == null || orig == null || !string.Equals(orig, original, StringComparison.Ordinal)) return false;
                display = comb;
                LogRadioBubbleOnce("recv", display);
                return true;
            }
            catch { return false; }
        }

        /// <summary>队伍内通信消息处理完成后由钩子调用：对非母语的他人 Radio 消息翻译并替换气泡显示。</summary>
        public static void OnRadioMessagesProcessed()
        {
            try
            {
                var vm = Managers.Voice;
                if (vm == null) return;
                string text = vm.RadioLatest;
                int from = vm.RadioLatestFrom;
                bool mine = vm.IsRadioLatestMine;
                if (string.IsNullOrEmpty(text)) { _lastRadioSeenText = null; _lastRadioSeenFrom = 0; _radioOrig = null; _radioCombined = null; _radioEchoText = null; return; }
                if (text == _lastRadioSeenText && from == _lastRadioSeenFrom) return;
                _lastRadioSeenText = text;
                _lastRadioSeenFrom = from;
                // 判断是否是己方刚发出的回声（单机切换角色时 IsRadioLatestMine 不可靠，以实际发送过的文本判断）
                string ot = _radioOutTrans;
                string raw = _radioOutSentRaw;
                bool ownEcho = (ot != null && !string.IsNullOrEmpty(ot) && (string.Equals(text, ot, StringComparison.Ordinal) || ot.IndexOf(text, StringComparison.Ordinal) >= 0))
                    || (raw != null && !string.IsNullOrEmpty(raw) && (string.Equals(text, raw, StringComparison.Ordinal) || raw.IndexOf(text, StringComparison.Ordinal) >= 0));
                if (ownEcho)
                {
                    _radioEchoText = text;
                    _radioOrig = null;
                    _radioCombined = null;
                    DebugLog.Add("TRANS", "Radio 己方回声(from=" + from + ", mine=" + (mine ? "1" : "0") + ")：「" + text + "」");
                    return;
                }
                _radioEchoText = null;
                _radioOrig = text;
                _radioCombined = null;
                DebugLog.Add("TRANS", "Radio 收到消息(mine=" + (mine ? "1" : "0") + ", from=" + from + ")：「" + text + "」");
                var cfg = Cfg;
                if (cfg == null || !cfg.Enabled || !cfg.TranslateIncoming) return;
                if (IsUrlOrCode(text)) return;
                if (!HasTranslatableText(text)) return;
                string target = NativeLang(cfg);
                if (IsNativeText(text, target)) return;
                string key = "radi|" + CacheKey(cfg, target, text);
                string hit;
                if (Cache.TryGetValue(key, out hit)) { PrepareRadioTranslation(text, hit); return; }
                var captured = cfg;
                Task.Run(async () =>
                {
                    try
                    {
                        string result = await TranslateText(text, target, captured, false).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(result)) { DebugLog.Add("TRANS", "Radio 翻译失败（无返回）"); return; }
                        CacheStore(key, result);
                        MainThread.Enqueue(() => PrepareRadioTranslation(text, result));
                    }
                    catch (Exception e) { Plugin.LogOnce("trans.radio", e); }
                });
            }
            catch { }
        }

        private static void PrepareRadioTranslation(string original, string translated)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(translated)) return;
                // 只在当前 Radio 仍指向这条原文时设置合并显示文本，避免旧译文贴到新消息
                if (!string.Equals(_radioOrig, original, StringComparison.Ordinal)) return;
                _radioCombined = original + "\n" + (UiIsChinese() ? "【译文】" : "[Translation] ") + translated;
                DebugLog.Add("TRANS", "Radio 译文已准备（原文+" + (UiIsChinese() ? "【译文】" : "[Translation]") + "）：「" + translated + "」");
            }
            catch (Exception e) { Plugin.LogOnce("trans.radioshow", e); }
        }

        private static void ShowDeviceTranslation(UI_ChatDevicePopup ui, int deviceId, int time, string translated)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(translated) || ui == null) return;
                string line = UiIsChinese() ? "【译文】" + translated : "[Translation] " + translated;
                AddingDeviceTranslation = true;
                try
                {
                    var payload = new VoiceManager.DeviceChatPayload { DeviceId = deviceId, Time = time, Message = line };
                    Refl.Call(ui, "AddRow", payload);
                }
                finally { AddingDeviceTranslation = false; }
            }
            catch (Exception e) { Plugin.LogOnce("trans.devshow", e); }
        }

        /// <summary>玩家语音（STT 识别文本）→ 入队按顺序翻译为母语并本地显示，区分说话玩家。不翻译自己的语音。</summary>
        public static void OnVoiceRecognized(int pid, string speaker, string text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                string who = string.IsNullOrWhiteSpace(speaker) ? "未知玩家" : speaker;
                DebugLog.Add("STT", "玩家「" + who + "」语音：「" + text + "」");
                PushContext("语音-" + who, text);
                var cfg = Cfg;
                if (cfg == null || !cfg.TranslateVoiceIncoming) return;
                if (!HasTranslatableText(text)) return;
                string target = NativeLang(cfg);
                if (IsNativeText(text, target)) return;
                PendingVoice.Enqueue(new VoiceJob { IsOwn = false, Pid = pid, Speaker = who, Text = text, Target = target });
            }
            catch { }
        }

        /// <summary>
        /// 自己的语音（STT 识别文本）→ 入队（保证顺序）：
        /// 1) 必须先用 LLM 结合词典 + 最近对话上下文校准 STT 识别错误（同音字/错字/断句）；
        /// 2) 再用当前选择的翻译方式（Google/Bing/DeepL/LLM）翻译为发送目标语言；
        /// 3) 自动发送到游戏聊天（分块突破 100 字上限），而不是只在本机显示。
        /// </summary>
        public static void OnOwnVoiceRecognized(string text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                DebugLog.Add("STT", "本机语音：「" + text + "」");
                PushContext("我(语音)", text);
                var cfg = Cfg;
                // 未开启翻译 / 关闭发送翻译 / 勾选原文直发 → 不做语音识别后的翻译或发送
                if (cfg == null || !cfg.TranslateOwnVoice || !cfg.Enabled || !cfg.TranslateOutgoing || cfg.SendOriginal) return;
                if (!HasTranslatableText(text)) return;
                PendingOwnVoice.Enqueue(new VoiceJob { IsOwn = true, Text = text, Target = EffectiveTarget(cfg) });
            }
            catch { }
        }

        private static void DispatchVoiceJob(TranslateConfig cfg)
        {
            if (cfg == null) return;
            var captured = cfg;
            // 自己语音单独队列优先处理，不被其他玩家语音翻译堵住；自己的多条仍串行保序
            if (!_ownVoiceTranslating)
            {
                VoiceJob ownJob;
                if (PendingOwnVoice.TryDequeue(out ownJob))
                {
                    _ownVoiceTranslating = true;
                    Task.Run(async () =>
                    {
                        try { await ProcessOwnVoiceJob(ownJob, captured).ConfigureAwait(false); }
                        catch (Exception e) { Plugin.LogOnce("trans.ownvoicejob", e); }
                        finally { _ownVoiceTranslating = false; }
                    });
                }
            }
            if (_voiceTranslating) return;
            VoiceJob job;
            if (!PendingVoice.TryDequeue(out job)) return;
            if (job.IsOwn)
            {
                // 兼容旧入口：自己的任务若混入通用队列，也按自己的流程处理
                _voiceTranslating = true;
                Task.Run(async () =>
                {
                    try { await ProcessOwnVoiceJob(job, captured).ConfigureAwait(false); }
                    catch (Exception e) { Plugin.LogOnce("trans.voicejob", e); }
                    finally { _voiceTranslating = false; }
                });
                return;
            }
            _voiceTranslating = true;
            Task.Run(async () =>
            {
                try { await ProcessRemoteVoiceJob(job, captured).ConfigureAwait(false); }
                catch (Exception e) { Plugin.LogOnce("trans.voicejob", e); }
                finally { _voiceTranslating = false; }
            });
        }

        private static async Task ProcessRemoteVoiceJob(VoiceJob job, TranslateConfig cfg)
        {
            string key = "vinv|" + CacheKey(cfg, job.Target, job.Text);
            string hit;
            string result;
            if (Cache.TryGetValue(key, out hit)) result = hit;
            else
            {
                bool voiceEnhance = !(cfg.FastMode || cfg.UseDeveloperSponsoredKeys);
                result = await TranslateText(job.Text, job.Target, cfg, voiceEnhance).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(result)) return;
                CacheStore(key, result);
            }
            int pid = job.Pid; string who = job.Speaker; string text = job.Text;
            MainThread.Enqueue(() => ShowVoiceTranslation(pid, who, text, result));
        }

        private static async Task ProcessOwnVoiceJob(VoiceJob job, TranslateConfig cfg)
        {
            string text = job.Text;
            string target = job.Target;
            string calibrated = text;
            var sw = Stopwatch.StartNew();
            string result = null;
            bool skipCalibration = cfg.FastMode || cfg.UseDeveloperSponsoredKeys;

            if (IsLlmMode(cfg))
            {
                if (skipCalibration)
                {
                    // 快速模式/开发者官方 Key 模式：不做纠错校准，直接按所选 LLM 翻译一次（不保证用户配置了 LLM 时也可快速走其他回退）
                    try { result = await LlmTranslate(text, target, FindLang(NormalizeLang(target)), cfg, false).ConfigureAwait(false); }
                    catch (Exception e) { Plugin.LogOnce("trans.ownvoice", e); }
                }
                else
                {
                    // LLM 翻译模式：一次请求完成「STT 纠错 + 翻译」，避免 校准+翻译 两次串行 LLM 调用
                    try { result = await LlmTranslateVoiceCombined(text, target, cfg).ConfigureAwait(false); }
                    catch (Exception e) { Plugin.LogOnce("trans.ownvoice.combined", e); }
                    if (string.IsNullOrWhiteSpace(result))
                    {
                        try { result = await LlmTranslate(text, target, FindLang(NormalizeLang(target)), cfg, true).ConfigureAwait(false); }
                        catch (Exception e) { Plugin.LogOnce("trans.ownvoice", e); }
                    }
                }
            }
            else if (skipCalibration)
            {
                // 快速模式 / 开发者官方 Key 模式：STT 不经过 LLM 校准，直接翻译原始识别文本（避免没有 LLM 时等待/失败）
                try { result = await TranslateText(text, target, cfg, false).ConfigureAwait(false); }
                catch (Exception e) { Plugin.LogOnce("trans.ownvoice", e); }
            }
            else
            {
                // 非 LLM 翻译引擎：校准仅用短超时 LLM 请求（4s），超时/失败直接用原始 STT 文本去翻译，避免长时间等待
                try
                {
                    string cal = await LlmCalibrateVoice(text, cfg).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(cal)) calibrated = cal;
                    else DebugLog.Add("TRANS", "本机语音 LLM 校准未返回（或超时），使用原始识别文本");
                }
                catch (Exception e) { Plugin.LogOnce("trans.ownvoice.cal", e); }
                try { result = await TranslateText(calibrated, target, cfg, false).ConfigureAwait(false); }
                catch (Exception e) { Plugin.LogOnce("trans.ownvoice", e); }
            }

            if (string.IsNullOrWhiteSpace(result))
            {
                DebugLog.Add("TRANS", "本机语音翻译失败，改发校准后的原文");
                result = calibrated;
            }
            var calText = calibrated;
            var outText = result;
            long elapsed = sw.ElapsedMilliseconds;
            MainThread.Enqueue(() =>
            {
                try
                {
                    DebugLog.Add("TRANS", "本机语音耗时 " + elapsed + "ms；校准：「" + text + "」→「" + calText + "」；翻译(" + target + ")：「" + outText + "」→ 自动发送");
                    FieldChatTranslation.RecordOwnOutgoing(outText, text);
                    EnqueueChunks(outText);
                }
                catch (Exception e) { Plugin.LogOnce("trans.ownvoice.send", e); }
            });
        }

        /// <summary>LLM 翻译模式下的一次性语音调用：先用上下文/词典还原 STT 真实意图，再直接输出目标语言译文（只输出译文）。</summary>
        private static async Task<string> LlmTranslateVoiceCombined(string text, string targetCode, TranslateConfig cfg)
        {
            try
            {
                if (Plugin.Store == null) return null;
                var ep = Plugin.Store.FindEndpoint(string.IsNullOrWhiteSpace(cfg.LlmEndpointId) ? null : cfg.LlmEndpointId);
                string target = NormalizeLang(targetCode);
                var lang = FindLang(target);
                string langName = lang != null ? lang.English : target;
                string glossary = Glossary.PromptBlock();
                string sys = "You are a real-time voice-chat translator for the game Deadly Trick. The user's input is raw speech-to-text (STT) output from in-game voice chat. "
                    + "It may contain homophone errors, wrong characters, missing words, broken grammar or missing punctuation. "
                    + "Step 1 (silently): using the recent conversation context and glossary below, infer what the speaker actually intended and fix obvious STT errors. "
                    + "Step 2: translate that intended meaning into " + langName + ". "
                    + "Output ONLY the " + langName + " translation as plain text. Do not output the transcript, do not answer questions, do not explain, do not add quotes or notes, do not output romanization. "
                    + "If the input cannot be understood at all, output nothing.";
                string ctx = GetContextText();
                if (!string.IsNullOrEmpty(ctx))
                    sys += "\n\nRecent conversation context (for understanding only, do not output or translate it):\n" + ctx;
                if (!string.IsNullOrEmpty(glossary)) sys += "\n" + glossary;
                int mt = Math.Max(80, Math.Min(260, text.Length * 4 + 80));
                if (ep != null && ep.MaxTokens > 0) mt = Math.Min(mt, Math.Max(80, ep.MaxTokens));
                string s = await LlmChatAsync(sys, text, mt, cfg, 12).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(s)) return null;
                s = s.Trim().Trim('"', '“', '”', '\'', '「', '」', '『', '』');
                if (string.IsNullOrWhiteSpace(s)) return null;
                // 极短无意义输出视为失败，便于上层回退
                if (s.Length <= 1 && text.Length > 2) return null;
                return s;
            }
            catch (Exception e) { Plugin.LogOnce("trans.llmvoice", e); return null; }
        }

        /// <summary>LLM 语音识别文本校准：结合词典与最近对话上下文纠正 STT 错误，输出校准后的原语言文本（不翻译）。4s 短超时，避免拖慢发送。</summary>
        private static async Task<string> LlmCalibrateVoice(string text, TranslateConfig cfg)
        {
            try
            {
                string sys = "You are a strict speech-to-text (STT) correction engine for the game Deadly Trick. "
                    + "Input is raw STT output from in-game voice chat. It may have homophone errors, wrong characters, missing words, broken grammar or missing punctuation. "
                    + "Using the game glossary and recent conversation context, silently infer the speaker's intended text and output ONLY the corrected text in the SAME language as the input. "
                    + "Do not translate, do not answer questions, do not explain, do not add or invent content, do not add quotes. "
                    + "If the input is already correct, output it unchanged.";
                string ctx = GetContextText(4);
                if (!string.IsNullOrEmpty(ctx))
                    sys += "\n\nRecent conversation context (for understanding only, do not output it):\n" + ctx;
                string glossary = Glossary.PromptBlock();
                if (!string.IsNullOrEmpty(glossary)) sys += "\n" + glossary;
                int mt = Math.Max(48, Math.Min(120, text.Length * 2 + 32));
                string s = await LlmChatAsync(sys, text, mt, cfg, 4, false).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(s)) return null;
                s = s.Trim().Trim('"', '“', '”', '\'', '「', '」', '『', '』');
                if (string.IsNullOrWhiteSpace(s)) return null;
                // 防止模型输出长篇解释/回答：过长或明显不像原文同语言时放弃校准
                if (s.Length > Math.Max(24, text.Length * 3 + 8)) return null;
                return s;
            }
            catch (Exception e) { Plugin.LogOnce("trans.llmcal", e); return null; }
        }

        /// <summary>端点是否已配置可用：BaseUrl 非空且（有 ApiKey 或指向本机）。未配置时直接走本地模型。</summary>
        private static bool EndpointConfigured(LlmEndpoint ep)
        {
            if (ep == null || string.IsNullOrWhiteSpace(ep.BaseUrl)) return false;
            string b = ep.BaseUrl.Trim();
            bool local = b.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0 || b.IndexOf("127.0.0.1", StringComparison.Ordinal) >= 0;
            return local || !string.IsNullOrWhiteSpace(ep.ApiKey);
        }

        /// <summary>
        /// 统一 LLM 调用：优先云端端点（已配置时）；未配置或调用失败/空内容时，若开启本地备用且本地 LLM 可用，则改用本地 GGUF 模型。
        /// </summary>
        private static async Task<string> LlmChatAsync(string sys, string user, int maxTokens, TranslateConfig cfg, int timeoutOverrideSec = 0, bool allowLocalFallback = true)
        {
            if (Plugin.Store == null) return null;
            var ep = Plugin.Store.FindEndpoint(string.IsNullOrWhiteSpace(cfg.LlmEndpointId) ? null : cfg.LlmEndpointId);
            if (Http != null && EndpointConfigured(ep))
            {
                try
                {
                    string baseUrl = ep.BaseUrl.Trim().TrimEnd('/');
                    string model = !string.IsNullOrWhiteSpace(cfg.LlmModel) ? cfg.LlmModel.Trim() : (ep.Model ?? "").Trim();
                    string url = baseUrl + "/chat/completions";
                    var body = new JObject
                    {
                        ["model"] = model,
                        ["temperature"] = 0.1,
                        ["max_tokens"] = Math.Max(64, maxTokens),
                        ["messages"] = new JArray
                        {
                            new JObject { ["role"] = "system", ["content"] = sys ?? "" },
                            new JObject { ["role"] = "user", ["content"] = user ?? "" }
                        }
                    };
                    ApplyNoThinking(body, ep, baseUrl, model);
                    string json = body.ToString(Newtonsoft.Json.Formatting.None);
                    int timeout = Math.Max(5, ep.TimeoutSec > 0 ? ep.TimeoutSec : 20);
                    if (timeoutOverrideSec > 0) timeout = Math.Min(timeout, Math.Max(2, timeoutOverrideSec));
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        if (!string.IsNullOrWhiteSpace(ep.ApiKey)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ep.ApiKey.Trim());
                        req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                        using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
                        using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                        {
                            string rbody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                var jo = JObject.Parse(rbody);
                                var msg = jo.SelectToken("choices[0].message");
                                string s = msg != null && msg["content"] != null && msg["content"].Type != JTokenType.Null ? msg["content"].ToString() : "";
                                if (!string.IsNullOrWhiteSpace(s))
                                    return s.Trim().Trim('"', '“', '”', '\'', '「', '」', '『', '』');
                                string rc = msg != null && msg["reasoning_content"] != null ? msg["reasoning_content"].ToString() : "";
                                DebugLog.Add("LLM", string.IsNullOrWhiteSpace(rc) ? "模型返回空内容" : "模型只返回了思考内容，请在端点配置勾选「关闭思考模式」");
                            }
                            else DebugLog.Add("LLM", "请求失败 HTTP " + (int)resp.StatusCode);
                        }
                    }
                }
                catch (Exception e) { Plugin.LogOnce("trans.llm.call", e); }
            }
            else if (ep == null || string.IsNullOrWhiteSpace(ep.BaseUrl) || string.IsNullOrWhiteSpace(ep.ApiKey))
            {
                // 未配置云端端点：直接尝试本地模型
            }

            var modCfg = Plugin.Store.Config;
            if (allowLocalFallback && modCfg != null && modCfg.LocalFallbackEnabled && LocalModels.LlamaAvailable())
            {
                DebugLog.Add("LLM", "使用本地备用翻译模型: " + (modCfg.LocalLlmModel ?? ""));
                string local = await LocalModels.ChatAsync(sys, user, maxTokens, 0.1f).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(local))
                    return local.Trim().Trim('"', '“', '”', '\'', '「', '」', '『', '』');
            }
            return null;
        }

        // ───────────────────────── 主线程 Tick ─────────────────────────

        public static void Tick()
        {
            Action cb;
            while (MainThread.TryDequeue(out cb)) { try { cb(); } catch { } }

            var cfg = Cfg;
            bool enabled = cfg != null && cfg.Enabled;
            _nowCache = Time.realtimeSinceStartup;
            FlushJournalIfDue();
            // 语音翻译队列（FIFO 串行，保证多人同时说话时译文顺序稳定）
            try { DispatchVoiceJob(cfg); } catch (Exception e) { Plugin.LogOnce("trans.voice.dispatch", e); }

            // 出站待译队列（文本聊天翻译）
            if (enabled && !_translatingOut)
            {
                OutJob job;
                while (PendingOut.TryDequeue(out job))
                {
                    if (string.IsNullOrWhiteSpace(job.Text)) continue;
                    string key = "out|" + CacheKey(cfg, job.Target, job.Text);
                    string cached;
                    if (Cache.TryGetValue(key, out cached))
                    {
                        if (job.ChatType == Protocol.EChatType.SecretChat)
                        {
                            _radioOutOrig = job.Text;
                            _radioOutTrans = cached;
                            DebugLog.Add("TRANS", "Radio 发出译文(缓存命中, 目标 " + job.Target + ")：「" + job.Text + "」→「" + cached + "」");
                        }
                        FieldChatTranslation.RecordOwnOutgoing(cached, job.Text);
                        EnqueueChunks(cached, job.ChatType, job.DeviceId);
                        continue;
                    }
                    _translatingOut = true;
                    var j = job;
                    var captured = cfg;
                    Task.Run(async () =>
                    {
                        try
                        {
                            string result = await TranslateText(j.Text, j.Target, captured).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(result))
                            {
                                CacheStore(key, result);
                                if (j.ChatType == Protocol.EChatType.SecretChat)
                                {
                                    _radioOutOrig = j.Text;
                                    _radioOutTrans = result;
                                    DebugLog.Add("TRANS", "Radio 发出译文(目标 " + j.Target + ")：「" + j.Text + "」→「" + result + "」");
                                }
                                MainThread.Enqueue(() =>
                                {
                                    FieldChatTranslation.RecordOwnOutgoing(result, j.Text);
                                    EnqueueChunks(result, j.ChatType, j.DeviceId);
                                });
                            }
                            else
                            {
                                DebugLog.Add("TRANS", "出站翻译失败，已改发原文（目标 " + j.Target + "）");
                                if (j.ChatType == Protocol.EChatType.SecretChat) { _radioOutOrig = null; _radioOutTrans = null; _radioOutSentRaw = j.Text; }
                                MainThread.Enqueue(() => EnqueueChunks(j.Text, j.ChatType, j.DeviceId));
                            }
                        }
                        catch (Exception e) { Plugin.LogOnce("trans.out", e); }
                        finally { _translatingOut = false; }
                    });
                    break;
                }
            }

            // 入站待译队列（普通聊天 / 设备电脑聊天）
            if (enabled)
            {
                InJob inj;
                while (PendingIn.TryDequeue(out inj))
                {
                    var job = inj;
                    string key = (job.IsDevice ? "dev|" : "in|") + CacheKey(cfg, job.Target, job.Text);
                    string hit;
                    if (Cache.TryGetValue(key, out hit))
                    {
                        if (job.IsDevice) ShowDeviceTranslation(job.DeviceUi, job.DeviceId, job.DeviceTime, hit);
                        else ShowTranslation(job.Pid, job.Name, job.Text, hit, job.IsDead);
                        continue;
                    }
                    var captured = cfg;
                    Task.Run(async () =>
                    {
                        try
                        {
                            string result = await TranslateText(job.Text, job.Target, captured).ConfigureAwait(false);
                            if (string.IsNullOrWhiteSpace(result)) return;
                            CacheStore(key, result);
                            MainThread.Enqueue(() =>
                            {
                                if (job.IsDevice) ShowDeviceTranslation(job.DeviceUi, job.DeviceId, job.DeviceTime, result);
                                else ShowTranslation(job.Pid, job.Name, job.Text, result, job.IsDead);
                            });
                        }
                        catch (Exception e) { Plugin.LogOnce("trans.in", e); }
                    });
                }
            }

            // 分块发送（每块 ≤ 100 字符，间隔 ≥ 0.36s；包括本人语音/设备电脑聊天翻译后自动发送的消息）
            if (ChunkQueue.Count > 0 && Time.realtimeSinceStartup >= _nextChunkAt)
            {
                var chunk = ChunkQueue.Dequeue();
                bool ok = SendRawChunk(chunk);
                _nextChunkAt = Time.realtimeSinceStartup + (ok ? 0.36f : 0.5f);
            }

            if (Time.realtimeSinceStartup >= _nextCleanAt)
            {
                _nextCleanAt = Time.realtimeSinceStartup + 120f;
                lock (CacheIoLock) { TrimCache(); }
            }
        }

        private static string CacheKey(TranslateConfig cfg, string target, string text)
        {
            string mode = NormalizedProvider(cfg);
            if (mode == "llm") mode += "|" + (cfg.LlmEndpointId ?? "") + "|" + (cfg.LlmModel ?? "");
            return mode + "|" + target + "|" + text;
        }

        private static void EnqueueChunks(string translated, Protocol.EChatType chatType = Protocol.EChatType.NormalChat, int deviceId = 0)
        {
            if (string.IsNullOrWhiteSpace(translated)) return;
            foreach (var c in SplitChunks(translated, 100))
                ChunkQueue.Enqueue(new OutChunk { Text = c, ChatType = chatType, DeviceId = deviceId });
            if (Time.realtimeSinceStartup > _nextChunkAt) _nextChunkAt = Time.realtimeSinceStartup;
        }

        public static List<string> SplitChunks(string text, int max)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            int i = 0;
            while (i < text.Length)
            {
                int len = Math.Min(max, text.Length - i);
                if (i + len < text.Length && char.IsHighSurrogate(text[i + len - 1])) len--;
                if (len <= 0) len = 1;
                if (i + len < text.Length)
                {
                    int cut = -1;
                    for (int k = i + len - 1; k >= i + Math.Max(1, len * 3 / 4); k--)
                    {
                        char ch = text[k];
                        if (ch == ' ' || ch == '，' || ch == ',' || ch == '。' || ch == '.' || ch == '！' || ch == '!' || ch == '？' || ch == '?' || ch == '；' || ch == ';' || ch == '\n' || ch == '、' || ch == '：' || ch == ':')
                        { cut = k + 1 - i; break; }
                    }
                    if (cut > 0) len = cut;
                }
                list.Add(text.Substring(i, len));
                i += len;
            }
            return list;
        }

        private static bool SendRawChunk(OutChunk chunk)
        {
            try
            {
                var vm = Managers.Voice;
                if (vm == null) return false;
                SendingChunk = true;
                try { Refl.Call(vm, "SendChatPacket", chunk.ChatType, chunk.Text, chunk.DeviceId); }
                finally { SendingChunk = false; }
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("trans.send", e); return false; }
        }

        // ───────────────────────── 显示 ─────────────────────────

        /// <summary>在聊天框显示安全拦截提示（并写入 F9 日志）。</summary>
        public static void ShowSecurityNotice(string message)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(message)) return;
                // 聊天框可用状态下显示本地系统消息
                ShowLocalLine(0, UiIsChinese() ? "安全提醒" : "Security", message, false);
            }
            catch { }
        }

        private static void ShowLocalLine(int pid, string name, string line, bool isDead)
        {
            try
            {
                var scene = Managers.UI != null ? Managers.UI.SceneUI as UI_GameScene : null;
                if (scene == null) return;
                string st = Managers.Game != null ? Managers.Game.State.ToString() : "";
                if (st == "Lobby")
                {
                    var direct = Refl.GetField(scene, "_directChat");
                    if (direct != null) Refl.Call(direct, "AddMessage", pid, name, line, isDead);
                }
                else if (st == "Trial")
                {
                    var trialUi = GetTrialUi(scene);
                    if (trialUi != null) Refl.Call(trialUi, "AddDirectChatMessage", pid, name, line, isDead);
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.show", e); }
        }

        /// <summary>界面语言：母语为简体/繁体中文 → 中文；其他母语 → 英文。</summary>
        public static bool UiIsChinese()
        {
            try { return IsChineseLang(NativeLang(Cfg)); }
            catch { return true; }
        }

        private static void ShowTranslation(int pid, string name, string original, string translated, bool isDead)
        {
            if (string.IsNullOrWhiteSpace(translated)) return;
            if (UiIsChinese()) ShowLocalLine(pid, (name ?? "") + " (译)", "【译文】" + translated, isDead);
            else ShowLocalLine(pid, (name ?? "") + " (translated)", "[Translation] " + translated, isDead);
        }

        private static void ShowVoiceTranslation(int pid, string speaker, string original, string translated)
        {
            if (string.IsNullOrWhiteSpace(translated)) return;
            DebugLog.Add("TRANS", "语音翻译 " + speaker + "：「" + original + "」→「" + translated + "」");
            if (UiIsChinese()) ShowLocalLine(pid, speaker + " (译-语音)", "【语音译文】" + translated, false);
            else ShowLocalLine(pid, speaker + " (tr-voice)", "[Voice translation] " + translated, false);
        }

        private static void ShowOwnVoice(string original, string translated, string target)
        {
            if (string.IsNullOrWhiteSpace(translated)) return;
            string langName = LangName(target);
            bool zh = UiIsChinese();
            DebugLog.Add("TRANS", "我的语音翻译（" + langName + "）：「" + original + "」→「" + translated + "」");
            int myPid = 0;
            try { if (Managers.Player != null) myPid = Managers.Player.MyPlayerID; } catch { }
            if (zh) ShowLocalLine(myPid, "我 (译-语音)", "【我的语音译文·" + langName + "】" + translated, false);
            else ShowLocalLine(myPid, "Me (tr-voice)", "[My voice translation · " + (FindLang(target) != null ? FindLang(target).English : langName) + "] " + translated, false);
        }

        private static object GetTrialUi(UI_GameScene scene)
        {
            try
            {
                var prop = scene.GetType().GetProperty("TrialUI");
                if (prop != null) return prop.GetValue(scene);
                return Refl.GetField(scene, "TrialUI") ?? Refl.GetField(scene, "_trialUI");
            }
            catch { return null; }
        }

        // ───────────────────────── 文本识别 ─────────────────────────

        public static bool IsChinese(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            int cjk = 0, kana = 0, hangul = 0, other = 0;
            foreach (char ch in text)
            {
                if (ch >= 0x4E00 && ch <= 0x9FFF) cjk++;
                else if (ch >= 0x3400 && ch <= 0x4DBF) cjk++;
                else if (ch >= 0x3040 && ch <= 0x30FF) kana++;
                else if (ch >= 0xAC00 && ch <= 0xD7AF) hangul++;
                else if (char.IsLetter(ch)) other++;
            }
            if (cjk == 0) return false;
            if (kana >= 2 && kana * 2 >= cjk) return false;
            if (hangul >= 2 && hangul * 2 >= cjk) return false;
            return cjk >= other;
        }

        public static bool IsChineseLang(string code)
        {
            code = NormalizeLang(code);
            return code == "zh-CN" || code == "zh-TW";
        }

        /// <summary>粗略判断文本是否已经是目标语言（只对非拉丁文字做判断；拉丁语系一律交给翻译引擎）。</summary>
        public static bool IsNativeText(string text, string targetCode)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            string code = NormalizeLang(targetCode);
            if (code == "zh-CN" || code == "zh-TW") return IsChinese(text);
            int total = 0, hit = 0;
            foreach (char ch in text)
            {
                if (!char.IsLetter(ch)) continue;
                total++;
                if (code == "ja" && ((ch >= 0x3040 && ch <= 0x30FF) || (ch >= 0x4E00 && ch <= 0x9FFF))) hit++;
                else if (code == "ko" && ch >= 0xAC00 && ch <= 0xD7AF) hit++;
                else if ((code == "ru" || code == "uk" || code == "bg" || code == "sr") && ch >= 0x0400 && ch <= 0x04FF) hit++;
                else if ((code == "ar" || code == "fa") && ch >= 0x0600 && ch <= 0x06FF) hit++;
                else if (code == "el" && ch >= 0x0370 && ch <= 0x03FF) hit++;
                else if (code == "he" && ch >= 0x0590 && ch <= 0x05FF) hit++;
                else if (code == "th" && ch >= 0x0E00 && ch <= 0x0E7F) hit++;
                else if ((code == "hi" || code == "bn") && ch >= 0x0900 && ch <= 0x0DFF) hit++;
            }
            if (code == "ja" || code == "ko" || code == "ru" || code == "uk" || code == "bg" || code == "sr"
                || code == "ar" || code == "fa" || code == "el" || code == "he" || code == "th" || code == "hi" || code == "bn")
                return total > 0 && hit * 2 >= total;
            return false;
        }

        public static bool IsUrlOrCode(string text)
        {
            string t = text.Trim();
            if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>文本是否包含可翻译的字母/文字（中日韩、拉丁、西里尔等）；纯数字、纯符号、纯 emoji/空格返回 false，避免调用翻译接口刷屏/浪费额度。</summary>
        public static bool HasTranslatableText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsLetter(ch)) return true;
                // 少量组合/修饰字母（如带音标字母由 IsLetter 覆盖；这里兜底高代理区不误判为文字）
            }
            return false;
        }

        public static int FindPlayerPidByName(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return 0;
                var room = GameRoom.Instance;
                if (room == null || room.Players == null) return 0;
                foreach (var p in room.Players)
                {
                    if (p == null) continue;
                    string pn = null;
                    try { pn = p.Name; } catch { }
                    if (!string.IsNullOrEmpty(pn) && string.Equals(pn, name, StringComparison.OrdinalIgnoreCase))
                        return p.PublicInfo != null ? p.PublicInfo.PlayerId : 0;
                }
            }
            catch { }
            return 0;
        }

        // ───────────────────────── 翻译引擎 ─────────────────────────

        public static void TestTranslate(string text, string targetCode, Action<string> done)
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null) { done?.Invoke("无翻译配置"); return; }
                var captured = cfg;
                Task.Run(async () =>
                {
                    string result;
                    try { result = await TranslateText(text, targetCode, captured).ConfigureAwait(false); }
                    catch (Exception ex) { result = "失败: " + ex.Message; }
                    if (string.IsNullOrEmpty(result)) result = "失败: 引擎未返回内容（请检查网络/Key/端点，或语言是否被该服务商支持）";
                    MainThread.Enqueue(() => { try { done?.Invoke(result); } catch { } });
                });
            }
            catch (Exception e) { done?.Invoke("失败: " + e.Message); }
        }

        internal static async Task<string> TranslateText(string text, string targetCode, TranslateConfig cfg, bool voice = false)
        {
            if (cfg == null || string.IsNullOrWhiteSpace(text)) return null;
            if (!HasTranslatableText(text)) return null;
            string target = NormalizeLang(targetCode);
            var lang = FindLang(target);
            string provider = NormalizedProvider(cfg);
            bool targetChinese = IsChineseLang(target);

            string result = null;
            if (provider == "llm")
            {
                result = await LlmTranslate(text, target, lang, cfg, voice).ConfigureAwait(false);
            }
            else
            {
                // 目标为中文：先用词典把英文/别名校准为标准中文名再翻译，译文再用词典校准一次
                // 目标为其他语言：先把中文游戏名词替换为词典英文再翻译
                string input = targetChinese ? Glossary.ToStandard(text, true) : Glossary.ToEnglish(text);
                switch (provider)
                {
                    case "deepl":
                        // 统一 DeepL 引擎：自建 Key 自动按 :fx 后缀识别 Free/Pro；启用开发者赞助时只用开发者 Free Key 池
                        var deeplKeys = DeveloperKeys.GetDeepLFreeKeys(cfg);
                        bool deepLFreeEndpoint = true;
                        if (!cfg.UseDeveloperSponsoredKeys)
                        {
                            string userDeepLKey = DeveloperKeys.GetUserDeepLKey(cfg);
                            deepLFreeEndpoint = DeveloperKeys.IsDeepLFreeKey(userDeepLKey);
                        }
                        // 最多尝试 2 个 Key，失败立即回退 Google/Bing，避免多个失效/黑洞 Key 串行等待导致体感很慢
                        int maxDeepLAttempts = Math.Min(2, deeplKeys.Count);
                        for (int ki = 0; ki < maxDeepLAttempts; ki++)
                        {
                            result = await DeepLTranslate(input, lang, deeplKeys[ki], deepLFreeEndpoint).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(result)) break;
                        }
                        if (string.IsNullOrWhiteSpace(result)) result = await GoogleTranslate(input, target).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(result)) result = await BingTranslate(input, lang).ConfigureAwait(false);
                        break;
                    case "bing":
                        result = await BingTranslate(input, lang).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(result)) result = await GoogleTranslate(input, target).ConfigureAwait(false);
                        break;
                    case "google":
                    default:
                        result = await GoogleTranslate(input, target).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(result)) result = await BingTranslate(input, lang).ConfigureAwait(false);
                        break;
                }
            }
            if (!string.IsNullOrWhiteSpace(result) && targetChinese)
                result = Glossary.ToStandard(result, true);
            return result;
        }

        /// <summary>野外/任务聊天（FieldChat 气泡）异步翻译：成功/失败都回主线程回调（失败为 null）。</summary>
        public static void TranslateFieldChatAsync(string text, string target, Action<string> done)
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null || string.IsNullOrWhiteSpace(text)) { if (done != null) MainThread.Enqueue(() => done(null)); return; }
                var captured = cfg;
                string key = "fld|" + CacheKey(captured, target, text);
                string hit;
                if (Cache.TryGetValue(key, out hit))
                {
                    if (done != null) MainThread.Enqueue(() => done(hit));
                    return;
                }
                Task.Run(async () =>
                {
                    string result = null;
                    try { result = await TranslateText(text, target, captured).ConfigureAwait(false); }
                    catch (Exception e) { Plugin.LogOnce("trans.field", e); }
                    if (!string.IsNullOrWhiteSpace(result)) CacheStore(key, result);
                    if (done != null) MainThread.Enqueue(() => done(result));
                });
            }
            catch (Exception e)
            {
                Plugin.LogOnce("trans.field", e);
                if (done != null) MainThread.Enqueue(() => done(null));
            }
        }

        /// <summary>辩论/法庭阶段 LLM 汇总分析：用当前配置的 LLM 端点（失败自动走本地模型）分析发言并给出投票建议。</summary>
        public static void AnalyzeTrialDebateAsync(string systemPrompt, string userPrompt, Action<string> done)
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null || string.IsNullOrWhiteSpace(userPrompt))
                {
                    if (done != null) MainThread.Enqueue(() => done(null));
                    return;
                }
                var captured = cfg;
                Task.Run(async () =>
                {
                    string result = null;
                    try { result = await LlmChatAsync(systemPrompt ?? "", userPrompt, 1100, captured, 60).ConfigureAwait(false); }
                    catch (Exception e) { Plugin.LogOnce("trans.trialanalysis", e); }
                    if (done != null) MainThread.Enqueue(() => done(result));
                });
            }
            catch (Exception e)
            {
                Plugin.LogOnce("trans.trialanalysis", e);
                if (done != null) MainThread.Enqueue(() => done(null));
            }
        }

        private static async Task<string> GoogleTranslate(string text, string targetCode)
        {
            try
            {
                if (Http == null) return null;
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + Uri.EscapeDataString(targetCode) + "&dt=t&q=" + Uri.EscapeDataString(text);
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var arr = JArray.Parse(body);
                        if (arr.Count == 0 || arr[0] == null) return null;
                        var sb = new StringBuilder();
                        foreach (var seg in arr[0])
                        {
                            if (seg is JArray ja && ja.Count > 0 && ja[0] != null) sb.Append(ja[0].ToString());
                        }
                        return sb.Length > 0 ? sb.ToString() : null;
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.google", e); return null; }
        }

        private static async Task<string> BingTranslate(string text, TranslateLang lang)
        {
            try
            {
                if (Http == null || lang == null || string.IsNullOrWhiteSpace(lang.BingCode)) return null;
                string token = await GetBingToken().ConfigureAwait(false);
                if (string.IsNullOrEmpty(token)) return null;
                string url = "https://api-edge.cognitive.microsofttranslator.com/translate?api-version=3.0&to=" + Uri.EscapeDataString(lang.BingCode);
                string body = "[{\"Text\":" + Newtonsoft.Json.JsonConvert.SerializeObject(text) + "}]";
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string rbody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var arr = JArray.Parse(rbody);
                        if (arr.Count == 0) return null;
                        var t = arr[0].SelectToken("translations[0].text");
                        return t != null ? t.ToString() : null;
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.bing", e); return null; }
        }

        private static string _bingToken;
        private static float _bingTokenAt = -999f;

        private static async Task<string> GetBingToken()
        {
            if (!string.IsNullOrEmpty(_bingToken) && Time.realtimeSinceStartup - _bingTokenAt < 500f) return _bingToken;
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://edge.microsoft.com/translate/auth"))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string tok = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(tok))
                        {
                            _bingToken = tok.Trim();
                            _bingTokenAt = Time.realtimeSinceStartup;
                            return _bingToken;
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.bingtok", e); }
            return null;
        }

        private static async Task<string> DeepLTranslate(string text, TranslateLang lang, string apiKey, bool free)
        {
            try
            {
                if (Http == null || lang == null || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(lang.DeeplCode)) return null;
                string host = free ? "https://api-free.deepl.com/v2/translate" : "https://api.deepl.com/v2/translate";
                using (var req = new HttpRequestMessage(HttpMethod.Post, host))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + apiKey.Trim());
                    req.Content = new FormUrlEncodedContent(new[]
                    {
                        new KeyValuePair<string, string>("text", text),
                        new KeyValuePair<string, string>("target_lang", lang.DeeplCode),
                    });
                    using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6)))
                    using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            DeveloperKeys.MarkFailure(apiKey, (int)resp.StatusCode);
                            DebugLog.Add("TRANS", "DeepL 请求失败 HTTP " + (int)resp.StatusCode + "，切换下一个可用 Key/回退");
                            return null;
                        }
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var jo = JObject.Parse(body);
                        var t = jo.SelectToken("translations[0].text");
                        string res = t != null ? t.ToString() : null;
                        if (!string.IsNullOrWhiteSpace(res)) DeveloperKeys.MarkSuccess(apiKey);
                        return res;
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("trans.deepl", e); return null; }
        }

        private static bool LooksThinkingModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            string m = model.ToLowerInvariant();
            return m.Contains("qwen3") || m.Contains("qwq") || m.Contains("thinking") || m.Contains("reasoner") || m.Contains("r1");
        }

        private static bool LooksDeepSeekThinking(string model, string baseUrl)
        {
            string m = (model ?? "").ToLowerInvariant();
            bool ds = m.Contains("deepseek") || (!string.IsNullOrEmpty(baseUrl) && baseUrl.ToLowerInvariant().Contains("deepseek"));
            if (!ds) return false;
            if (m.Contains("chat")) return false;
            return m.Contains("flash") || m.Contains("pro") || m.Contains("reasoner") || m.Contains("thinking") || m.Contains("r1") || m.Contains("v4") || m.Contains("v3");
        }

        private static void ApplyNoThinking(JObject body, LlmEndpoint ep, string baseUrl, string useModel)
        {
            if (ep == null || !ep.DisableThinking) return;
            if (LooksDeepSeekThinking(useModel, baseUrl))
                body["thinking"] = new JObject { ["type"] = "disabled" };
            else if (LooksThinkingModel(useModel))
                body["enable_thinking"] = false;
        }

        /// <summary>LLM 翻译：复用「端点/模型」页的端点配置，可单独指定端点/模型；未配置或失败时回退本地模型。</summary>
        private static async Task<string> LlmTranslate(string text, string targetCode, TranslateLang lang, TranslateConfig cfg, bool voice = false)
        {
            try
            {
                if (Plugin.Store == null) return null;
                var ep = Plugin.Store.FindEndpoint(string.IsNullOrWhiteSpace(cfg.LlmEndpointId) ? null : cfg.LlmEndpointId);
                string langName = lang != null ? lang.English : targetCode;
                string glossary = Glossary.PromptBlock();
                string sys = "You are a professional translation engine for the game Deadly Trick. Translate the user's text into " + langName + ". Output only the translation, no explanation, no quotes.";
                if (voice)
                {
                    sys += "\nThe input is speech-to-text (STT) output from an in-game voice chat. It may contain homophone errors, missing punctuation, broken grammar or speech-recognition mistakes. "
                         + "Use the recent conversation context and the glossary below to infer and correct the intended meaning, then output an accurate, natural, professional translation. "
                         + "Game terminology must strictly follow the glossary (use the exact official term of the target language); do not invent names or mistranslate game terms.";
                    string ctx = GetContextText();
                    if (!string.IsNullOrEmpty(ctx))
                        sys += "\n\nRecent conversation context (for understanding only, do not translate it):\n" + ctx;
                }
                if (!string.IsNullOrEmpty(glossary)) sys += "\n" + glossary;
                int mt = Math.Max(200, Math.Min(1200, ep != null && ep.MaxTokens > 0 ? ep.MaxTokens * 4 : 400));
                int timeoutOverride = 0;
                if (voice)
                {
                    // 语音翻译输入通常不长：按输入长度收紧输出 token 与超时，减少等待
                    mt = Math.Max(96, Math.Min(mt, text.Length * 3 + 96));
                    timeoutOverride = 12;
                }
                string s = await LlmChatAsync(sys, text, mt, cfg, timeoutOverride).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(s)) return null;
                return s.Trim().Trim('"', '“', '”', '\'');
            }
            catch (Exception e) { Plugin.LogOnce("trans.llm", e); return null; }
        }
    }
}
