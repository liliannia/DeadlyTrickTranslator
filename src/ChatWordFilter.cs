using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 主机端自定义屏蔽词与拦截提示：
    /// - 自定义屏蔽词（每行/逗号分隔）在主机端对所有聊天包（普通/设备/队伍）生效，命中后消息文本替换为提示；
    /// - 提示留空使用游戏官方 ChatFiltered 文本；
    /// - 提供清空/恢复游戏官方 ChatFilter 屏蔽词列表（仅主机端生效）。
    /// </summary>
    internal static class ChatWordFilter
    {
        private static List<string> _custom = new List<string>();
        private static string _lastWordsRaw;
        private static bool _clearedOfficial;
        private static IList _officialBackup;
        private static float _nextTick;

        private static ModConfig Cfg { get { try { return Plugin.Store != null ? Plugin.Store.Config : null; } catch { return null; } } }

        public static void Tick()
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null) return;
                RefreshCustom(cfg);
                float now = Time.realtimeSinceStartup;
                if (now < _nextTick) return;
                _nextTick = now + 2f;
                if (!Gate.HostActive()) return;
                if (cfg.ChatBlockClearOfficial && !_clearedOfficial) ClearOfficial();
                else if (!cfg.ChatBlockClearOfficial && _clearedOfficial && _officialBackup != null) RestoreOfficial();
            }
            catch { }
        }

        private static void RefreshCustom(ModConfig cfg)
        {
            string raw = cfg.ChatBlockWords ?? "";
            if (raw == _lastWordsRaw) return;
            _lastWordsRaw = raw;
            var list = new List<string>();
            foreach (var part in Regex.Split(raw, "[\r\n,，、]+"))
            {
                string s = (part ?? "").Trim();
                if (s.Length > 0) list.Add(s);
            }
            _custom = list;
        }

        public static int CustomCount { get { try { var c = Cfg; RefreshCustom(c); return _custom.Count; } catch { return 0; } } }

        public static string OfficialPromptPreview()
        {
            try
            {
                var data = Managers.Data;
                string t = Managers.GetText("ChatFiltered");
                if (!string.IsNullOrWhiteSpace(t) && t != "ChatFiltered") return t;
            }
            catch { }
            return Translation.UiIsChinese() ? "【该消息包含屏蔽词，已被屏蔽】" : "**[Message contains blocked words]**";
        }

        public static string GetPrompt()
        {
            var cfg = Cfg;
            string custom = cfg != null ? (cfg.ChatBlockPrompt ?? "").Trim() : "";
            if (custom.Length > 0) return custom;
            return OfficialPromptPreview();
        }

        public static bool IsBlocked(string text)
        {
            try
            {
                var cfg = Cfg;
                if (cfg == null || !cfg.ChatBlockEnabled || string.IsNullOrEmpty(text)) return false;
                RefreshCustom(cfg);
                string prompt = GetPrompt();
                if (text == prompt) return false;
                for (int i = 0; i < _custom.Count; i++)
                {
                    if (_custom[i].Length > 0 && text.IndexOf(_custom[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            catch { }
            return false;
        }

        public static int OfficialCount()
        {
            try
            {
                var data = Managers.Data;
                if (data == null) return 0;
                var list = data.ChatFilterList as IList;
                return list != null ? list.Count : 0;
            }
            catch { return 0; }
        }

        public static bool OfficialCleared => _clearedOfficial;

        public static void ClearOfficial()
        {
            try
            {
                var data = Managers.Data;
                if (data == null) return;
                var list = data.ChatFilterList as IList;
                if (list == null) return;
                if (_officialBackup == null)
                {
                    var copy = new List<object>();
                    foreach (var item in list) copy.Add(item);
                    _officialBackup = copy;
                }
                list.Clear();
                ResetMatcher();
                _clearedOfficial = true;
                DebugLog.Add("SEC", "已清空官方屏蔽词（主机端）");
            }
            catch (Exception e) { Plugin.LogOnce("chatfilter.clear", e); }
        }

        public static void RestoreOfficial()
        {
            try
            {
                var data = Managers.Data;
                if (data == null || _officialBackup == null) return;
                var list = data.ChatFilterList as IList;
                if (list == null) return;
                list.Clear();
                foreach (var item in _officialBackup) list.Add(item);
                ResetMatcher();
                _clearedOfficial = false;
                DebugLog.Add("SEC", "已恢复官方屏蔽词");
            }
            catch (Exception e) { Plugin.LogOnce("chatfilter.restore", e); }
        }

        private static void ResetMatcher()
        {
            try
            {
                var t = FindType("ChatFilter");
                if (t == null) return;
                var f1 = t.GetField("_matcher", BindingFlags.Static | BindingFlags.NonPublic);
                var f2 = t.GetField("_builtFrom", BindingFlags.Static | BindingFlags.NonPublic);
                if (f1 != null) f1.SetValue(null, null);
                if (f2 != null) f2.SetValue(null, null);
            }
            catch { }
        }

        private static Type FindType(string name)
        {
            try
            {
                var t = Type.GetType(name + ", Assembly-CSharp");
                if (t != null) return t;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { t = a.GetType(name, false); if (t != null) return t; } catch { }
                }
            }
            catch { }
            return null;
        }
    }
}
