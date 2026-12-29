using System;
using System.Collections.Generic;

namespace DeadlyTrickTranslator
{
    /// <summary>面板日志：记录翻译、语音识别、断线重连等，供 F9 面板「日志」页查看。</summary>
    internal static class DebugLog
    {
        private static readonly object Lock = new object();
        private static readonly List<string> Lines = new List<string>();
        public const int Cap = 400;
        private static float _secAt;
        private static string _lastMsg = null;
        private static float _lastMsgAt = -999f;
        private static float _keySecAt;
        private static int _keySecCount;
        private static int _secCount;

        private static bool IsKeyTag(string tag)
        {
            return tag == "LLM" || tag == "STT" || tag == "TRANS" || tag == "RECONNECT" || tag == "ERROR";
        }

        public static void Add(string tag, string msg)
        {
            try
            {
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (msg == _lastMsg && now - _lastMsgAt < 0.8f) return;
                _lastMsg = msg; _lastMsgAt = now;
                string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "][" + tag + "] " + msg;
                lock (Lock)
                {
                    Lines.Add(line);
                    if (Lines.Count > Cap) Lines.RemoveRange(0, Lines.Count - Cap);
                }
                bool fileOk = true;
                try { fileOk = Plugin.Store == null || Plugin.Store.Config == null || Plugin.Store.Config.ModuleLlmLog; } catch { }
                if (!fileOk) return;
                if (IsKeyTag(tag))
                {
                    if (now >= _keySecAt) { _keySecAt = now + 1f; _keySecCount = 0; }
                    if (++_keySecCount > 10) return;
                }
                else
                {
                    if (now >= _secAt) { _secAt = now + 1f; _secCount = 0; }
                    if (++_secCount > 3) return;
                }
                try { Plugin.Log?.LogInfo("[DBG][" + tag + "] " + msg); } catch { }
            }
            catch { }
        }

        public static List<string> Snapshot()
        {
            lock (Lock) return new List<string>(Lines);
        }

        public static void Clear()
        {
            lock (Lock) Lines.Clear();
        }

        public static int Count { get { lock (Lock) return Lines.Count; } }
    }
}
