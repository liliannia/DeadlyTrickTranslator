using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 链接 / 外链图片 / 图片文件安全检测（免费工具，客户端与主机端各自执行）：
    /// - 本地规则：协议/危险扩展名/混淆/HTML伪装/图片魔数与尺寸炸弹等；
    /// - Phishing Army 免费威胁情报库（定时更新并本地缓存）；
    /// - 可选 VirusTotal 免费 API Key：URL/文件哈希信誉查询（只查询不上传文件）；
    /// 风险内容自动屏蔽并在聊天框提示：xxx安全工具检测到风险内容（具体内容），本次屏蔽由（主机端/客户端）进行。
    /// </summary>
    internal static class ChatSecurity
    {
        private static readonly object Lock = new object();
        private static readonly HashSet<string> BadDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> BadUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string> UrlVtCache = new ConcurrentDictionary<string, string>();
        private static readonly ConcurrentDictionary<string, string> FileVtCache = new ConcurrentDictionary<string, string>();
        private static readonly ConcurrentDictionary<string, bool> Notified = new ConcurrentDictionary<string, bool>();
        private static readonly HashSet<string> PendingVt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _feedLoading;
        private static float _nextFeedCheck;
        private static bool _loadedDisk;

        private static readonly string[] DangerousExt = { ".exe", ".bat", ".cmd", ".scr", ".msi", ".vbs", ".ps1", ".jar", ".apk", ".lnk", ".hta", ".reg", ".com", ".pif", ".dll", ".js", ".jse", ".wsf", ".wsh" };
        private static readonly HttpClient Http = CreateHttp();
        private static HttpClient CreateHttp()
        {
            try { var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) }; c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeadlyTrickTranslator/1.0"); return c; }
            catch { return new HttpClient(); }
        }

        private static ModConfig Cfg { get { try { return Plugin.Store != null ? Plugin.Store.Config : null; } catch { return null; } } }
        /// <summary>主机端安全检查强制开启不可关闭；客户端可自行决定是否进行二次检查。</summary>
        public static bool Enabled
        {
            get
            {
                try
                {
                    var c = Cfg;
                    if (c == null) return true;
                    if (Gate.HostActive()) return true;
                    return c.ClientSecurityCheckEnabled;
                }
                catch { return true; }
            }
        }

        public static string SideLabel()
        {
            try { return Gate.HostActive() ? "主机端" : "客户端"; } catch { return "客户端"; }
        }

        private static string FeedDir
        {
            get { try { string d = Path.Combine(LocalModels.AppDir, "security"); Directory.CreateDirectory(d); return d; } catch { return "."; } }
        }
        private static string FeedFile => Path.Combine(FeedDir, "phishing_army.txt");

        public static void Init()
        {
            try { AvScanner.Init(); } catch { }
            try { LoadFeedFromDisk(); } catch { }
            try { Tick(); } catch { }
        }

        public static void Tick()
        {
            try
            {
                var c = Cfg;
                if (c == null || !c.SecurityEnabled) return;
                if (!c.SecurityOnlineFeeds) return;
                float now = Time.realtimeSinceStartup;
                if (_feedLoading || now < _nextFeedCheck) return;
                _nextFeedCheck = now + 600f;
                if (File.Exists(FeedFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(FeedFile)).TotalHours < 6) return;
                StartFeedRefresh();
            }
            catch { }
        }

        private static void LoadFeedFromDisk()
        {
            if (_loadedDisk) return;
            _loadedDisk = true;
            try
            {
                if (!File.Exists(FeedFile)) return;
                string[] lines = File.ReadAllLines(FeedFile, Encoding.UTF8);
                int max = Math.Min(lines.Length, 600000);
                lock (Lock)
                {
                    for (int i = 0; i < max; i++)
                    {
                        string line = NormalizeDomainLine(lines[i]);
                        if (line.Length > 0) BadDomains.Add(line);
                    }
                }
                DebugLog.Add("SEC", "已加载安全情报库 Phishing Army " + BadDomains.Count + " 条");
            }
            catch { }
        }

        private static string NormalizeDomainLine(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0 || s.StartsWith("#")) return "";
            if (s.StartsWith("0.0.0.0 ")) s = s.Substring(8).Trim();
            else if (s.StartsWith("127.0.0.1 ")) s = s.Substring(10).Trim();
            int sp = s.IndexOf(' ');
            if (sp > 0) s = s.Substring(0, sp);
            s = s.Trim().TrimEnd('.').ToLowerInvariant();
            if (s.Length < 3 || s.IndexOf('.') < 0) return "";
            return s;
        }

        private static void StartFeedRefresh()
        {
            if (_feedLoading) return;
            _feedLoading = true;
            Task.Run(async () =>
            {
                try
                {
                    string url = "https://phishing.army/download/phishing_army_blocklist_extended.txt";
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                    using (var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return;
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (string.IsNullOrEmpty(text) || text.Length < 1000) return;
                        if (text.Length > 20 * 1024 * 1024) text = text.Substring(0, 20 * 1024 * 1024);
                        try { File.WriteAllText(FeedFile, text, new UTF8Encoding(false)); } catch { }
                        string[] lines = text.Split('\n');
                        int added = 0;
                        lock (Lock)
                        {
                            BadDomains.Clear();
                            for (int i = 0; i < lines.Length; i++)
                            {
                                string d = NormalizeDomainLine(lines[i]);
                                if (d.Length > 0) { BadDomains.Add(d); added++; }
                            }
                        }
                        DebugLog.Add("SEC", "Phishing Army 安全情报库已更新：" + added + " 条");
                    }
                }
                catch (Exception e) { Plugin.LogOnce("security.feed", e); }
                finally { _feedLoading = false; }
            });
        }

        // ───────────────────────── URL 检测 ─────────────────────────

        public static bool CheckUrl(string url, out string tool, out string detail)
        {
            tool = ""; detail = "";
            try
            {
                if (!Enabled || string.IsNullOrWhiteSpace(url)) return false;
                url = url.Trim();
                string lower = url.ToLowerInvariant();
                if (!(lower.StartsWith("http://") || lower.StartsWith("https://")))
                {
                    tool = "本地安全检测"; detail = "不支持的链接协议：" + Shorten(url); return true;
                }
                if (url.Length > 2048 || url.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                {
                    tool = "本地安全检测"; detail = "异常链接长度/字符：" + Shorten(url); return true;
                }
                string afterScheme = url.Substring(url.IndexOf("://", StringComparison.Ordinal) + 3);
                int slash = afterScheme.IndexOf('/');
                string authority = slash >= 0 ? afterScheme.Substring(0, slash) : afterScheme;
                if (authority.IndexOf('@') >= 0)
                {
                    tool = "本地安全检测"; detail = "链接包含可疑用户信息伪装（@）：" + Shorten(url); return true;
                }
                string host = authority;
                int colon = host.IndexOf(':');
                if (colon >= 0) host = host.Substring(0, colon);
                host = host.TrimEnd('.').ToLowerInvariant();
                string path = slash >= 0 ? afterScheme.Substring(slash).ToLowerInvariant() : "";
                foreach (var ext in DangerousExt)
                {
                    if (path.EndsWith(ext) || path.Contains(ext + "?"))
                    {
                        tool = "本地安全检测"; detail = "链接指向可执行/脚本文件（" + ext + "）：" + Shorten(url); return true;
                    }
                }
                lock (Lock)
                {
                    if (BadUrls.Contains(url)) { tool = "Phishing Army"; detail = "情报库命中的恶意链接：" + Shorten(url); return true; }
                    if (BadDomains.Contains(host) || BadDomains.Contains("www." + host) || BadDomains.Contains(host.StartsWith("www.") ? host.Substring(4) : host))
                    { tool = "Phishing Army"; detail = "情报库命中的恶意/钓鱼域名：" + host + "（" + Shorten(url) + "）"; return true; }
                }
                // 系统权威杀毒软件（AMSI 无感知检测，优先级：卡巴斯基 > 360 > 火绒 > Windows Defender）
                string avDetail;
                if (AvScanner.ScanBytes(Encoding.UTF8.GetBytes(url), "chat_link.txt", out avDetail))
                {
                    tool = AvScanner.ActiveName; detail = avDetail + "：" + Shorten(url); return true;
                }
                // VirusTotal（如已填写免费 API Key，同步等待结果后再允许显示）
                string vtr = QueryUrlVt(url);
                if (!string.IsNullOrEmpty(vtr))
                {
                    tool = "VirusTotal"; detail = vtr + "：" + Shorten(url); return true;
                }
                if (!UrlVtCache.ContainsKey(url)) UrlVtCache[url] = "";
            }
            catch { }
            return false;
        }

        private static string QueryUrlVt(string url)
        {
            try
            {
                var c = Cfg;
                if (c == null || string.IsNullOrWhiteSpace(c.SecurityVirusTotalApiKey)) return "";
                string key = c.SecurityVirusTotalApiKey.Trim();
                string cached;
                if (UrlVtCache.TryGetValue(url, out cached)) return cached ?? "";
                lock (Lock) { if (!PendingVt.Add("url:" + url)) return ""; }
                try
                {
                    string clean = url.Split('#')[0];
                    string id = Convert.ToBase64String(Encoding.UTF8.GetBytes(clean)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    using (var cts = new CancellationTokenSource(2500))
                    using (var req = new HttpRequestMessage(HttpMethod.Get, "https://www.virustotal.com/api/v3/urls/" + id))
                    {
                        req.Headers.TryAddWithoutValidation("x-apikey", key);
                        using (var resp = Http.SendAsync(req, cts.Token).GetAwaiter().GetResult())
                        {
                            if (!resp.IsSuccessStatusCode) return "";
                            string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            var jo = Newtonsoft.Json.Linq.JObject.Parse(body);
                            int mal = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.malicious"));
                            int sus = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.suspicious"));
                            if (mal + sus > 0)
                            {
                                string msg = "检出恶意/可疑 " + (mal + sus) + " 项";
                                UrlVtCache[url] = msg;
                                return msg;
                            }
                        }
                    }
                }
                catch { }
                finally { lock (Lock) { PendingVt.Remove("url:" + url); } }
            }
            catch { }
            return "";
        }

        private static void KickUrlVtCheck(string url)
        {
            try
            {
                var c = Cfg;
                if (c == null || string.IsNullOrEmpty(c.SecurityVirusTotalApiKey)) return;
                string key = c.SecurityVirusTotalApiKey.Trim();
                if (key.Length == 0) return;
                lock (Lock) { if (PendingVt.Contains(url)) return; PendingVt.Add(url); }
                Task.Run(async () =>
                {
                    try
                    {
                        // VirusTotal URL ID = base64url(URL without fragment)
                        string clean = url.Split('#')[0];
                        string id = Convert.ToBase64String(Encoding.UTF8.GetBytes(clean)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                        using (var req = new HttpRequestMessage(HttpMethod.Get, "https://www.virustotal.com/api/v3/urls/" + id))
                        {
                            req.Headers.TryAddWithoutValidation("x-apikey", key);
                            using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode) return;
                                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                var jo = Newtonsoft.Json.Linq.JObject.Parse(body);
                                int mal = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.malicious"));
                                int sus = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.suspicious"));
                                if (mal + sus > 0)
                                {
                                    string msg = "检出恶意/可疑 " + (mal + sus) + " 项";
                                    UrlVtCache[url] = msg;
                                    DebugLog.Add("SEC", "VirusTotal 标记恶意链接：" + url + " " + msg);
                                }
                            }
                        }
                    }
                    catch { }
                    finally { lock (Lock) { PendingVt.Remove(url); } }
                });
            }
            catch { }
        }

        // ───────────────────────── 文件/图片检测 ─────────────────────────

        /// <summary>文件内容安全检查：魔数/HTML 伪装/扩展名危险/超限 + 可选 VirusTotal 哈希信誉（只查询，不上传）。</summary>
        public static bool CheckFile(byte[] bytes, string sourceName, out string tool, out string detail)
        {
            tool = ""; detail = "";
            try
            {
                if (!Enabled || bytes == null) return false;
                string name = sourceName ?? "";
                string ext = (Path.GetExtension(name) ?? "").ToLowerInvariant();
                if (ext.Length > 0)
                {
                    foreach (var de in DangerousExt)
                        if (ext == de) { tool = "本地安全检测"; detail = "危险文件类型（" + ext + "）：" + name; return true; }
                }
                if (bytes.Length == 0) { tool = "本地安全检测"; detail = "空文件"; return true; }
                if (bytes.Length > 32 * 1024 * 1024) { tool = "本地安全检测"; detail = "文件过大（超过 32MB）：" + name; return true; }
                // HTML / 脚本伪装
                int scan = Math.Min(bytes.Length, 512);
                string head = Encoding.ASCII.GetString(bytes, 0, scan).TrimStart().ToLowerInvariant();
                if (head.StartsWith("<!doctype") || head.StartsWith("<html") || head.Contains("<script") || head.StartsWith("<?php") || head.StartsWith("mz") || head.StartsWith("pk"))
                {
                    tool = "本地安全检测"; detail = "文件内容伪装（HTML/脚本/可执行）：" + name; return true;
                }
                bool png = bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
                bool jpg = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
                if (!png && !jpg)
                {
                    tool = "本地安全检测"; detail = "非 PNG/JPG 图片文件：" + name; return true;
                }
                // 系统权威杀毒软件 AMSI 无感知扫描
                string avDetail;
                if (AvScanner.ScanBytes(bytes, string.IsNullOrEmpty(ext) ? "chat_image.jpg" : name, out avDetail))
                {
                    tool = AvScanner.ActiveName; detail = avDetail + "：" + name; return true;
                }
                // VirusTotal 哈希信誉（如已填写免费 API Key，同步等待结果）
                string sha = Sha256Hex(bytes);
                string vtr = QueryFileVt(sha, name);
                if (!string.IsNullOrEmpty(vtr))
                {
                    tool = "VirusTotal"; detail = vtr + "：" + name; return true;
                }
                if (!FileVtCache.ContainsKey(sha)) FileVtCache[sha] = "";
            }
            catch { }
            return false;
        }

        private static string QueryFileVt(string sha256, string name)
        {
            try
            {
                var c = Cfg;
                if (c == null || string.IsNullOrWhiteSpace(c.SecurityVirusTotalApiKey)) return "";
                string key = c.SecurityVirusTotalApiKey.Trim();
                string cached;
                if (FileVtCache.TryGetValue(sha256, out cached)) return cached ?? "";
                lock (Lock) { if (!PendingVt.Add("file:" + sha256)) return ""; }
                try
                {
                    using (var cts = new CancellationTokenSource(2500))
                    using (var req = new HttpRequestMessage(HttpMethod.Get, "https://www.virustotal.com/api/v3/files/" + sha256))
                    {
                        req.Headers.TryAddWithoutValidation("x-apikey", key);
                        using (var resp = Http.SendAsync(req, cts.Token).GetAwaiter().GetResult())
                        {
                            if (!resp.IsSuccessStatusCode) return "";
                            string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            var jo = Newtonsoft.Json.Linq.JObject.Parse(body);
                            int mal = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.malicious"));
                            int sus = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.suspicious"));
                            if (mal + sus > 0)
                            {
                                string msg = "检出恶意/可疑 " + (mal + sus) + " 项";
                                FileVtCache[sha256] = msg;
                                return msg;
                            }
                        }
                    }
                }
                catch { }
                finally { lock (Lock) { PendingVt.Remove("file:" + sha256); } }
            }
            catch { }
            return "";
        }

        private static void KickFileVtCheck(string sha256, string name)
        {
            try
            {
                var c = Cfg;
                if (c == null || string.IsNullOrEmpty(c.SecurityVirusTotalApiKey)) return;
                string key = c.SecurityVirusTotalApiKey.Trim();
                if (key.Length == 0) return;
                string tag = "file:" + sha256;
                lock (Lock) { if (PendingVt.Contains(tag)) return; PendingVt.Add(tag); }
                Task.Run(async () =>
                {
                    try
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Get, "https://www.virustotal.com/api/v3/files/" + sha256))
                        {
                            req.Headers.TryAddWithoutValidation("x-apikey", key);
                            using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode) return;
                                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                var jo = Newtonsoft.Json.Linq.JObject.Parse(body);
                                int mal = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.malicious"));
                                int sus = ToInt(jo.SelectToken("data.attributes.last_analysis_stats.suspicious"));
                                if (mal + sus > 0)
                                {
                                    string msg = "检出恶意/可疑 " + (mal + sus) + " 项";
                                    FileVtCache[sha256] = msg;
                                    DebugLog.Add("SEC", "VirusTotal 标记恶意文件：" + name + " " + msg);
                                }
                            }
                        }
                    }
                    catch { }
                    finally { lock (Lock) { PendingVt.Remove(tag); } }
                });
            }
            catch { }
        }

        // ───────────────────────── 屏蔽与聊天框提示 ─────────────────────────

        public static void NotifyBlocked(string tool, string detail, string side)
        {
            try
            {
                string key = tool + "|" + detail + "|" + side;
                if (!Notified.TryAdd(key, true)) return;
                string msg = tool + "安全工具检测到风险内容（" + detail + "），本次屏蔽由" + side + "进行";
                DebugLog.Add("SEC", msg);
                Translation.ShowSecurityNotice(msg);
            }
            catch { }
        }

        /// <summary>主机端先处理：服务端收到聊天消息后检查其中链接/图片 token；有风险则返回替换用拦截提示（由主机端进行）。</summary>
        public static bool HostScanAndBlockMessage(string message, out string notice)
        {
            notice = "";
            try
            {
                var c = Cfg;
                if (c == null || string.IsNullOrEmpty(message)) return false;
                foreach (var url in ChatEnhance.ExtractNormalizedUrls(message))
                {
                    string tool, detail;
                    if (CheckUrl(url, out tool, out detail))
                    {
                        notice = tool + "安全工具检测到风险内容（" + detail + "），本次屏蔽由主机端进行";
                        if (notice.Length > 100) notice = notice.Substring(0, 100);
                        DebugLog.Add("SEC", notice);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>出站消息链接扫描：有风险则提示并阻止发送（返回 true=应阻止）。</summary>
        public static bool BlockOutgoingMessage(string message)
        {
            try
            {
                if (!Enabled || string.IsNullOrEmpty(message)) return false;
                foreach (var url in ChatEnhance.ExtractNormalizedUrls(message))
                {
                    string tool, detail;
                    if (CheckUrl(url, out tool, out detail))
                    {
                        NotifyBlocked(tool, detail, SideLabel());
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static int ToInt(Newtonsoft.Json.Linq.JToken t) { try { return t != null ? (int)t : 0; } catch { return 0; } }
        private static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder();
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }
        private static string Shorten(string s) { if (string.IsNullOrEmpty(s)) return ""; return s.Length <= 90 ? s : s.Substring(0, 87) + "..."; }
    }
}
