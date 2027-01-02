using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace DeadlyTrickTranslator
{
    internal interface ILlmEndpoint
    {
        string Id { get; }
        string BaseUrl { get; }
        string ApiKey { get; }
        string Model { get; }
        float Temperature { get; }
        int TimeoutSec { get; }
        int MaxTokens { get; }
        bool DisableThinking { get; }
    }

    public class LlmEndpoint : ILlmEndpoint
    {
        public string Id { get; set; } = "default";
        public string BaseUrl { get; set; } = "https://api.siliconflow.cn/v1";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "Qwen/Qwen3.5-35B-A3B";
        public float Temperature { get; set; } = 0.2f;
        public int TimeoutSec { get; set; } = 20;
        public int MaxTokens { get; set; } = 400;
        /// <summary>对 Qwen3 等思考型模型自动附带 enable_thinking=false / 对 DeepSeek 思考型附带 thinking:{type:disabled}，避免正文为空。</summary>
        public bool DisableThinking { get; set; } = true;
    }

    public class LlmStore
    {
        public List<LlmEndpoint> Endpoints { get; set; } = new List<LlmEndpoint>();
    }

    public class SttConfig
    {
        public bool Enabled { get; set; } = false;
        public string BaseUrl { get; set; } = "https://api.siliconflow.cn/v1";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "FunAudioLLM/SenseVoiceSmall";
        /// <summary>STT 语言提示；留空=自动识别。</summary>
        public string Language { get; set; } = "";
        public int SampleRate { get; set; } = 16000;
        public float SilenceThreshold { get; set; } = 0.02f;
        public float SilenceSeconds { get; set; } = 1.0f;
        public bool LogErrors { get; set; } = true;
        /// <summary>同时进行的 STT 请求上限（多人同时说话时避免瞬时打爆/触发限流）。</summary>
        public int MaxConcurrent { get; set; } = 2;
        /// <summary>STT 请求失败后的重试次数（429/5xx/网络错误时退避重试）。</summary>
        public int MaxRetries { get; set; } = 2;
    }

    public class TranslateConfig
    {
        public bool Enabled { get; set; } = false;
        public bool TranslateOutgoing { get; set; } = true;
        public bool TranslateIncoming { get; set; } = true;
        public bool SendOriginal { get; set; } = false;
        /// <summary>发送目标语言（我说话翻译成的语言）。</summary>
        public string TargetLanguage { get; set; } = "en";
        /// <summary>母语（接收消息/语音翻译成的语言），默认简体中文。</summary>
        public string NativeLanguage { get; set; } = "zh-CN";
        /// <summary>F9 中配置的自定义语言（非快捷语种）；非空时聊天框快捷按钮显示“自”。</summary>
        public string CustomLanguage { get; set; } = "";
        /// <summary>设置自定义语言之前使用的快捷语种，取消自定义后从这里继续循环。</summary>
        public string LastQuickLanguage { get; set; } = "en";
        public string Provider { get; set; } = "google";
        public bool UseLlm { get; set; } = false;
        public string LlmEndpointId { get; set; } = "";
        public string LlmModel { get; set; } = "";
        /// <summary>统一 DeepL API Key：以 :fx 结尾自动识别为 DeepL Free，否则识别为 DeepL Pro。</summary>
        public string DeepLApiKey { get; set; } = "";
        // 旧版字段保留仅用于自动迁移兼容，UI 只提供一个合并后的 DeepL Key 输入框
        public string DeepLFreeApiKey { get; set; } = "";
        public string DeepLProApiKey { get; set; } = "";
        public bool NoTranslate { get; set; } = false;
        /// <summary>用 STT 识别其他玩家的语音并翻译成母语（不翻译自己的语音）。</summary>
        public bool TranslateVoiceIncoming { get; set; } = true;
        /// <summary>同时识别自己的语音，并自动翻译为发送目标语言（仅本机显示，不发送）。</summary>
        public bool TranslateOwnVoice { get; set; } = false;
        /// <summary>使用开发者赞助的 DeepL Free / 硅基流动 STT 公共 Key（默认开启；用户自己配置任一相关 Key 后自动关闭且不可开启）。</summary>
        public bool UseDeveloperSponsoredKeys { get; set; } = true;
        /// <summary>用户是否手动开启过开发者赞助 Key（true 时即使自己配置了 Key 也继续使用赞助 Key，但不清除用户配置；关闭后恢复用户 Key）。</summary>
        public bool SponsoredManualOverride { get; set; } = false;
        /// <summary>法庭辩论 AI 分析后的自动投票托管（仅投票阶段且本地玩家有投票权时生效；默认关闭）。</summary>
        public bool TrialAutoVote { get; set; } = false;
        /// <summary>快速模式：跳过 LLM 语音校准、FieldChat 回译校对等额外耗时环节，直接翻译以降低延迟。</summary>
        public bool FastMode { get; set; } = false;
    }

    public class ModConfig
    {
        public bool ModuleLlmLog { get; set; } = true;
        public bool ReconnectTakeoverEnabled { get; set; } = true;
        /// <summary>启动后自动从 GitHub Release 检查更新（默认开启）。</summary>
        public bool AutoCheckUpdates { get; set; } = true;
        public string DefaultEndpointId { get; set; } = "default";
        public int LlmMaxConcurrent { get; set; } = 2;
        public float LlmMinGapSec { get; set; } = 0.6f;

        // ── 本地模型（未配置云 API 或云调用失败时作为备用） ──
        public bool LocalFallbackEnabled { get; set; } = true;
        /// <summary>本地模型保存目录（留空 = mod 根目录下的 models 文件夹；支持绝对路径或相对 mod 根目录的路径）。</summary>
        public string LocalModelDir { get; set; } = "";
        /// <summary>本地 STT 模型文件名（models 目录下的 whisper ggml .bin）。</summary>
        public string LocalSttModel { get; set; } = "";
        /// <summary>本地翻译 LLM 模型文件名（models 目录下的 .gguf）。</summary>
        public string LocalLlmModel { get; set; } = "";

        public SttConfig Stt { get; set; } = new SttConfig();
        public TranslateConfig Translate { get; set; } = new TranslateConfig();

        // ── 变声器（只处理发给其他玩家的语音，不影响语音识别用的原始音频） ──
        public bool VoiceChangerEnabled { get; set; } = false;
        /// <summary>内置简易变声声色：girl / loli / shota / uncle / mature。</summary>
        public string VoiceChangerPreset { get; set; } = "girl";
        /// <summary>在预设基础上额外升降调（半音，-6 ~ +6）。</summary>
        public float VoiceChangerPitchOffset { get; set; } = 0f;

        // ── RVC 变声（外部本地 RVC 服务/模型） ──
        public bool RvcEnabled { get; set; } = false;
        public bool RvcAutoStart { get; set; } = true;
        public string RvcApiUrl { get; set; } = "http://127.0.0.1:7810";
        public string RvcApiPath { get; set; } = "/rvc/convert";
        public string RvcLaunchPath { get; set; } = "";
        public string RvcLaunchArgs { get; set; } = "";
        public string RvcModel { get; set; } = "";
        public string RvcIndex { get; set; } = "";
        public int RvcPitch { get; set; } = 0;
        public float RvcIndexRate { get; set; } = 0.5f;
        public string RvcMethod { get; set; } = "rmvpe";
        public string RvcDownloadUrl { get; set; } = "";

        // ── 网易云音乐播放器 ──
        public bool MusicWindowVisible { get; set; } = true;
        public bool MusicWindowExpanded { get; set; } = false;
        /// <summary>音质：standard/higher/exhigh/lossless（lossless 不可播放时自动回退最高可用 MP3）。</summary>
        public string MusicQuality { get; set; } = "lossless";
        public int MusicCacheMaxMB { get; set; } = 500;
        public string MusicCacheDir { get; set; } = "";
        public bool MusicPlayToOthers { get; set; } = false;
        public float MusicVolume { get; set; } = 0.8f;
        public bool MusicLoop { get; set; } = true;

        // ── 普通聊天增强：图片 / 链接 / emoji（主机模式） ──
        public bool ChatImageEnabled { get; set; } = true;
        public int ChatImagePort { get; set; } = 18765;
        /// <summary>可选：本机公网图片地址（IP 或 DDNS 域名；主机优先使用，主机未配置时作为发送者地址；留空使用局域网 IP）。</summary>
        public string ChatImagePublicIP { get; set; } = "";
        public int ChatImageMaxKB { get; set; } = 512;
        /// <summary>主机图片缓存上限（MB，超出按最旧文件依次清理）。</summary>
        public int ChatImageCacheMaxMB { get; set; } = 64;
        /// <summary>主机关闭游戏时清空图片缓存目录。</summary>
        public bool ChatImageClearOnExit { get; set; } = true;
        /// <summary>发送图片时上传到第三方图床（freeimage.host / iili.io）生成外链；失败自动回退 Steam/局域网。</summary>
        public bool ImageHostEnabled { get; set; } = true;
        /// <summary>freeimage.host API Key；留空使用内置公共演示 Key。</summary>
        public string ImageHostApiKey { get; set; } = ImageHost.DefaultApiKey;
        /// <summary>管理员列表（每行一个玩家名，按添加顺序为继承主机顺位；仅主机端生效）。</summary>
        public string AdminPlayers { get; set; } = "";
        /// <summary>上次选择本地图片的文件夹（用于下次打开文件选择框时记住位置）。</summary>
        public string ChatImageLastDir { get; set; } = "";

        // ── 链接/图片安全检测（客户端与主机端分别执行） ──
        public bool SecurityEnabled { get; set; } = true;
        /// <summary>客户端是否执行二次安全检查（主机端强制检查不可关闭）。关闭后仅信任主机端检查结果。</summary>
        public bool ClientSecurityCheckEnabled { get; set; } = true;
        public bool SecurityOnlineFeeds { get; set; } = true;
        /// <summary>可选：免费申请的 VirusTotal API Key（留空则仅使用本地规则 + Phishing Army 免费情报库）。</summary>
        public string SecurityVirusTotalApiKey { get; set; } = "";

        // ── 主机端屏蔽词（聊天拦截） ──
        public bool ChatBlockEnabled { get; set; } = true;
        /// <summary>主机自定义屏蔽词（每行一个或用逗号分隔）。</summary>
        public string ChatBlockWords { get; set; } = "";
        /// <summary>命中屏蔽词后的拦截提示；留空使用游戏官方 ChatFiltered 提示。</summary>
        public string ChatBlockPrompt { get; set; } = "";
        /// <summary>清空游戏官方 ChatFilter 屏蔽词列表（仅主机生效，可随时恢复）。</summary>
        public bool ChatBlockClearOfficial { get; set; } = false;
    }

    public class GlossaryTerm
    {
        public string Name { get; set; } = "";
        public string English { get; set; } = "";
        public List<string> Aliases { get; set; } = new List<string>();
    }

    public class AliasFile
    {
        /// <summary>旧格式：每行/每组用别名列表，第一个为标准名，其中全 ASCII 的一项视为英文。</summary>
        public List<List<string>> Groups { get; set; } = new List<List<string>>();
        /// <summary>新格式：标准名 + 英文 + 别名。</summary>
        public List<GlossaryTerm> Terms { get; set; } = new List<GlossaryTerm>();

        public List<GlossaryTerm> ResolveTerms()
        {
            var result = new List<GlossaryTerm>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Terms != null)
            {
                foreach (var t in Terms)
                {
                    if (t == null || string.IsNullOrWhiteSpace(t.Name)) continue;
                    var copy = new GlossaryTerm
                    {
                        Name = t.Name.Trim(),
                        English = (t.English ?? "").Trim(),
                        Aliases = t.Aliases != null ? new List<string>(t.Aliases) : new List<string>()
                    };
                    if (copy.Aliases == null) copy.Aliases = new List<string>();
                    for (int i = copy.Aliases.Count - 1; i >= 0; i--)
                    {
                        string a = (copy.Aliases[i] ?? "").Trim();
                        if (a.Length == 0 || string.Equals(a, copy.Name, StringComparison.OrdinalIgnoreCase)) copy.Aliases.RemoveAt(i);
                        else copy.Aliases[i] = a;
                    }
                    if (seen.Add(copy.Name)) result.Add(copy);
                }
            }
            if (Groups != null)
            {
                foreach (var g in Groups)
                {
                    if (g == null || g.Count == 0) continue;
                    var clean = new List<string>();
                    foreach (var x in g) { string s = (x ?? "").Trim(); if (s.Length > 0) clean.Add(s); }
                    if (clean.Count == 0) continue;
                    string std = clean[0];
                    if (seen.Contains(std)) continue;
                    string eng = "";
                    for (int i = 1; i < clean.Count; i++)
                    {
                        if (IsAsciiWord(clean[i])) { eng = clean[i]; break; }
                    }
                    var term = new GlossaryTerm { Name = std, English = eng, Aliases = new List<string>() };
                    for (int i = 1; i < clean.Count; i++)
                    {
                        if (string.Equals(clean[i], eng, StringComparison.OrdinalIgnoreCase)) continue;
                        term.Aliases.Add(clean[i]);
                    }
                    seen.Add(std);
                    result.Add(term);
                }
            }
            return result;
        }

        private static bool IsAsciiWord(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool hasLetter = false;
            foreach (char ch in s)
            {
                if (ch >= 'A' && ch <= 'Z') { hasLetter = true; continue; }
                if (ch >= 'a' && ch <= 'z') { hasLetter = true; continue; }
                if (ch == ' ' || ch == '-' || ch == '\'' || ch == '.') continue;
                return false;
            }
            return hasLetter;
        }
    }

    public class ConfigStore
    {
        public ModConfig Config { get; set; } = new ModConfig();
        public LlmStore Endpoints { get; set; } = new LlmStore();
        public LlmStore Llm { get { return Endpoints; } }
        public AliasFile Lexicon { get; set; } = new AliasFile();
        public string EndpointsPath => EpPath;
        public string AliasesPath => Path.Combine(Dir, "aliases.json");
        private readonly string _baseDir;
        public ConfigStore() { }
        public ConfigStore(string baseDir) { _baseDir = baseDir; }
        public void SaveConfig() { SaveAll(); }
        private static string ResolveDir()
        {
            try { return Path.Combine(BepInEx.Paths.ConfigPath, "DeadlyTrickTranslator"); }
            catch { return "."; }
        }
        private string Dir => !string.IsNullOrEmpty(_baseDir) ? _baseDir : ResolveDir();
        private string CfgPath => Path.Combine(Dir, "config.json");
        private string EpPath => Path.Combine(Dir, "endpoints.json");

        public void LoadAll()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(CfgPath))
                {
                    var c = JsonConvert.DeserializeObject<ModConfig>(File.ReadAllText(CfgPath, Encoding.UTF8), new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
                    if (c != null) Config = c;
                }
                if (Config.Stt == null) Config.Stt = new SttConfig();
                if (Config.Translate == null) Config.Translate = new TranslateConfig();
                if (string.IsNullOrWhiteSpace(Config.Translate.NativeLanguage)) Config.Translate.NativeLanguage = "zh-CN";
                if (string.IsNullOrWhiteSpace(Config.Translate.TargetLanguage)) Config.Translate.TargetLanguage = "en";
                if (string.IsNullOrWhiteSpace(Config.Translate.LastQuickLanguage)) Config.Translate.LastQuickLanguage = "en";
                // 旧版 DeepL Free/Pro 两个 Key 字段自动迁移到统一 DeepLApiKey
                if (string.IsNullOrWhiteSpace(Config.Translate.DeepLApiKey))
                {
                    string proOld = (Config.Translate.DeepLProApiKey ?? "").Trim();
                    string freeOld = (Config.Translate.DeepLFreeApiKey ?? "").Trim();
                    if (!string.IsNullOrEmpty(proOld)) Config.Translate.DeepLApiKey = proOld;
                    else if (!string.IsNullOrEmpty(freeOld)) Config.Translate.DeepLApiKey = freeOld;
                }
                Config.Translate.DeepLFreeApiKey = "";
                Config.Translate.DeepLProApiKey = "";
                // 旧版 DeepL Free/Pro 独立引擎合并为统一 deepl（按 Key 后缀自动识别）
                string pLegacy = (Config.Translate.Provider ?? "").Trim().ToLowerInvariant();
                if (pLegacy == "deepl-free" || pLegacy == "deepl-pro" || pLegacy == "deepl")
                {
                    Config.Translate.Provider = "deepl";
                    Config.Translate.UseLlm = false;
                }
                // 自己有 Key 且从未手动开启过赞助 Key 时，自动关闭赞助 Key（手动开启过则尊重用户选择）
                if (Config.Translate.UseDeveloperSponsoredKeys && !Config.Translate.SponsoredManualOverride
                    && (!string.IsNullOrWhiteSpace(Config.Translate.DeepLApiKey)
                        || !string.IsNullOrWhiteSpace(Config.Stt.ApiKey)))
                    Config.Translate.UseDeveloperSponsoredKeys = false;
                if (File.Exists(EpPath))
                {
                    var e = JsonConvert.DeserializeObject<LlmStore>(File.ReadAllText(EpPath, Encoding.UTF8));
                    if (e != null && e.Endpoints != null) Endpoints = e;
                }
                if (Endpoints.Endpoints == null || Endpoints.Endpoints.Count == 0)
                    Endpoints.Endpoints.Add(new LlmEndpoint { Id = "default" });
                try
                {
                    if (File.Exists(AliasesPath))
                    {
                        var af = JsonConvert.DeserializeObject<AliasFile>(File.ReadAllText(AliasesPath, Encoding.UTF8));
                        if (af != null) Lexicon = af;
                    }
                }
                catch { }
            }
            catch (Exception e) { Plugin.LogOnce("store.load", e); }
        }

        public void SaveAll()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(CfgPath, JsonConvert.SerializeObject(Config, Formatting.Indented), Encoding.UTF8);
                File.WriteAllText(EpPath, JsonConvert.SerializeObject(Endpoints, Formatting.Indented), Encoding.UTF8);
            }
            catch (Exception e) { Plugin.LogOnce("store.save", e); }
        }

        public void SaveAliases()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(AliasesPath, JsonConvert.SerializeObject(Lexicon, Formatting.Indented), new UTF8Encoding(false));
            }
            catch (Exception e) { Plugin.LogOnce("store.savealias", e); }
        }

        public void CheckReload()
        {
            try
            {
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (now < _nextCheckAt) return;
                _nextCheckAt = now + 2f;
                if (File.Exists(CfgPath) && File.GetLastWriteTimeUtc(CfgPath) != _lastCfg) { _lastCfg = File.GetLastWriteTimeUtc(CfgPath); LoadAll(); }
                if (File.Exists(EpPath) && File.GetLastWriteTimeUtc(EpPath) != _lastEp) { _lastEp = File.GetLastWriteTimeUtc(EpPath); LoadAll(); }
            }
            catch { }
        }
        private DateTime _lastCfg, _lastEp;
        private float _nextCheckAt;

        public LlmEndpoint FindEndpoint(string id)
        {
            if (Endpoints.Endpoints == null || Endpoints.Endpoints.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(id))
            {
                foreach (var e in Endpoints.Endpoints) if (e != null && string.Equals(e.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return e;
            }
            if (!string.IsNullOrWhiteSpace(Config.DefaultEndpointId))
            {
                foreach (var e in Endpoints.Endpoints) if (e != null && string.Equals(e.Id, Config.DefaultEndpointId.Trim(), StringComparison.OrdinalIgnoreCase)) return e;
            }
            return Endpoints.Endpoints[0];
        }
    }

    internal static class Paths
    {
        public static string ConfigPath { get { try { return BepInEx.Paths.ConfigPath; } catch { return "."; } } }
    }
}
