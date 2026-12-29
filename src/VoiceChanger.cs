using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 变声器：只处理通过 Dissonance 管线“发给其他玩家听”的语音，不改动本机麦克风原始录制（语音识别 STT 仍用原始音频）。
    /// - 内置简易变声：少女 / 萝莉 / 正太 / 大叔 / 御姐（音高变换 + 简易 EQ）。
    /// - RVC 变声：启用后自动随 mod 启动配置的 RVC 服务；把音频分块 POST 给本地 RVC HTTP 桥接服务并把返回音频写回发送管线。
    /// </summary>
    internal static class VoiceChanger
    {
        public sealed class Preset
        {
            public string Key, Zh, En;
            public float Semitones, LowGain, HighGain;
            public Preset(string key, string zh, string en, float semitones, float lowGain, float highGain)
            {
                Key = key; Zh = zh; En = en; Semitones = semitones; LowGain = lowGain; HighGain = highGain;
            }
        }

        public static readonly Preset[] Presets =
        {
            new Preset("girl",   "少女", "Girl",   3.0f, -0.05f, 0.35f),
            new Preset("loli",   "萝莉", "Loli",   6.0f, -0.25f, 0.60f),
            new Preset("shota",  "正太", "Shota",  4.0f, -0.10f, 0.20f),
            new Preset("uncle",  "大叔", "Uncle", -4.0f,  0.45f, -0.35f),
            new Preset("mature", "御姐", "Mature",-1.5f,  0.20f, 0.05f),
        };

        public static Preset FindPreset(string key)
        {
            if (!string.IsNullOrWhiteSpace(key))
                foreach (var p in Presets)
                    if (string.Equals(p.Key, key.Trim(), StringComparison.OrdinalIgnoreCase)) return p;
            return Presets[0];
        }

        // ───────────────────────── 简易变声 DSP（音高变换 + 简易 EQ） ─────────────────────────

        private static float[] _ring;
        private static int _ringMask;
        private static int _writePos;
        private static double _phase;
        private static int _ringRate;
        private static string _ringSig;
        private static float _lowState, _highLp;

        private static float ReadRing(double delay)
        {
            int size = _ringMask + 1;
            double idx = _writePos - 1 - delay;
            while (idx < 0) idx += size;
            while (idx >= size) idx -= size;
            int i0 = (int)idx;
            float frac = (float)(idx - i0);
            i0 &= _ringMask;
            int i1 = (i0 + 1) & _ringMask;
            return _ring[i0] * (1f - frac) + _ring[i1] * frac;
        }

        private static void ApplySimple(float[] frame, int sampleRate, ModConfig cfg)
        {
            var preset = FindPreset(cfg.VoiceChangerPreset);
            float semis = preset.Semitones + cfg.VoiceChangerPitchOffset;
            string sig = preset.Key + "|" + cfg.VoiceChangerPitchOffset.ToString("0.00") + "|" + sampleRate;
            int W = Math.Max(32, (int)(sampleRate * 0.030f));
            if (_ring == null || _ringSig != sig)
            {
                int size = 1;
                while (size < W * 2 + 2048) size <<= 1;
                _ring = new float[size];
                _ringMask = size - 1;
                _writePos = 0;
                _phase = 0;
                _ringRate = sampleRate;
                _ringSig = sig;
                _lowState = 0;
                _highLp = 0;
            }

            float ratio = (float)Math.Pow(2.0, semis / 12.0);
            float step = (ratio - 1f) / W;
            float alphaLow = 1f - (float)Math.Exp(-2.0 * Math.PI * 250.0 / sampleRate);
            float alphaHigh = 1f - (float)Math.Exp(-2.0 * Math.PI * 3200.0 / sampleRate);
            bool noPitch = Math.Abs(ratio - 1f) < 0.001f;

            for (int i = 0; i < frame.Length; i++)
            {
                float x = frame[i];
                _ring[_writePos] = x;
                _writePos = (_writePos + 1) & _ringMask;

                float y;
                if (noPitch)
                {
                    y = x;
                }
                else
                {
                    double ph = _phase;
                    double ph2 = ph + 0.5; if (ph2 >= 1.0) ph2 -= 1.0;
                    float r1 = ReadRing(W * (1.0 - ph));
                    float r2 = ReadRing(W * (1.0 - ph2));
                    // 升余弦交叉淡化，避免线性权重在跳变处产生“咔哒/杂音”
                    float w1 = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * ph);
                    y = r1 * w1 + r2 * (1f - w1);
                    _phase += step;
                    if (_phase >= 1.0) _phase -= 1.0;
                    else if (_phase < 0.0) _phase += 1.0;
                }

                _lowState += alphaLow * (y - _lowState);
                _highLp += alphaHigh * (y - _highLp);
                float low = _lowState;
                float high = y - _highLp;
                float mid = y - low - high;
                y = mid + low * (1f + preset.LowGain) + high * (1f + preset.HighGain);
                frame[i] = Mathf.Clamp(y, -1f, 1f);
            }
        }

        // ───────────────────────── RVC 流式桥接 ─────────────────────────

        private static readonly object RvcLock = new object();
        private static readonly List<float> RvcIn = new List<float>();
        private static readonly Queue<float> RvcOut = new Queue<float>();
        private static readonly ConcurrentQueue<float[]> RvcJobs = new ConcurrentQueue<float[]>();
        private static volatile bool _rvcWorkerStarted;
        private static volatile bool _shutdown;
        private static volatile int _lastRate = 48000;
        private static volatile bool _rvcSuccessLogged;
        private static readonly HttpClient RvcHttp = CreateRvcHttp();

        private static HttpClient CreateRvcHttp()
        {
            try { return new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; }
            catch { return new HttpClient(); }
        }

        public static volatile string RvcLastError = "";

        /// <summary>在 Dissonance 发送管线（SendSamplesToSubscribers Prefix）音频线程调用：frame 为即将发送给其他玩家的 PCM（单声道 float）。</summary>
        public static void ProcessFrame(float[] frame, int sampleRate)
        {
            if (frame == null || frame.Length == 0) return;
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                bool vc = cfg != null && cfg.VoiceChangerEnabled;
                if (sampleRate <= 0) sampleRate = 48000;
                _lastRate = sampleRate;

                if (vc)
                {
                    bool handled = false;
                    if (cfg.RvcEnabled)
                    {
                        EnsureRvcWorker();
                        lock (RvcLock)
                        {
                            // 输入分块（0.5 秒一块）
                            RvcIn.AddRange(frame);
                            int chunkSize = Math.Max(4096, (int)(sampleRate * 0.5f));
                            while (RvcIn.Count >= chunkSize && RvcJobs.Count < 4)
                            {
                                var chunk = new float[chunkSize];
                                RvcIn.CopyTo(0, chunk, 0, chunkSize);
                                RvcIn.RemoveRange(0, chunkSize);
                                RvcJobs.Enqueue(chunk);
                            }
                            int maxIn = sampleRate * 3;
                            if (RvcIn.Count > maxIn) RvcIn.RemoveRange(0, RvcIn.Count - maxIn);

                            // 输出已转换数据；没有则用简易变声兜底，避免完全无声
                            if (RvcOut.Count > 0)
                            {
                                int n = Math.Min(frame.Length, RvcOut.Count);
                                for (int i = 0; i < n; i++) frame[i] = RvcOut.Dequeue();
                                for (int i = n; i < frame.Length; i++) frame[i] = 0f;
                                handled = true;
                            }
                        }
                    }
                    if (!handled) ApplySimple(frame, sampleRate, cfg);
                }

                // 音乐播放给其他玩家：混入发送帧（不受变声器开关/变声处理影响）
                MusicPlayer.MixIntoFrame(frame, sampleRate);
            }
            catch { }
        }

        private static void EnsureRvcWorker()
        {
            if (_rvcWorkerStarted) return;
            lock (RvcLock)
            {
                if (_rvcWorkerStarted) return;
                _rvcWorkerStarted = true;
            }
            Task.Run(RvcWorkerLoop);
        }

        private static async Task RvcWorkerLoop()
        {
            while (!_shutdown)
            {
                try
                {
                    float[] chunk;
                    if (!RvcJobs.TryDequeue(out chunk))
                    {
                        await Task.Delay(60).ConfigureAwait(false);
                        continue;
                    }
                    await ConvertChunkAsync(chunk).ConfigureAwait(false);
                }
                catch (Exception e) { Plugin.LogOnce("rvc.worker", e); }
            }
        }

        private static async Task ConvertChunkAsync(float[] chunk)
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || !cfg.VoiceChangerEnabled || !cfg.RvcEnabled) return;
                int rate = _lastRate > 0 ? _lastRate : 48000;
                byte[] wav = EncodeWav16(chunk, rate);
                if (wav == null || wav.Length < 100) return;

                string baseUrl = string.IsNullOrWhiteSpace(cfg.RvcApiUrl) ? "http://127.0.0.1:7810" : cfg.RvcApiUrl.Trim();
                string path = string.IsNullOrWhiteSpace(cfg.RvcApiPath) ? "/rvc/convert" : cfg.RvcApiPath.Trim();
                if (!path.StartsWith("/")) path = "/" + path;
                string url = baseUrl.TrimEnd('/') + path;

                using (var form = new MultipartFormDataContent())
                {
                    var audioContent = new ByteArrayContent(wav);
                    audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                    audioContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"audio\"", FileName = "\"input.wav\"" };
                    form.Add(audioContent);
                    AddField(form, "model", ResolveRvcFile(cfg.RvcModel, ".pth"));
                    AddField(form, "index", ResolveRvcFile(cfg.RvcIndex, ".index"));
                    AddField(form, "pitch", cfg.RvcPitch.ToString());
                    AddField(form, "index_rate", cfg.RvcIndexRate.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    AddField(form, "method", string.IsNullOrWhiteSpace(cfg.RvcMethod) ? "rmvpe" : cfg.RvcMethod.Trim());
                    AddField(form, "sample_rate", rate.ToString());

                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Content = form;
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                        using (var resp = await RvcHttp.SendAsync(req, cts.Token).ConfigureAwait(false))
                        {
                            byte[] body = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            if (!resp.IsSuccessStatusCode)
                            {
                                RvcLastError = "HTTP " + (int)resp.StatusCode;
                                return;
                            }
                            byte[] outWav = body;
                            string ct = resp.Content.Headers.ContentType != null ? resp.Content.Headers.ContentType.MediaType : "";
                            if ((ct != null && ct.Contains("json")) || (body.Length > 0 && body[0] == (byte)'{'))
                            {
                                try
                                {
                                    var jo = JObject.Parse(Encoding.UTF8.GetString(body));
                                    string b64 = jo["audio_base64"] != null ? jo["audio_base64"].ToString() : (jo["audio"] != null ? jo["audio"].ToString() : "");
                                    if (!string.IsNullOrEmpty(b64)) outWav = Convert.FromBase64String(b64);
                                    else outWav = null;
                                }
                                catch { outWav = null; }
                            }
                            if (outWav == null || outWav.Length < 44) return;
                            float[] samples = DecodeWav(outWav, rate);
                            if (samples == null || samples.Length == 0) return;
                            lock (RvcLock)
                            {
                                int cap = rate * 6;
                                for (int i = 0; i < samples.Length; i++)
                                {
                                    if (RvcOut.Count >= cap) RvcOut.Dequeue();
                                    RvcOut.Enqueue(samples[i]);
                                }
                            }
                            RvcLastError = "";
                            if (!_rvcSuccessLogged)
                            {
                                _rvcSuccessLogged = true;
                                DebugLog.Add("VOICE", "RVC 转换成功，输出 " + samples.Length + " 采样");
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                RvcLastError = e.Message;
                Plugin.LogOnce("rvc.convert", e);
            }
        }

        private static void AddField(MultipartFormDataContent form, string name, string value)
        {
            var sc = new StringContent(value ?? "", Encoding.UTF8);
            sc.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
            form.Add(sc);
        }

        private static string ResolveRvcFile(string name, string ext)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name)) return "";
                string p = Path.IsPathRooted(name) ? name : Path.Combine(LocalModels.ModelsDir, "rvc", name.Trim());
                return File.Exists(p) ? p : name.Trim();
            }
            catch { return name ?? ""; }
        }

        // ───────────────────────── WAV 编解码 ─────────────────────────

        private static byte[] EncodeWav16(float[] data, int rate)
        {
            try
            {
                using (var ms = new MemoryStream())
                using (var bw = new BinaryWriter(ms))
                {
                    int len = data.Length;
                    bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                    bw.Write(36 + len * 2);
                    bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                    bw.Write(16);
                    bw.Write((short)1);
                    bw.Write((short)1);
                    bw.Write(rate);
                    bw.Write(rate * 2);
                    bw.Write((short)2);
                    bw.Write((short)16);
                    bw.Write(Encoding.ASCII.GetBytes("data"));
                    bw.Write(len * 2);
                    for (int i = 0; i < len; i++) bw.Write((short)(Mathf.Clamp(data[i], -1f, 1f) * 32000f));
                    bw.Flush();
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static float[] DecodeWav(byte[] wav, int dstRate)
        {
            try
            {
                if (wav == null || wav.Length < 44) return null;
                int pos = 12;
                int fmt = 1, channels = 1, rate = 48000, bits = 16;
                int dataPos = -1, dataLen = 0;
                while (pos + 8 <= wav.Length)
                {
                    string id = Encoding.ASCII.GetString(wav, pos, 4);
                    int len = BitConverter.ToInt32(wav, pos + 4);
                    int body = pos + 8;
                    if (id == "fmt ")
                    {
                        fmt = BitConverter.ToInt16(wav, body);
                        channels = Math.Max(1, (int)BitConverter.ToInt16(wav, body + 2));
                        rate = BitConverter.ToInt32(wav, body + 4);
                        bits = BitConverter.ToInt16(wav, body + 14);
                    }
                    else if (id == "data")
                    {
                        dataPos = body;
                        dataLen = Math.Min(len, wav.Length - body);
                        break;
                    }
                    pos = body + len + (len & 1);
                }
                if (dataPos < 0 || dataLen <= 0 || rate <= 0) return null;
                int bytesPerSample = Math.Max(1, bits / 8);
                int frameBytes = bytesPerSample * channels;
                if (frameBytes <= 0) return null;
                int frames = dataLen / frameBytes;
                var mono = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    float sum = 0f;
                    for (int c = 0; c < channels; c++)
                    {
                        int p = dataPos + i * frameBytes + c * bytesPerSample;
                        float v;
                        if (fmt == 3)
                        {
                            if (bits == 32) v = BitConverter.ToSingle(wav, p);
                            else v = 0f;
                        }
                        else if (bits == 16) v = BitConverter.ToInt16(wav, p) / 32768f;
                        else if (bits == 24)
                        {
                            int b0 = wav[p], b1 = wav[p + 1], b2 = wav[p + 2];
                            int s = b0 | (b1 << 8) | (b2 << 16);
                            if ((s & 0x800000) != 0) s |= unchecked((int)0xFF000000);
                            v = s / 8388608f;
                        }
                        else if (bits == 8) v = (wav[p] - 128) / 128f;
                        else v = 0f;
                        sum += v;
                    }
                    mono[i] = sum / channels;
                }
                if (rate == dstRate) return mono;
                int n = Math.Max(1, (int)((long)frames * dstRate / rate));
                var output = new float[n];
                for (int i = 0; i < n; i++)
                {
                    double src = (double)i * rate / dstRate;
                    int i0 = Math.Min(frames - 1, (int)src);
                    int i1 = Math.Min(frames - 1, i0 + 1);
                    float t = (float)(src - i0);
                    output[i] = mono[i0] * (1f - t) + mono[i1] * t;
                }
                return output;
            }
            catch { return null; }
        }

        // ───────────────────────── 自动启动 / 状态 / 配置文件 ─────────────────────────

        private static Process _rvcProc;
        private static string _rvcLaunchedPath;
        private static float _lastStartAttempt;

        public static bool RvcProcessRunning
        {
            get { try { return _rvcProc != null && !_rvcProc.HasExited; } catch { return false; } }
        }

        public static string DefaultRvcDir => Path.Combine(LocalModels.ModelsDir, "rvc");
        public static string DefaultRvcStartBat => Path.Combine(DefaultRvcDir, "start_rvc.bat");

        public static string ResolveRvcLaunchPath(ModConfig cfg)
        {
            try
            {
                string p = cfg != null ? (cfg.RvcLaunchPath ?? "").Trim().Trim('"') : "";
                if (string.IsNullOrEmpty(p)) p = DefaultRvcStartBat;
                if (!Path.IsPathRooted(p))
                {
                    string cand = Path.Combine(LocalModels.ModRoot, p);
                    if (File.Exists(cand) || Directory.Exists(cand)) p = cand;
                    else
                    {
                        cand = Path.Combine(DefaultRvcDir, p);
                        if (File.Exists(cand) || Directory.Exists(cand)) p = cand;
                    }
                }
                if (Directory.Exists(p))
                {
                    foreach (var name in new[] { "start_rvc.bat", "start_rvc.cmd", "start_rvc.exe" })
                    {
                        string f = Path.Combine(p, name);
                        if (File.Exists(f)) return f;
                    }
                }
                return p;
            }
            catch { return cfg != null ? cfg.RvcLaunchPath : ""; }
        }

        public static void Tick()
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null) return;
                if (cfg.RvcEnabled && cfg.RvcAutoStart)
                {
                    if (RvcProcessRunning) return;
                    if (Time.realtimeSinceStartup - _lastStartAttempt < 5f) return;
                    _lastStartAttempt = Time.realtimeSinceStartup;
                    string path = ResolveRvcLaunchPath(cfg);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    string args = cfg.RvcLaunchArgs ?? "";
                    ProcessStartInfo psi;
                    if (ext == ".bat" || ext == ".cmd")
                    {
                        psi = new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = "/c \"\"" + path + "\" " + args + "\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = Path.GetDirectoryName(path) ?? LocalModels.ModRoot
                        };
                    }
                    else
                    {
                        psi = new ProcessStartInfo
                        {
                            FileName = path,
                            Arguments = args,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = Path.GetDirectoryName(path) ?? LocalModels.ModRoot
                        };
                    }
                    try
                    {
                        _rvcProc = Process.Start(psi);
                        _rvcLaunchedPath = path;
                        DebugLog.Add("VOICE", "已自动启动 RVC: " + path);
                    }
                    catch (Exception e) { RvcLastError = "启动失败: " + e.Message; Plugin.LogOnce("rvc.start", e); }
                }
                else if (!cfg.RvcEnabled && _rvcProc != null)
                {
                    try { if (!_rvcProc.HasExited) _rvcProc.Kill(); } catch { }
                    try { _rvcProc.Dispose(); } catch { }
                    _rvcProc = null;
                    DebugLog.Add("VOICE", "RVC 已停用，停止自动启动的进程");
                }
            }
            catch (Exception e) { Plugin.LogOnce("rvc.tick", e); }
        }

        public static void Shutdown()
        {
            _shutdown = true;
            try
            {
                if (_rvcProc != null)
                {
                    try { if (!_rvcProc.HasExited) _rvcProc.Kill(); } catch { }
                    try { _rvcProc.Dispose(); } catch { }
                }
            }
            catch { }
            _rvcProc = null;
        }

        /// <summary>生成简易 RVC 配置文件（rvc_config.json）、桥接说明（README_rvc.txt）与启动脚本模板（start_rvc.bat）。</summary>
        public static string GenerateRvcConfigFiles(ModConfig cfg)
        {
            try
            {
                string dir = DefaultRvcDir;
                Directory.CreateDirectory(dir);
                var snap = new
                {
                    RvcEnabled = cfg.RvcEnabled,
                    RvcAutoStart = cfg.RvcAutoStart,
                    RvcApiUrl = cfg.RvcApiUrl,
                    RvcApiPath = cfg.RvcApiPath,
                    RvcLaunchPath = cfg.RvcLaunchPath,
                    RvcLaunchArgs = cfg.RvcLaunchArgs,
                    RvcModel = cfg.RvcModel,
                    RvcIndex = cfg.RvcIndex,
                    RvcPitch = cfg.RvcPitch,
                    RvcIndexRate = cfg.RvcIndexRate,
                    RvcMethod = cfg.RvcMethod,
                    ModelDir = dir,
                    BridgeContract = "POST {RvcApiUrl}{RvcApiPath} multipart/form-data: audio(wav), model(.pth path), index(.index path), pitch(int), index_rate(float), method(string), sample_rate(int). Response: audio/wav bytes or JSON {\"audio_base64\":\"...\"}"
                };
                string json = JsonConvert.SerializeObject(snap, Formatting.Indented);
                File.WriteAllText(Path.Combine(dir, "rvc_config.json"), json, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "README_rvc.txt"),
                    "DeadlyTrickTranslator RVC 简易配置说明\r\n" +
                    "======================================\r\n" +
                    "1. 把 RVC 模型 (.pth) 与索引文件 (.index) 放到本目录（" + dir + "）。\r\n" +
                    "2. 在 F9「变声器」页选择模型/索引文件，并设置 RVC 服务地址（默认 http://127.0.0.1:7810/rvc/convert）。\r\n" +
                    "3. 在 F9「本地模型」页（RVC 资源区）填写下载地址可下载 RVC 模型；下载源规则与本地模型一致：简体中文优先 hf-mirror，失败回退 huggingface；其他语言使用原站。\r\n" +
                    "4. 如果您的 RVC 服务需要手动启动，把启动命令写进本目录 start_rvc.bat，勾选「启用 RVC」+「自动随 mod 启动」即可随模组自动启动；也可在 F9 中配置 RvcLaunchPath。\r\n" +
                    "5. 桥接服务协议：POST {RvcApiUrl}{RvcApiPath}，multipart/form-data 字段：\r\n" +
                    "   audio（wav 文件）、model（.pth 路径）、index（.index 路径，可空）、pitch（半音整数）、index_rate（0~1）、method（rmvpe/harvest/pm）、sample_rate。\r\n" +
                    "   响应：audio/wav 二进制，或 JSON {\"audio_base64\": \"...\"}。\r\n" +
                    "6. 变声只作用于发送给其他玩家的 Dissonance 语音管线，不影响本机语音识别（STT）使用的原始麦克风音频。\r\n",
                    Encoding.UTF8);
                string bat = Path.Combine(dir, "start_rvc.bat");
                if (!File.Exists(bat))
                {
                    File.WriteAllText(bat,
                        "@echo off\r\n" +
                        "chcp 65001 >nul\r\n" +
                        "REM 在这里填写启动您的本地 RVC HTTP 桥接服务的命令（示例见 README_rvc.txt）\r\n" +
                        "REM 例如: python rvc_bridge.py\r\n" +
                        "REM 启动后请保持窗口运行；DeadlyTrickTranslator 会把语音分块发送到 RvcApiUrl + RvcApiPath\r\n" +
                        "echo 请先编辑本文件，填入 RVC 服务的启动命令。\r\n" +
                        "pause\r\n",
                        new UTF8Encoding(false));
                }
                DebugLog.Add("VOICE", "已生成简易 RVC 配置/说明/启动脚本: " + dir);
                return dir;
            }
            catch (Exception e) { Plugin.LogOnce("rvc.genconfig", e); return ""; }
        }
    }

    // ───────────────────────── Harmony 钩子：只处理发送管线帧 ─────────────────────────

    /// <summary>由 Compat.Patches.ApplyVoiceChanger 手动挂接（目标类型是 internal，不能用 typeof 引用）。
    /// 挂在 BasePreprocessingPipeline.SendSamplesToSubscribers(float[] buffer) 的 Prefix：
    /// 该处正是预处理完成、交给编码器/订阅者之前的最终发送帧；之前挂在 PreprocessAudioFrame Postfix 时音频已先发给订阅者，修改无效且产生竞态杂音。</summary>
    internal static class VoiceChangerPatches
    {
        private static int _sampleRate;

        public static void Prefix(object __instance, float[] __0)
        {
            try
            {
                if (_sampleRate <= 0)
                {
                    int sr = 48000;
                    try
                    {
                        var p = __instance.GetType().GetProperty("OutputFormat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        var wf = p != null ? p.GetValue(__instance, null) : null;
                        var sp = wf != null ? wf.GetType().GetProperty("SampleRate") : null;
                        if (sp != null) sr = (int)sp.GetValue(wf, null);
                    }
                    catch { }
                    _sampleRate = sr > 0 ? sr : 48000;
                }
                VoiceChanger.ProcessFrame(__0, _sampleRate);
            }
            catch { }
        }
    }
}
