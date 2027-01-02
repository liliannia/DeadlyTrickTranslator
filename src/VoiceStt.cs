using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Server.Game;
using UnityEngine;
using UnityEngine.Networking;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 语音识别（STT）运行器：
    /// 1) 本机麦克风：开启「识别我自己的语音」时录音，识别文本交给翻译模块（LLM 校准 → 翻译 → 自动发送）；
    /// 2) 其他玩家语音：由 VoiceSttTaps 按玩家分流录音后放入队列，识别后交给翻译模块译为母语并标注说话玩家；
    /// 3) 统一调度：并发上限 + 失败退避重试（429/5xx/网络错误），多人同时说话时不会瞬时打爆 STT 接口。
    /// </summary>
    internal sealed class VoiceSttRunner : MonoBehaviour
    {
        public static VoiceSttRunner Instance;
        private AudioClip _clip;
        private bool _recording;
        private float _nextTryAt;
        private float _speechStart = -1f;
        private float _lastVoiceAt = -1f;
        private int _sampleRate = 16000;
        private const int MaxClipSeconds = 10;
        private bool _lastOwnEnabled;
        private float _noiseFloorMic = 0.002f;
        private bool _micErrorLogged;

        private void Awake() { Instance = this; }
        private void OnDestroy() { Instance = null; StopRecord(); }

        private void StopRecord()
        {
            try { if (_recording) Microphone.End(null); } catch { }
            _recording = false;
            _clip = null;
        }

        public struct PendingVoice
        {
            public byte[] Wav;
            public int Pid;
            public string Name;
            public bool IsOwn;
            public long Seq;
            public float At;
        }
        private static readonly System.Collections.Concurrent.ConcurrentQueue<PendingVoice> _pending = new System.Collections.Concurrent.ConcurrentQueue<PendingVoice>();
        private static long _seq;
        private int _activeJobs; // 主线程维护：正在进行的 STT 请求数
        private const int MaxQueueWarn = 24;

        public static void EnqueueUpload(byte[] wav, int pid, string name, bool isOwn)
        {
            if (wav == null || wav.Length < 1000) return;
            long seq = Interlocked.Increment(ref _seq);
            _pending.Enqueue(new PendingVoice { Wav = wav, Pid = pid, Name = name ?? "", IsOwn = isOwn, Seq = seq, At = Time.realtimeSinceStartup });
        }

        /// <summary>把任意采样率的单声道 float 缓冲重采样成 16k PCM WAV。</summary>
        public static byte[] EncodeWavResampled(List<float> buf, int srcRate, int dstRate)
        {
            try
            {
                if (buf == null || buf.Count < dstRate / 4) return null;
                int n = Mathf.Max(1, (int)((long)buf.Count * dstRate / Mathf.Max(1, srcRate)));
                if (n > dstRate * 15) n = dstRate * 15;
                var o = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float pos = (float)i * srcRate / dstRate;
                    int i0 = Mathf.Clamp((int)pos, 0, buf.Count - 1);
                    int i1 = Mathf.Min(i0 + 1, buf.Count - 1);
                    float frac = pos - i0;
                    o[i] = buf[i0] * (1f - frac) + buf[i1] * frac;
                }
                return Pcm16Wav(o, dstRate);
            }
            catch { return null; }
        }

        private static byte[] Pcm16Wav(float[] data, int rate)
        {
            using (var ms = new System.IO.MemoryStream())
            using (var bw = new System.IO.BinaryWriter(ms))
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

        private IEnumerator CoProcess(PendingVoice pv)
        {
            try
            {
                var cfgNow = Plugin.Store != null ? Plugin.Store.Config : null;
                var stt = cfgNow != null ? cfgNow.Stt : null;
                if (stt == null || !stt.Enabled) yield break;
                string baseUrl = (stt.BaseUrl ?? "").Trim().TrimEnd('/');
                if (baseUrl.Length == 0) baseUrl = "https://api.siliconflow.cn/v1";
                string url = baseUrl + "/audio/transcriptions";
                string model = string.IsNullOrWhiteSpace(stt.Model) ? "FunAudioLLM/SenseVoiceSmall" : stt.Model.Trim();
                bool fastMode = cfgNow != null && cfgNow.Translate != null && cfgNow.Translate.FastMode;
                int maxRetries = fastMode ? 0 : Mathf.Clamp(stt.MaxRetries, 0, 4);
                string lowerBase = baseUrl.ToLowerInvariant();
                bool sponsoredStt;
                var sttKeys = DeveloperKeys.GetSttKeys(stt, cfgNow.Translate, baseUrl, model, out sponsoredStt);
                bool cloudConfigured = sttKeys.Count > 0 || lowerBase.Contains("localhost") || lowerBase.Contains("127.0.0.1");

                bool success = false;
                string recognized = "";
                long lastCode = 0;
                string lastErr = "";
                int keyAttempts = sttKeys.Count > 0 ? Math.Min(sttKeys.Count, fastMode ? 2 : 3) : 1;
                int totalAttempts = Math.Max(keyAttempts, maxRetries + 1);
                if (fastMode) totalAttempts = Math.Min(totalAttempts, 2);
                // 正常模式也最多 3 次，避免 5 个 Key 全失效/网络超时时串行等待过久；失效 Key 已进入冷却会被自动跳过
                totalAttempts = Math.Min(totalAttempts, 3);
                for (int attempt = 0; cloudConfigured && attempt < totalAttempts; attempt++)
                {
                    if (attempt > 0 && (sttKeys.Count <= 1 || attempt % sttKeys.Count == 0))
                    {
                        if (fastMode) yield return new WaitForSecondsRealtime(0.15f);
                        else
                        {
                            int cycle = attempt / Math.Max(1, sttKeys.Count) + 1;
                            float delay = 0.8f * cycle * cycle;
                            yield return new WaitForSecondsRealtime(delay);
                        }
                    }
                    UnityWebRequest req = null;
                    long code = 0;
                    string err = "";
                    string key = sttKeys.Count > 0 ? sttKeys[attempt % sttKeys.Count] : "";
                    try
                    {
                        var form = new List<IMultipartFormSection>
                        {
                            new MultipartFormFileSection("file", pv.Wav, "voice.wav", "audio/wav"),
                            new MultipartFormDataSection("model", model)
                        };
                        if (!string.IsNullOrWhiteSpace(stt.Language)) form.Add(new MultipartFormDataSection("language", stt.Language.Trim()));
                        req = UnityWebRequest.Post(url, form);
                        if (!string.IsNullOrWhiteSpace(key)) req.SetRequestHeader("Authorization", "Bearer " + key);
                        req.timeout = 12;
                    }
                    catch (Exception e) { err = e.Message; }

                    if (req != null)
                    {
                        yield return req.SendWebRequest();
                        try
                        {
                            code = req.responseCode;
                            if (req.result == UnityWebRequest.Result.Success)
                            {
                                string txt = req.downloadHandler != null ? req.downloadHandler.text : "";
                                string rec = "";
                                try { var jo = Newtonsoft.Json.Linq.JObject.Parse(txt); var t = jo["text"]; if (t != null) rec = t.ToString(); }
                                catch { rec = txt; }
                                rec = (rec ?? "").Trim().Trim('"', '。');
                                if (rec.Length > 0) recognized = rec;
                                success = true;
                                if (!string.IsNullOrWhiteSpace(key)) DeveloperKeys.MarkSuccess(key);
                            }
                            else
                            {
                                err = req.error ?? ("HTTP " + code);
                                if (!string.IsNullOrWhiteSpace(key)) DeveloperKeys.MarkFailure(key, (int)code);
                            }
                        }
                        catch (Exception e) { err = e.Message; }
                        finally { try { req.Dispose(); } catch { } }
                    }

                    if (success) break;
                    lastCode = code;
                    lastErr = err;
                    // 4xx（除 401/403/429 外）通常重试/换 Key 无意义；401/403 换下一个赞助 Key
                    bool retryable = code == 0 || code == 429 || code == 401 || code == 403 || code >= 500;
                    if (!retryable) break;
                }

                if (!success)
                {
                    if (stt.LogErrors && cloudConfigured)
                        DebugLog.Add("STT", "云端识别失败(seq=" + pv.Seq + "): " + (lastCode > 0 ? "HTTP " + lastCode + " " : "") + Shorten(lastErr, 80));
                    // 云端未配置或失败 → 回退本地 Whisper 模型
                    if (LocalModels.WhisperAvailable())
                    {
                        DebugLog.Add("STT", cloudConfigured ? "云端 STT 失败，回退本地 Whisper 模型" : "云端 STT 未配置，使用本地 Whisper 模型");
                        var task = LocalModels.TranscribeAsync(pv.Wav, stt.Language);
                        while (!task.IsCompleted) yield return null;
                        if (!task.IsFaulted && !string.IsNullOrEmpty(task.Result))
                        {
                            recognized = task.Result;
                            success = true;
                        }
                    }
                }
                if (!success)
                {
                    if (stt.LogErrors) DebugLog.Add("STT", "识别失败(seq=" + pv.Seq + ")，且本地语音模型不可用");
                    yield break;
                }
                if (!string.IsNullOrEmpty(recognized))
                {
                    try
                    {
                        if (pv.IsOwn) Translation.OnOwnVoiceRecognized(recognized);
                        else Translation.OnVoiceRecognized(pv.Pid, pv.Name, recognized);
                    }
                    catch (Exception e) { Plugin.LogOnce("stt.deliver", e); }
                }
            }
            finally
            {
                _activeJobs = Mathf.Max(0, _activeJobs - 1);
            }
        }

        private static string Shorten(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        private void Update()
        {
            try
            {
                try { SttTaps.Tick(); } catch { }
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                var stt = cfg != null ? cfg.Stt : null;

                // STT 统一调度：并发上限 + 先进先出
                if (stt != null && stt.Enabled)
                {
                    if (_pending.Count >= MaxQueueWarn) { /* 队列堆积时仍然继续调度，仅避免日志刷屏 */ }
                    int maxConc = Mathf.Clamp(stt.MaxConcurrent > 0 ? stt.MaxConcurrent : 2, 1, 6);
                    PendingVoice pv;
                    while (_activeJobs < maxConc && _pending.TryDequeue(out pv))
                    {
                        _activeJobs++;
                        StartCoroutine(CoProcess(pv));
                    }
                }

                if (cfg == null || stt == null || !stt.Enabled)
                {
                    if (_recording) StopRecord();
                    return;
                }
                // 本机语音识别条件：勾选自己的语音翻译 + 已开启翻译 + 发送翻译开启 + 未勾选原文直发
                // 未开启翻译或勾选“原文直发”时不做语音识别、翻译或发送
                bool ownEnabled = cfg.Translate != null && cfg.Translate.TranslateOwnVoice
                    && cfg.Translate.Enabled && cfg.Translate.TranslateOutgoing && !cfg.Translate.SendOriginal;
                if (ownEnabled != _lastOwnEnabled)
                {
                    _lastOwnEnabled = ownEnabled;
                    DebugLog.Add("STT", ownEnabled ? "本机语音识别已启用（翻译开启、未勾选原文直发）" : "本机语音识别已停用（未开启翻译 / 关闭发送翻译 / 已勾选原文直发）");
                }
                bool cloudStt = !string.IsNullOrWhiteSpace(stt.ApiKey)
                    || DeveloperKeys.HasSponsoredStt(stt, cfg.Translate, stt.BaseUrl, stt.Model)
                    || (!string.IsNullOrEmpty(stt.BaseUrl) && (stt.BaseUrl.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0 || stt.BaseUrl.IndexOf("127.0.0.1", StringComparison.Ordinal) >= 0));
                bool localStt = LocalModels.WhisperAvailable();
                if (!ownEnabled || (!cloudStt && !localStt))
                {
                    if (_recording) StopRecord();
                    return;
                }
                if (!Application.isFocused) { if (_recording) StopRecord(); return; }
                if (Time.realtimeSinceStartup < _nextTryAt) return;
                var room = GameRoom.Instance;
                if (room == null) return;
                if (!_recording)
                {
                    if (Microphone.devices == null || Microphone.devices.Length == 0)
                    {
                        if (!_micErrorLogged) { _micErrorLogged = true; DebugLog.Add("STT", "未检测到麦克风设备"); }
                        _nextTryAt = Time.realtimeSinceStartup + 5f; return;
                    }
                    try
                    {
                        _sampleRate = Mathf.Clamp(stt.SampleRate > 0 ? stt.SampleRate : 16000, 8000, 48000);
                        _clip = Microphone.Start(null, true, MaxClipSeconds, _sampleRate);
                        if (_clip == null) { _nextTryAt = Time.realtimeSinceStartup + 3f; return; }
                        _recording = true;
                        _speechStart = -1f;
                        _lastVoiceAt = -1f;
                        _noiseFloorMic = 0.002f;
                        DebugLog.Add("STT", "麦克风开始录音：" + Microphone.devices[0] + " @ " + _sampleRate + "Hz");
                    }
                    catch (Exception e) { _nextTryAt = Time.realtimeSinceStartup + 5f; Plugin.LogOnce("stt.start", e); }
                    return;
                }
                int pos = 0;
                try { pos = Microphone.GetPosition(null); } catch { }
                var buf = new float[3200];
                int start = (pos - buf.Length + _clip.samples) % _clip.samples;
                // 环绕安全读取最近 0.2s 采样
                if (start + buf.Length <= _clip.samples)
                {
                    _clip.GetData(buf, start);
                }
                else
                {
                    int first = _clip.samples - start;
                    var p1 = new float[first];
                    _clip.GetData(p1, start);
                    Array.Copy(p1, 0, buf, 0, first);
                    int restLen = buf.Length - first;
                    var p2 = new float[restLen];
                    _clip.GetData(p2, 0);
                    Array.Copy(p2, 0, buf, first, restLen);
                }
                float sum = 0f;
                for (int i = 0; i < buf.Length; i++) sum += buf[i] * buf[i];
                float rms = Mathf.Sqrt(sum / buf.Length);
                float now = Time.realtimeSinceStartup;
                float thr = stt.SilenceThreshold > 0f ? stt.SilenceThreshold : 0.02f;
                if (_speechStart < 0f) _noiseFloorMic = Mathf.Lerp(_noiseFloorMic, rms, 0.05f);
                float effThr = Mathf.Max(thr * 0.3f, _noiseFloorMic * 3f);
                if (rms > effThr)
                {
                    if (_speechStart < 0f)
                    {
                        _speechStart = now;
                        DebugLog.Add("STT", "检测到本机语音（rms=" + rms.ToString("0.000") + "）");
                    }
                    _lastVoiceAt = now;
                }
                else if (_speechStart >= 0f && now - _lastVoiceAt > (stt.SilenceSeconds > 0f ? stt.SilenceSeconds : 1.0f))
                {
                    int total = _clip.samples;
                    int endSample = pos;
                    int startSample = (endSample - Mathf.Min(total, Mathf.CeilToInt((now - _speechStart + 0.4f) * _sampleRate))) % total;
                    if (startSample < 0) startSample += total;
                    _speechStart = -1f;
                    _lastVoiceAt = -1f;
                    QueueMicSegment(startSample, endSample, stt);
                }
            }
            catch (Exception e) { Plugin.LogOnce("stt.update", e); }
        }

        private void QueueMicSegment(int startSample, int endSample, SttConfig stt)
        {
            byte[] wav = null;
            try { wav = BuildWav(_clip, startSample, endSample, _sampleRate); } catch { }
            if (wav == null || wav.Length < 2000) return;
            DebugLog.Add("STT", "本机语音分段入队：" + (wav.Length / 1024) + " KB");
            EnqueueUpload(wav, 0, "", true);
        }

        /// <summary>把 AudioClip 的 [start,end) 片段（环绕安全）转成 16bit 单声道 PCM WAV。</summary>
        private static byte[] BuildWav(AudioClip clip, int start, int end, int sampleRate)
        {
            int total = clip.samples;
            if (total <= 0) return null;
            int len = end >= start ? end - start : (total - start + end);
            if (len <= 800) return null;
            if (len > sampleRate * MaxClipSeconds) len = sampleRate * MaxClipSeconds;
            var data = new float[len];
            var part = new float[len];
            int first = Mathf.Min(len, total - start);
            clip.GetData(part, start);
            Array.Copy(part, 0, data, 0, first);
            if (first < len) { var rest = new float[len - first]; clip.GetData(rest, 0); Array.Copy(rest, 0, data, first, len - first); }
            using (var ms = new System.IO.MemoryStream())
            using (var bw = new System.IO.BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + len * 2);
                bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(len * 2);
                for (int i = 0; i < len; i++)
                {
                    float v = Mathf.Clamp(data[i], -1f, 1f);
                    bw.Write((short)(v * 32000f));
                }
                bw.Flush();
                return ms.ToArray();
            }
        }
    }
}
