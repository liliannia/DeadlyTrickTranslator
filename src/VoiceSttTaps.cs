using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>挂在 Dissonance 的 VoicePlayback 游戏对象上：在 OnAudioFilterRead 里截取“该玩家”的语音 PCM（按玩家分流），
    /// 每个玩家独立 VAD：
    /// - 自适应噪声底噪阈值；
    /// - 0.35 秒预卷（不丢句首）+ 静音滞回收尾；
    /// - 连续说话达到 12 秒强制切段并保留 0.25 秒重叠继续录制（不漏句、不截断同一玩家连续发言）；
    /// - 切句后编码 WAV 交给 STT 识别 → 区分是哪位游戏内玩家在说话。</summary>
    internal sealed class SttPlaybackTap : MonoBehaviour
    {
        public string SpeakerName = "";
        public int SpeakerPid;
        private readonly List<float> _buf = new List<float>(48000 * 12);
        private readonly List<float> _preRoll = new List<float>(48000);

        private bool _active;
        private int _channels = 1;
        private int _rate = 48000;
        private int _silenceSamples;
        private int _voiceSamples;
        private float _noiseFloor = 0.003f;

        private static bool TapEnabled()
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || cfg.Stt == null || !cfg.Stt.Enabled) return false;
                if (cfg.Translate == null) return false;
                return cfg.Translate.TranslateVoiceIncoming;
            }
            catch { return false; }
        }

        private void ResetState()
        {
            _active = false;
            _buf.Clear();
            _preRoll.Clear();
            _silenceSamples = 0;
            _voiceSamples = 0;
        }

        private void FlushSegment(bool keepActive)
        {
            try
            {
                int minSamples = Mathf.Max(1, _rate / 4);
                if (_buf.Count >= minSamples && _voiceSamples >= minSamples)
                {
                    var wav = VoiceSttRunner.EncodeWavResampled(_buf, _rate, 16000);
                    if (wav != null && wav.Length > 2000)
                        VoiceSttRunner.EnqueueUpload(wav, SpeakerPid, SpeakerName, false);
                }
                if (keepActive)
                {
                    // 连续说话达到上限：保留最后 0.25s 作为下一段的重叠，避免切断句尾
                    int overlap = Mathf.Min(_buf.Count, Mathf.Max(1, _rate / 4));
                    var tail = _buf.GetRange(_buf.Count - overlap, overlap);
                    _buf.Clear();
                    _buf.AddRange(tail);
                    _voiceSamples = overlap;
                }
                else
                {
                    _buf.Clear();
                    _voiceSamples = 0;
                }
            }
            catch
            {
                _buf.Clear();
                _voiceSamples = 0;
            }
        }

        private static float FrameMaxAbs(float[] data, int frames, int channels)
        {
            int step = Mathf.Max(1, frames / 160);
            float maxAbs = 0f;
            for (int i = 0; i < frames; i += step)
            {
                float v = 0f;
                int b = i * channels;
                for (int c = 0; c < channels && b + c < data.Length; c++) v += Mathf.Abs(data[b + c]);
                float m = v / channels;
                if (m > maxAbs) maxAbs = m;
            }
            return maxAbs;
        }

        private void AppendMono(List<float> dst, float[] data, int frames, int channels)
        {
            for (int i = 0; i < frames; i++)
            {
                int b = i * channels;
                float s = 0f;
                for (int c = 0; c < channels && b + c < data.Length; c++) s += data[b + c];
                dst.Add(s / channels);
            }
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            try
            {
                if (data == null || data.Length == 0) return;
                if (!TapEnabled()) { if (_active || _preRoll.Count > 0) ResetState(); return; }
                var stt = Plugin.Store.Config.Stt;
                _channels = Mathf.Max(1, channels);
                _rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
                int frames = data.Length / _channels;
                if (frames <= 0) return;

                float thr = stt.SilenceThreshold > 0f ? stt.SilenceThreshold : 0.02f;
                float maxAbs = FrameMaxAbs(data, frames, _channels);
                // 自适应阈值：固定阈值与当前底噪（EMA）之间取较高者，减少环境底噪误触发
                if (!_active) _noiseFloor = Mathf.Lerp(_noiseFloor, maxAbs, 0.02f);
                float effThr = Mathf.Max(thr * 0.5f, _noiseFloor * 3f);
                bool voice = maxAbs > effThr;

                if (!_active)
                {
                    if (!voice)
                    {
                        // 空闲时维护预卷缓冲（最长 0.35 秒）
                        AppendMono(_preRoll, data, frames, _channels);
                        int preMax = Mathf.Max(1, (int)(_rate * 0.35f));
                        int over = _preRoll.Count - preMax;
                        if (over > 0) _preRoll.RemoveRange(0, over);
                        return;
                    }
                    _active = true;
                    _buf.Clear();
                    _buf.AddRange(_preRoll);
                    _preRoll.Clear();
                    _voiceSamples = 0;
                    _silenceSamples = 0;
                }

                // 活跃段：追加本帧（含句尾静音，等待滞回收尾）
                AppendMono(_buf, data, frames, _channels);
                if (voice)
                {
                    _voiceSamples += frames;
                    _silenceSamples = 0;
                }
                else
                {
                    _silenceSamples += frames;
                }

                int silenceLimit = Mathf.Max(1, (int)((stt.SilenceSeconds > 0f ? stt.SilenceSeconds : 1.0f) * _rate));
                int maxSamples = _rate * 12;
                if (_buf.Count >= maxSamples)
                {
                    FlushSegment(true);
                    _silenceSamples = 0;
                }
                else if (_silenceSamples >= silenceLimit && _buf.Count > _rate / 3)
                {
                    _active = false;
                    FlushSegment(false);
                    _silenceSamples = 0;
                }
            }
            catch { }
        }
    }

    internal static class SttTaps
    {
        private static float _nextDiscoverAt;
        private static float _nextNameAt;

        public static void Tick()
        {
            try
            {
                var store = Plugin.Store;
                var cfg = store != null ? store.Config : null;
                var stt = cfg != null ? cfg.Stt : null;
                if (stt == null || !stt.Enabled) return;
                if (cfg.Translate == null || !cfg.Translate.TranslateVoiceIncoming) return;
                float now = Time.realtimeSinceStartup;
                if (now < _nextDiscoverAt) return;
                _nextDiscoverAt = now + 1.0f;
                // 通过反射遍历 DissonanceComms.Players（每个远程玩家的 VoicePlayerState），给其 VoicePlayback 所在对象挂分流录音器
                object voice = Managers.Voice;
                if (voice == null) return;
                var comms = voice.GetType().GetProperty("Comms", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(voice, null);
                if (comms == null) return;
                var playersProp = comms.GetType().GetProperty("Players", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                var players = playersProp != null ? playersProp.GetValue(comms, null) as System.Collections.IEnumerable : null;
                if (players == null) return;
                bool refreshNames = now >= _nextNameAt;
                if (refreshNames) _nextNameAt = now + 1.0f;
                foreach (var vp in players)
                {
                    if (vp == null) continue;
                    var vt = vp.GetType();
                    var isLocal = vt.GetProperty("IsLocalPlayer");
                    bool local = false;
                    try { local = isLocal != null && (bool)isLocal.GetValue(vp, null); } catch { }
                    var nameProp = vt.GetProperty("Name");
                    string speaker = "";
                    try { speaker = nameProp != null ? (nameProp.GetValue(vp, null) as string) ?? "" : ""; } catch { }
                    var pbProp = vt.GetProperty("Playback");
                    object playback = null;
                    try { playback = pbProp != null ? pbProp.GetValue(vp, null) : null; } catch { }
                    if (playback == null) continue;
                    GameObject go = null;
                    try
                    {
                        var goProp = playback.GetType().GetProperty("gameObject");
                        if (goProp != null) go = goProp.GetValue(playback, null) as GameObject;
                        if (go == null) { var c = playback as Component; if (c != null) go = c.gameObject; }
                    }
                    catch { }
                    if (go == null) continue;
                    var tap = go.GetComponent<SttPlaybackTap>();
                    if (tap == null) tap = go.AddComponent<SttPlaybackTap>();
                    if (local)
                    {
                        tap.enabled = false; // 本机语音用麦克风通道，不在这里重复识别/翻译
                        continue;
                    }
                    tap.enabled = true;
                    if (tap.SpeakerName != speaker)
                    {
                        tap.SpeakerName = speaker;
                        DebugLog.Add("STT", "挂载玩家语音分流录音器：" + speaker);
                    }
                    if (refreshNames && !string.IsNullOrEmpty(speaker))
                    {
                        int found = Translation.FindPlayerPidByName(speaker);
                        if (found > 0) tap.SpeakerPid = found;
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("stt.taps", e); }
        }
    }
}
