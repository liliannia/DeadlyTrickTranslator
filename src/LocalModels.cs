using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 本地模型管理：
    /// - 下载/选择本地语音识别模型（whisper.cpp ggml）与本地翻译 LLM（GGUF），作为云 API 未配置或调用失败时的备用；
    /// - 运行时（whisper.cpp / llama.cpp Windows CPU 版）从 GitHub Release 自动下载并解压；
    /// - 下载源规则：母语为简体中文（zh-CN）→ 先镜像站 hf-mirror.com，失败回退原站 huggingface.co；其他语言 → 原站 huggingface.co；
    /// - 多线程分块 Range 下载（线程数按 CPU 核心自动调整并预留性能余量），.part + 分段元数据文件记录进度，游戏关闭/断网后下次可断点续传。
    /// </summary>
    internal static class LocalModels
    {
        public sealed class Preset
        {
            public string FileName;
            public string Repo;
            public string SizeText;
            public string NameZh;
            public string NameEn;
            public Preset(string fileName, string repo, string sizeText, string nameZh, string nameEn)
            {
                FileName = fileName; Repo = repo; SizeText = sizeText; NameZh = nameZh; NameEn = nameEn;
            }
        }

        public static readonly Preset[] SttPresets =
        {
            new Preset("ggml-tiny.bin", "ggerganov/whisper.cpp", "~75 MB", "Whisper Tiny（最快）", "Whisper Tiny (fastest)"),
            new Preset("ggml-base.bin", "ggerganov/whisper.cpp", "~142 MB", "Whisper Base（推荐）", "Whisper Base (recommended)"),
            new Preset("ggml-small.bin", "ggerganov/whisper.cpp", "~466 MB", "Whisper Small（更准）", "Whisper Small (accurate)"),
        };

        public static readonly Preset[] LlmPresets =
        {
            new Preset("qwen2.5-0.5b-instruct-q4_k_m.gguf", "Qwen/Qwen2.5-0.5B-Instruct-GGUF", "~469 MB", "Qwen2.5 0.5B（最快）", "Qwen2.5 0.5B (fastest)"),
            new Preset("qwen2.5-1.5b-instruct-q4_k_m.gguf", "Qwen/Qwen2.5-1.5B-Instruct-GGUF", "~1.04 GB", "Qwen2.5 1.5B（推荐）", "Qwen2.5 1.5B (recommended)"),
        };

        public const string MirrorBase = "https://hf-mirror.com/";
        public const string OriginalBase = "https://huggingface.co/";

        // 下载状态（F9 本地模型页显示）
        public static volatile bool Busy;
        public static volatile string Status = "";
        public static volatile float Progress;
        public static volatile string ActiveLabel = "";

        public static string AppDir
        {
            get
            {
                try { return Path.Combine(BepInEx.Paths.ConfigPath, "DeadlyTrickTranslator"); }
                catch { return "."; }
            }
        }
        /// <summary>mod 根目录（BepInEx/plugins/DeadlyTrickTranslator）。</summary>
        public static string ModRoot
        {
            get
            {
                try { return Path.Combine(BepInEx.Paths.PluginPath, "DeadlyTrickTranslator"); }
                catch { return "."; }
            }
        }
        public static string DefaultModelsDir => Path.Combine(ModRoot, "models");
        /// <summary>模型保存目录：可在 F9 配置 LocalModelDir；留空 = mod 根目录下 models 文件夹。</summary>
        public static string ModelsDir
        {
            get
            {
                try
                {
                    string custom = Plugin.Store != null && Plugin.Store.Config != null ? Plugin.Store.Config.LocalModelDir : "";
                    if (!string.IsNullOrWhiteSpace(custom))
                    {
                        string p = custom.Trim().Trim('"');
                        if (!Path.IsPathRooted(p)) p = Path.Combine(ModRoot, p);
                        return Path.GetFullPath(p);
                    }
                }
                catch { }
                return DefaultModelsDir;
            }
        }
        public static string RuntimeWhisperDir => Path.Combine(ModelsDir, "runtime", "whisper");
        public static string RuntimeLlamaDir => Path.Combine(ModelsDir, "runtime", "llama");
        public static string TmpDir => Path.Combine(ModelsDir, "tmp");

        public static string ModelPath(string fileName) => Path.Combine(ModelsDir, fileName ?? "");

        public static List<string> DownloadedModels(string ext)
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(ModelsDir)) return list;
                foreach (var f in Directory.GetFiles(ModelsDir, "*" + ext))
                {
                    string n = Path.GetFileName(f);
                    if (string.Equals(Path.GetExtension(n), ext, StringComparison.OrdinalIgnoreCase)) list.Add(n);
                }
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return list;
        }

        public static string FindFirstModel(string cfgValue, string ext)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(cfgValue))
                {
                    string p = Path.Combine(ModelsDir, cfgValue.Trim());
                    if (File.Exists(p)) return p;
                }
                var list = DownloadedModels(ext);
                foreach (var n in list)
                {
                    string p = Path.Combine(ModelsDir, n);
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            return null;
        }

        public static string ResolveSttModelPath(ModConfig cfg) => FindFirstModel(cfg != null ? cfg.LocalSttModel : "", ".bin");
        public static string ResolveLlmModelPath(ModConfig cfg) => FindFirstModel(cfg != null ? cfg.LocalLlmModel : "", ".gguf");

        public static string FindRuntimeExe(string dir, string[] names)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                foreach (var n in names)
                    foreach (var f in Directory.GetFiles(dir, n, SearchOption.AllDirectories))
                        if (File.Exists(f)) return f;
            }
            catch { }
            return null;
        }

        public static string FindWhisperExe() => FindRuntimeExe(RuntimeWhisperDir, new[] { "whisper-cli.exe", "main.exe" });
        public static string FindLlamaServerExe() => FindRuntimeExe(RuntimeLlamaDir, new[] { "llama-server.exe" });

        public static bool WhisperAvailable()
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || !cfg.LocalFallbackEnabled) return false;
                return FindWhisperExe() != null && ResolveSttModelPath(cfg) != null;
            }
            catch { return false; }
        }

        public static bool LlamaAvailable()
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || !cfg.LocalFallbackEnabled) return false;
                return FindLlamaServerExe() != null && ResolveLlmModelPath(cfg) != null;
            }
            catch { return false; }
        }

        private static string[] SourceBases()
        {
            string native = Translation.NativeLang(Plugin.Store != null ? Plugin.Store.Config.Translate : null);
            if (string.Equals(Translation.NormalizeLang(native), "zh-CN", StringComparison.OrdinalIgnoreCase))
                return new[] { MirrorBase, OriginalBase };
            return new[] { OriginalBase };
        }

        // ───────────────────────── 自动并发线程（照顾电脑性能） ─────────────────────────

        /// <summary>按 CPU 核心数自动决定下载并发线程数（预留性能余量：不超过核心数一半，最多 4）。</summary>
        public static int AutoThreads()
        {
            int cores = Math.Max(1, Environment.ProcessorCount);
            int t;
            if (cores <= 2) t = 1;
            else if (cores <= 4) t = 2;
            else if (cores <= 8) t = 3;
            else t = 4;
            t = Math.Min(t, Math.Max(1, cores / 2));
            return Math.Max(1, t);
        }
        public static int DownloadThreads => AutoThreads();

        // ───────────────────────── 下载入口 ─────────────────────────

        public static void DownloadModel(bool stt, int presetIdx)
        {
            try
            {
                if (Busy) return;
                var presets = stt ? SttPresets : LlmPresets;
                if (presetIdx < 0 || presetIdx >= presets.Length) return;
                var p = presets[presetIdx];
                string dest = Path.Combine(ModelsDir, p.FileName);
                var bases = SourceBases();
                string[] urls = bases.Select(b => b + p.Repo + "/resolve/main/" + p.FileName).ToArray();
                Busy = true;
                Progress = 0f;
                ActiveLabel = stt ? "STT 模型" : "LLM 模型";
                Status = "准备下载: " + p.FileName;
                Task.Run(() =>
                {
                    string err;
                    bool ok = DownloadFileBlocking(urls, dest, out err);
                    if (ok)
                    {
                        try
                        {
                            if (stt) Plugin.Store.Config.LocalSttModel = p.FileName;
                            else Plugin.Store.Config.LocalLlmModel = p.FileName;
                            Plugin.Store.SaveConfig();
                        }
                        catch { }
                        Status = "完成: " + p.FileName;
                        Progress = 1f;
                        DebugLog.Add("TRANS", "本地模型下载完成：" + p.FileName);
                    }
                    else
                    {
                        Status = "失败（已保留断点，可再次点击继续）: " + err;
                        DebugLog.Add("TRANS", "本地模型下载失败：" + p.FileName + " " + err);
                    }
                    Busy = false;
                    ActiveLabel = "";
                });
            }
            catch (Exception e) { Busy = false; ActiveLabel = ""; Plugin.LogOnce("local.dl.model", e); }
        }

        /// <summary>下载 RVC 模型/索引等文件到 models/rvc；若为 huggingface 链接且母语简体中文，优先 hf-mirror 失败回退原站，其他语言用原站。</summary>
        public static void DownloadRvcFile(string url)
        {
            try
            {
                if (Busy) return;
                url = (url ?? "").Trim();
                if (url.Length == 0) { Status = "请填写 RVC 下载地址"; return; }
                string fileName = "rvc_file.bin";
                try
                {
                    var u = new Uri(url);
                    string fn = Path.GetFileName(u.AbsolutePath);
                    if (!string.IsNullOrWhiteSpace(fn)) fileName = Uri.UnescapeDataString(fn);
                }
                catch { }
                string dest = Path.Combine(ModelsDir, "rvc", fileName);
                string[] urls;
                bool zhCn = string.Equals(Translation.NormalizeLang(Translation.NativeLang(Plugin.Store.Config.Translate)), "zh-CN", StringComparison.OrdinalIgnoreCase);
                if (url.IndexOf("huggingface.co/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string mirror = url.Replace("https://huggingface.co/", "https://hf-mirror.com/");
                    urls = zhCn ? new[] { mirror, url } : new[] { url };
                }
                else urls = new[] { url };
                Busy = true;
                Progress = 0f;
                ActiveLabel = "RVC 文件";
                Status = "准备下载: " + fileName;
                Task.Run(() =>
                {
                    string err;
                    bool ok = DownloadFileBlocking(urls, dest, out err);
                    if (ok)
                    {
                        Status = "完成: " + fileName;
                        Progress = 1f;
                        DebugLog.Add("VOICE", "RVC 文件下载完成: " + dest);
                    }
                    else
                    {
                        Status = "下载失败（已保留断点，可重试）: " + err;
                        DebugLog.Add("VOICE", "RVC 文件下载失败: " + err);
                    }
                    Busy = false;
                    ActiveLabel = "";
                });
            }
            catch (Exception e) { Busy = false; ActiveLabel = ""; Plugin.LogOnce("local.dl.rvc", e); }
        }

        public static void DownloadRuntime(bool whisper)
        {
            try
            {
                if (Busy) return;
                Busy = true;
                Progress = 0f;
                ActiveLabel = whisper ? "Whisper 运行时" : "LLaMA 运行时";
                Status = "查询运行时最新版本...";
                Task.Run(() =>
                {
                    string err = "";
                    try
                    {
                        string api = whisper
                            ? "https://api.github.com/repos/ggml-org/whisper.cpp/releases?per_page=10"
                            : "https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10";
                        string body = "";
                        using (var req = new HttpRequestMessage(HttpMethod.Get, api))
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                        using (var resp = DlHttp.SendAsync(req, cts.Token).GetAwaiter().GetResult())
                        {
                            if (!resp.IsSuccessStatusCode) { Status = "查询运行时失败: HTTP " + (int)resp.StatusCode; Busy = false; ActiveLabel = ""; return; }
                            body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        }
                        string assetUrl = null, assetName = null;
                        var arr = JArray.Parse(body);
                        foreach (var rel in arr)
                        {
                            var assets = rel["assets"] as JArray;
                            if (assets == null) continue;
                            foreach (var a in assets)
                            {
                                string name = a["name"] != null ? a["name"].ToString() : "";
                                string url = a["browser_download_url"] != null ? a["browser_download_url"].ToString() : "";
                                if (string.IsNullOrEmpty(url)) continue;
                                bool match;
                                if (whisper) match = string.Equals(name, "whisper-bin-x64.zip", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "whisper-blas-bin-x64.zip", StringComparison.OrdinalIgnoreCase);
                                else match = name.StartsWith("llama-", StringComparison.OrdinalIgnoreCase) && name.EndsWith("bin-win-cpu-x64.zip", StringComparison.OrdinalIgnoreCase);
                                if (match)
                                {
                                    if (assetUrl == null || (whisper && name == "whisper-bin-x64.zip")) { assetUrl = url; assetName = name; }
                                    if (whisper && name == "whisper-bin-x64.zip") break;
                                }
                            }
                            if (assetUrl != null) break;
                        }
                        if (string.IsNullOrEmpty(assetUrl)) { Status = "未找到可用的 Windows CPU 运行时"; Busy = false; ActiveLabel = ""; return; }

                        string rtDir = whisper ? RuntimeWhisperDir : RuntimeLlamaDir;
                        Directory.CreateDirectory(ModelsDir);
                        string zipPath = Path.Combine(ModelsDir, (whisper ? "whisper_runtime" : "llama_runtime") + ".zip");
                        bool ok = DownloadFileBlocking(new[] { assetUrl }, zipPath, out err);
                        if (!ok) { Status = "运行时下载失败（已保留断点，可再次点击继续）: " + err; Busy = false; ActiveLabel = ""; return; }
                        Status = "解压运行时...";
                        try
                        {
                            Directory.CreateDirectory(rtDir);
                            ExtractZip(zipPath, rtDir);
                            try { File.Delete(zipPath); } catch { }
                            Status = "完成: " + (whisper ? "Whisper" : "LLaMA") + " 运行时";
                            Progress = 1f;
                            DebugLog.Add("TRANS", "本地运行时已安装: " + rtDir);
                        }
                        catch (Exception e) { Status = "解压失败: " + e.Message; }
                    }
                    catch (Exception e) { Status = "运行时下载失败: " + e.Message; }
                    finally { Busy = false; ActiveLabel = ""; }
                });
            }
            catch (Exception e) { Busy = false; ActiveLabel = ""; Plugin.LogOnce("local.dl.rt", e); }
        }

        private static void ExtractZip(string zipPath, string destDir)
        {
            Directory.CreateDirectory(destDir);
            string destFull = Path.GetFullPath(destDir);
            using (var za = ZipFile.OpenRead(zipPath))
            {
                foreach (var e in za.Entries)
                {
                    if (string.IsNullOrEmpty(e.Name)) continue;
                    string full = Path.GetFullPath(Path.Combine(destDir, e.FullName));
                    if (!full.StartsWith(destFull, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    e.ExtractToFile(full, true);
                }
            }
        }

        // ───────────────────────── 多线程断点续传下载器 ─────────────────────────

        private sealed class DlSeg { public long Start; public long End; public long Done; }
        private sealed class DlMeta
        {
            public string Url = "";
            public long TotalSize;
            public string ETag = "";
            public List<DlSeg> Segments = new List<DlSeg>();
        }

        private static readonly object DlLock = new object();
        private static readonly HttpClient DlHttp = CreateDlHttp();
        private static HttpClient CreateDlHttp()
        {
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                var h = new HttpClientHandler { AllowAutoRedirect = true };
                var c = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeadlyTrickTranslator/1.0");
                return c;
            }
            catch { return new HttpClient(); }
        }

        private const long MinChunkSize = 8L * 1024 * 1024;

        private static DlMeta LoadMeta(string metaPath)
        {
            try
            {
                if (!File.Exists(metaPath)) return null;
                var m = JsonConvert.DeserializeObject<DlMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
                if (m == null || m.TotalSize <= 0 || m.Segments == null || m.Segments.Count == 0) return null;
                return m;
            }
            catch { return null; }
        }

        private static void SaveMeta(string metaPath, DlMeta meta)
        {
            try
            {
                string tmp = metaPath + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(meta), new UTF8Encoding(false));
                if (File.Exists(metaPath)) File.Delete(metaPath);
                File.Move(tmp, metaPath);
            }
            catch { }
        }

        private static bool Probe(string url, out long total, out bool ranges, out string err)
        {
            total = 0; ranges = false; err = "";
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    using (var resp = DlHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        if (!resp.IsSuccessStatusCode) { err = "HTTP " + (int)resp.StatusCode; return false; }
                        if (resp.StatusCode == HttpStatusCode.PartialContent)
                        {
                            ranges = true;
                            var cr = resp.Content.Headers.ContentRange;
                            if (cr != null && cr.Length.HasValue) total = cr.Length.Value;
                        }
                        else
                        {
                            var len = resp.Content.Headers.ContentLength;
                            total = len.HasValue ? len.Value : 0;
                            var ar = resp.Headers.AcceptRanges;
                            ranges = ar != null && ar.Any(x => string.Equals(x, "bytes", StringComparison.OrdinalIgnoreCase)) && total > 0;
                        }
                    }
                }
            }
            catch (Exception e) { err = e.Message; }
            if (total <= 0) { if (string.IsNullOrEmpty(err)) err = "无法获取文件大小"; return false; }
            return true;
        }

        /// <summary>同步阻塞执行：依次尝试 urls（镜像→原站），支持多线程分段 + 断点续传。失败时保留 .part 与 .part.json 供下次继续。</summary>
        private static bool DownloadFileBlocking(string[] urls, string destPath, out string error)
        {
            error = "";
            try
            {
                string dir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            catch { }
            string tmp = destPath + ".part";
            string metaPath = tmp + ".json";
            int threads = AutoThreads();

            foreach (var url in urls)
            {
                long total; bool ranges; string perr;
                Status = "连接下载源: " + url;
                if (!Probe(url, out total, out ranges, out perr))
                {
                    error = perr;
                    DebugLog.Add("TRANS", "下载源探测失败(" + url + "): " + perr);
                    continue;
                }

                DlMeta meta = LoadMeta(metaPath);
                bool canResume = meta != null && meta.TotalSize == total;
                if (!canResume)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    try { if (File.Exists(metaPath)) File.Delete(metaPath); } catch { }
                    meta = new DlMeta { Url = url, TotalSize = total };
                    if (ranges)
                    {
                        long chunk = Math.Max(MinChunkSize, (long)Math.Ceiling((double)total / Math.Max(1, threads * 4)));
                        chunk = Math.Min(chunk, 32L * 1024 * 1024);
                        for (long off = 0; off < total; off += chunk)
                            meta.Segments.Add(new DlSeg { Start = off, End = Math.Min(total - 1, off + chunk - 1), Done = 0 });
                    }
                    else
                    {
                        meta.Segments.Add(new DlSeg { Start = 0, End = total - 1, Done = 0 });
                    }
                    try
                    {
                        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) fs.SetLength(ranges ? total : 0);
                    }
                    catch (Exception e) { error = e.Message; continue; }
                    SaveMeta(metaPath, meta);
                }
                else
                {
                    meta.Url = url;
                    // 确保分段列表与新 total 匹配
                    if (ranges && meta.Segments.Count == 0)
                        meta.Segments.Add(new DlSeg { Start = 0, End = total - 1, Done = 0 });
                    if (ranges)
                    {
                        try
                        {
                            using (var fs = new FileStream(tmp, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                                if (fs.Length != total) fs.SetLength(total);
                        }
                        catch { }
                    }
                    DebugLog.Add("TRANS", "检测到未完成的下载，继续断点下载: " + Path.GetFileName(destPath));
                }

                long already = 0;
                lock (DlLock) { foreach (var s in meta.Segments) already += Math.Min(s.Done, s.End - s.Start + 1); }
                Status = "下载中(" + threads + " 线程, 断点续传): " + Path.GetFileName(destPath);
                Progress = total > 0 ? Mathf.Clamp01((float)already / total) : 0f;

                bool ok = ranges
                    ? DownloadRanges(url, tmp, meta, metaPath, threads)
                    : DownloadSingle(url, tmp, meta, metaPath);

                if (ok)
                {
                    try
                    {
                        if (File.Exists(destPath)) File.Delete(destPath);
                        File.Move(tmp, destPath);
                        if (File.Exists(metaPath)) File.Delete(metaPath);
                    }
                    catch (Exception e) { error = e.Message; continue; }
                    Progress = 1f;
                    return true;
                }
                error = LastDownloadError ?? "下载中断";
            }
            return false;
        }

        private static volatile string LastDownloadError;

        private static bool DownloadRanges(string url, string tmp, DlMeta meta, string metaPath, int threads)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                bool anyFailed = false;
                int nextIdx = -1;
                int count = meta.Segments.Count;
                var workers = new List<Task>();
                int workerCount = Math.Max(1, Math.Min(threads, count));
                for (int w = 0; w < workerCount; w++)
                {
                    workers.Add(Task.Run(() =>
                    {
                        while (true)
                        {
                            int i = Interlocked.Increment(ref nextIdx);
                            if (i >= count) break;
                            DlSeg seg = meta.Segments[i];
                            long len = seg.End - seg.Start + 1;
                            if (seg.Done >= len) continue;
                            if (!DownloadSegment(url, tmp, seg, meta, metaPath))
                            {
                                anyFailed = true;
                            }
                        }
                    }));
                }
                while (true)
                {
                    bool allDone = workers.All(t => t.IsCompleted);
                    long sum = 0;
                    lock (DlLock)
                    {
                        foreach (var s in meta.Segments) sum += Math.Min(s.Done, s.End - s.Start + 1);
                    }
                    Progress = meta.TotalSize > 0 ? Mathf.Clamp01((float)sum / meta.TotalSize) : 0f;
                    if (allDone) break;
                    Thread.Sleep(250);
                }
                bool complete = true;
                lock (DlLock)
                {
                    foreach (var s in meta.Segments)
                    {
                        if (s.Done < s.End - s.Start + 1) { complete = false; break; }
                    }
                    SaveMeta(metaPath, meta);
                }
                if (complete) return true;
                if (pass == 0) { Thread.Sleep(1000); continue; }
                _ = anyFailed;
            }
            return false;
        }

        private static bool DownloadSegment(string url, string tmp, DlSeg seg, DlMeta meta, string metaPath)
        {
            long len = seg.End - seg.Start + 1;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                long need = len - seg.Done;
                if (need <= 0) return true;
                long from = seg.Start + seg.Done;
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        req.Headers.TryAddWithoutValidation("Range", "bytes=" + from + "-" + seg.End);
                        using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30)))
                        using (var resp = DlHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                        {
                            if ((int)resp.StatusCode != 206)
                            {
                                LastDownloadError = "HTTP " + (int)resp.StatusCode + "（服务器未按 Range 返回）";
                                throw new Exception(LastDownloadError);
                            }
                            using (var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                            using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                            {
                                fs.Seek(from, SeekOrigin.Begin);
                                byte[] buf = new byte[64 * 1024];
                                long sinceSave = 0;
                                var sw = Stopwatch.StartNew();
                                int read;
                                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                                {
                                    fs.Write(buf, 0, read);
                                    lock (DlLock) { seg.Done += read; }
                                    sinceSave += read;
                                    if (sinceSave >= 2 * 1024 * 1024 || sw.ElapsedMilliseconds > 1500)
                                    {
                                        fs.Flush();
                                        lock (DlLock) SaveMeta(metaPath, meta);
                                        sinceSave = 0;
                                        sw.Restart();
                                    }
                                }
                                fs.Flush();
                                lock (DlLock) SaveMeta(metaPath, meta);
                            }
                        }
                    }
                    if (seg.Done >= len) return true;
                }
                catch (Exception e)
                {
                    LastDownloadError = e.Message;
                    if (attempt >= 5) return false;
                    Thread.Sleep(800 * attempt);
                }
            }
            return false;
        }

        /// <summary>服务器不支持 Range 时的单流下载（无法断点续传，失败会重来）。</summary>
        private static bool DownloadSingle(string url, string tmp, DlMeta meta, string metaPath)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var cts = new CancellationTokenSource(TimeSpan.FromHours(2)))
                using (var resp = DlHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                {
                    if (!resp.IsSuccessStatusCode) { LastDownloadError = "HTTP " + (int)resp.StatusCode; return false; }
                    using (var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                    {
                        byte[] buf = new byte[64 * 1024];
                        long done = 0, sinceSave = 0;
                        var sw = Stopwatch.StartNew();
                        int read;
                        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            fs.Write(buf, 0, read);
                            done += read;
                            lock (DlLock)
                            {
                                if (meta.Segments.Count == 0) meta.Segments.Add(new DlSeg { Start = 0, End = meta.TotalSize - 1, Done = 0 });
                                meta.Segments[0].Done = done;
                            }
                            Progress = meta.TotalSize > 0 ? Mathf.Clamp01((float)done / meta.TotalSize) : 0f;
                            sinceSave += read;
                            if (sinceSave >= 2 * 1024 * 1024 || sw.ElapsedMilliseconds > 1500)
                            {
                                fs.Flush();
                                lock (DlLock) SaveMeta(metaPath, meta);
                                sinceSave = 0; sw.Restart();
                            }
                        }
                        fs.Flush();
                    }
                }
                return true;
            }
            catch (Exception e) { LastDownloadError = e.Message; return false; }
        }

        // ───────────────────────── 本地语音识别（whisper.cpp） ─────────────────────────

        public static Task<string> TranscribeAsync(byte[] wav, string language)
        {
            return Task.Run(() =>
            {
                string tmp = null;
                try
                {
                    var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                    if (cfg == null) return null;
                    string exe = FindWhisperExe();
                    string model = ResolveSttModelPath(cfg);
                    if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(model)) return null;
                    Directory.CreateDirectory(TmpDir);
                    tmp = Path.Combine(TmpDir, "stt_" + Guid.NewGuid().ToString("N") + ".wav");
                    File.WriteAllBytes(tmp, wav);

                    string wl = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant();
                    if (wl.StartsWith("zh")) wl = "zh";
                    else if (wl.Contains("-")) wl = wl.Split('-')[0];

                    string args = "-m \"" + model + "\" -f \"" + tmp + "\" -l " + wl + " -nt -t 4";
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? ModelsDir
                    };
                    using (var p = new Process { StartInfo = psi })
                    {
                        p.Start();
                        var outTask = p.StandardOutput.ReadToEndAsync();
                        var errTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(120000))
                        {
                            try { p.Kill(); } catch { }
                            DebugLog.Add("STT", "本地 Whisper 超时");
                            return null;
                        }
                        try { Task.WaitAll(new Task[] { outTask, errTask }, 3000); } catch { }
                        string output = outTask.Status == TaskStatus.RanToCompletion ? outTask.Result : "";
                        string err = errTask.Status == TaskStatus.RanToCompletion ? errTask.Result : "";
                        string text = CleanWhisperOutput(output);
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            string e2 = CleanWhisperOutput(err);
                            if (!string.IsNullOrWhiteSpace(e2)) DebugLog.Add("STT", "本地 Whisper 输出为空: " + Shorten(e2, 120));
                        }
                        return text;
                    }
                }
                catch (Exception e) { Plugin.LogOnce("local.whisper", e); return null; }
                finally { try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { } }
            });
        }

        private static string CleanWhisperOutput(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return "";
            var sb = new StringBuilder();
            foreach (var raw in output.Split('\n'))
            {
                string line = (raw ?? "").Trim();
                if (line.Length == 0) continue;
                string low = line.ToLowerInvariant();
                if (low.StartsWith("whisper_") || low.StartsWith("system_info") || low.StartsWith("main:") || low.StartsWith("ggml_") || low.StartsWith("error:") || low.StartsWith("warning:")) continue;
                if (line == "[BLANK_AUDIO]" || line == "(BLANK_AUDIO)" || line == "[ Silence ]") continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(line);
            }
            return sb.ToString().Trim();
        }

        // ───────────────────────── 本地翻译 LLM（llama.cpp llama-server） ─────────────────────────

        private static Process _llamaProc;
        private static int _llamaPort;
        private static string _llamaModelPath;
        private static readonly SemaphoreSlim LlamaGate = new SemaphoreSlim(1, 1);
        private static readonly HttpClient LocalHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public static void Shutdown()
        {
            try { StopServer(); } catch { }
        }

        private static void StopServer()
        {
            try
            {
                if (_llamaProc != null)
                {
                    try { if (!_llamaProc.HasExited) _llamaProc.Kill(); } catch { }
                    try { _llamaProc.Dispose(); } catch { }
                }
            }
            catch { }
            _llamaProc = null; _llamaPort = 0; _llamaModelPath = null;
        }

        private static int FindFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        private static async Task<bool> EnsureServerAsync(string modelPath)
        {
            await LlamaGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_llamaProc != null && !_llamaProc.HasExited && _llamaPort > 0 && string.Equals(_llamaModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (await HealthAsync(_llamaPort).ConfigureAwait(false)) return true;
                }
                StopServer();
                string exe = FindLlamaServerExe();
                if (string.IsNullOrEmpty(exe)) return false;
                int port = FindFreePort();
                string args = "-m \"" + modelPath + "\" --host 127.0.0.1 --port " + port + " -c 4096 -t 4";
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? ModelsDir
                };
                var p = Process.Start(psi);
                if (p == null) return false;
                _llamaProc = p; _llamaPort = port; _llamaModelPath = modelPath;
                DebugLog.Add("TRANS", "启动本地 LLM 服务: 端口 " + port + " 模型 " + Path.GetFileName(modelPath));
                for (int i = 0; i < 300; i++)
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    try { if (p.HasExited) { StopServer(); return false; } } catch { }
                    if (await HealthAsync(port).ConfigureAwait(false))
                    {
                        DebugLog.Add("TRANS", "本地 LLM 服务就绪: 端口 " + port);
                        return true;
                    }
                }
                StopServer();
                return false;
            }
            catch (Exception e) { Plugin.LogOnce("local.llama.start", e); StopServer(); return false; }
            finally { LlamaGate.Release(); }
        }

        private static async Task<bool> HealthAsync(int port)
        {
            try
            {
                using (var cts = new CancellationTokenSource(1200))
                using (var resp = await LocalHttp.GetAsync("http://127.0.0.1:" + port + "/health", cts.Token).ConfigureAwait(false))
                    return resp.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        public static async Task<string> ChatAsync(string sys, string user, int maxTokens, float temperature)
        {
            try
            {
                if (!LlamaAvailable()) return null;
                var cfg = Plugin.Store.Config;
                string model = ResolveLlmModelPath(cfg);
                if (string.IsNullOrEmpty(model)) return null;
                if (!await EnsureServerAsync(model).ConfigureAwait(false)) return null;
                int port = _llamaPort;
                if (port <= 0) return null;
                var body = new JObject
                {
                    ["model"] = "local",
                    ["temperature"] = temperature,
                    ["max_tokens"] = Math.Max(64, maxTokens),
                    ["messages"] = new JArray
                    {
                        new JObject { ["role"] = "system", ["content"] = sys ?? "" },
                        new JObject { ["role"] = "user", ["content"] = user ?? "" }
                    }
                };
                string json = body.ToString(Formatting.None);
                using (var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/v1/chat/completions"))
                {
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180)))
                    using (var resp = await LocalHttp.SendAsync(req, cts.Token).ConfigureAwait(false))
                    {
                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            DebugLog.Add("LLM", "本地 LLM 请求失败 HTTP " + (int)resp.StatusCode);
                            return null;
                        }
                        var jo = JObject.Parse(text);
                        var t = jo.SelectToken("choices[0].message.content");
                        string s = t != null && t.Type != JTokenType.Null ? t.ToString().Trim() : "";
                        if (s.Length > 0) DebugLog.Add("LLM", "本地模型返回内容（" + s.Length + " 字）");
                        return s.Length > 0 ? s : null;
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("local.llama.chat", e); return null; }
        }

        private static string Shorten(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }
    }
}
