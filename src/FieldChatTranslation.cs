using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Protocol;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 0.2.6b 野外聊天（Survive/Detective 任务/调查阶段 UI_FieldChat + FieldChatBubbles）专用翻译：
    /// - 对方气泡：非母语且含可翻译文字 → 异步翻译为母语后替换气泡显示（纯数字/符号不翻译）；
    /// - 自己气泡：发出的目标语言译文后追加「译文」= 把发出的译文再翻译回母语的回译结果，用于校对翻译是否出错；
    ///   回译仅本地显示、不发送，也不再直接显示自己母语原话。
    /// </summary>
    internal static class FieldChatTranslation
    {
        private static readonly Dictionary<int, int> PendingSeq = new Dictionary<int, int>();
        private static int _seq;
        private static bool _bypass;

        // 己方已发送的译文文本（用于识别哪些己方气泡是模组翻译后发出的）
        private static readonly HashSet<string> OwnTranslated = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<string> OwnOrder = new List<string>();
        // 译文文本 → 回译成母语的结果（校对用）
        private static readonly Dictionary<string, string> BackTranslations = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<int, PendingOwnBubble> PendingOwn = new Dictionary<int, PendingOwnBubble>();

        private sealed class PendingOwnBubble
        {
            public FieldChatBubbles Inst;
            public string Message;
            public bool Dead;
        }

        public static bool IsFieldState()
        {
            try
            {
                var g = Managers.Game;
                if (g == null) return false;
                var st = g.State;
                return st == EGameState.Survive || st == EGameState.Detective;
            }
            catch { return false; }
        }

        /// <summary>记录己方刚发送的目标语言译文：异步把译文再翻译回母语，用于本地气泡追加「译文」校对。</summary>
        public static void RecordOwnOutgoing(string translated, string original)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(translated) || string.IsNullOrWhiteSpace(original)) return;
                if (string.Equals(translated, original, StringComparison.Ordinal)) return;
                if (!IsFieldState()) return;

                bool schedule = false;
                lock (OwnTranslated)
                {
                    if (OwnTranslated.Add(translated)) OwnOrder.Add(translated);
                    while (OwnOrder.Count > 80)
                    {
                        string old = OwnOrder[0];
                        OwnOrder.RemoveAt(0);
                        OwnTranslated.Remove(old);
                        BackTranslations.Remove(old);
                    }
                    if (!BackTranslations.ContainsKey(translated)) schedule = true;
                }
                if (!schedule) return;

                var cfg = Translation.Cfg;
                if (cfg == null || cfg.FastMode) return; // 快速模式跳过回译校对额外请求
                string native = Translation.NativeLang(cfg);
                if (string.IsNullOrWhiteSpace(native)) return;
                // 把「发出去的目标语言译文」再翻译回母语（回译），而不是记录发送前的原话
                Translation.TranslateFieldChatAsync(translated, native, back => OnBackTranslated(translated, back));
            }
            catch { }
        }

        private static void OnBackTranslated(string translated, string back)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(translated) || string.IsNullOrWhiteSpace(back)) return;
                lock (OwnTranslated)
                {
                    if (!OwnTranslated.Contains(translated)) return;
                    BackTranslations[translated] = back;
                }
                if (!IsFieldState()) return;

                int myPid = -1;
                try { myPid = Managers.Player.MyPlayerID; } catch { }
                if (myPid < 0) return;

                PendingOwnBubble p;
                if (!PendingOwn.TryGetValue(myPid, out p) || p == null) return;
                if (!string.Equals(p.Message, translated, StringComparison.Ordinal)) return;
                if (p.Inst == null) { PendingOwn.Remove(myPid); return; }

                // 气泡先显示目标译文；回译完成后替换为「目标译文 + 【译文】回译」
                string shown = p.Message + FormatSuffix(back);
                PendingOwn.Remove(myPid);
                _bypass = true;
                try { p.Inst.Show(myPid, shown, p.Dead); }
                catch { }
                finally { _bypass = false; }
                DebugLog.Add("TRANS", "FieldChat 己方气泡回译校对：" + p.Message + " => " + back);
            }
            catch { }
        }

        private static string FormatSuffix(string backTranslation)
        {
            bool zh = Translation.UiIsChinese();
            return "\n" + (zh ? "【译文】" : "[Translation] ") + backTranslation;
        }

        private static bool TryGetBack(string translatedMessage, out string back)
        {
            back = null;
            if (string.IsNullOrEmpty(translatedMessage)) return false;
            lock (OwnTranslated)
            {
                return BackTranslations.TryGetValue(translatedMessage, out back) && !string.IsNullOrWhiteSpace(back);
            }
        }

        private static bool IsOwnTranslated(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            lock (OwnTranslated) return OwnTranslated.Contains(message);
        }

        private static int NextSeq(int playerId)
        {
            _seq++;
            PendingSeq[playerId] = _seq;
            return _seq;
        }

        private static void CancelPending(int playerId)
        {
            NextSeq(playerId);
        }

        private static bool IsCurrent(int playerId, int seq)
        {
            int cur;
            return PendingSeq.TryGetValue(playerId, out cur) && cur == seq;
        }

        public static bool OnShow(FieldChatBubbles instance, int playerId, ref string message, bool isDeadMessage)
        {
            try
            {
                if (_bypass || instance == null || string.IsNullOrEmpty(message)) return true;
                if (!IsFieldState()) return true;

                int myPid = -1;
                try { myPid = Managers.Player.MyPlayerID; } catch { }

                // 己方气泡：追加「译文」= 发出译文再翻译回母语的回译结果（仅本机校对显示，不发送）
                if (playerId == myPid)
                {
                    CancelPending(playerId);
                    string back;
                    if (TryGetBack(message, out back))
                    {
                        string suffix = FormatSuffix(back);
                        DebugLog.Add("TRANS", "FieldChat 己方气泡追加回译译文：" + message + " => " + back);
                        message = message + suffix;
                        lock (OwnTranslated) PendingOwn.Remove(myPid);
                    }
                    else if (IsOwnTranslated(message))
                    {
                        // 回译还没返回：先显示目标译文；OnBackTranslated 完成后自动替换为带【译文】的版本
                        lock (OwnTranslated) PendingOwn[myPid] = new PendingOwnBubble { Inst = instance, Message = message, Dead = isDeadMessage };
                    }
                    else
                    {
                        lock (OwnTranslated) PendingOwn.Remove(myPid);
                    }
                    return true;
                }

                var cfg = Translation.Cfg;
                if (cfg == null || !cfg.Enabled || !cfg.TranslateIncoming)
                {
                    CancelPending(playerId);
                    return true;
                }

                string clean = ChatEnhance.StripImageTokens(message);
                if (string.IsNullOrWhiteSpace(clean) || !Translation.HasTranslatableText(clean))
                {
                    CancelPending(playerId);
                    return true;
                }
                string target = Translation.NativeLang(cfg);
                if (Translation.IsUrlOrCode(clean) || Translation.IsNativeText(clean, target))
                {
                    CancelPending(playerId);
                    return true;
                }

                int seq = NextSeq(playerId);
                string original = message;
                bool dead = isDeadMessage;
                var inst = instance;
                Translation.TranslateFieldChatAsync(clean, target, translated =>
                {
                    try
                    {
                        if (!IsFieldState() || !IsCurrent(playerId, seq)) return;
                        if (inst == null) return;
                        string outText = string.IsNullOrWhiteSpace(translated) ? clean : translated;
                        if (string.Equals(outText, original, StringComparison.Ordinal)) return;
                        _bypass = true;
                        try { inst.Show(playerId, outText, dead); }
                        catch { }
                        finally { _bypass = false; }
                        DebugLog.Add("TRANS", "FieldChat 译文 pid=" + playerId + "：「" + original + "」→「" + outText + "」");
                    }
                    catch { }
                });

                // 先按原文立即显示；译文返回后由回调替换为该玩家最新气泡，避免网络慢时气泡迟到/丢失
                return true;
            }
            catch { return true; }
        }
    }

    [HarmonyPatch]
    internal static class Patch_FieldChatBubbleShow
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                return typeof(FieldChatBubbles).GetMethod("Show", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    new[] { typeof(int), typeof(string), typeof(bool) }, null);
            }
            catch { return null; }
        }

        private static bool Prefix(FieldChatBubbles __instance, int playerId, ref string message, bool isDeadMessage)
        {
            try
            {
                return FieldChatTranslation.OnShow(__instance, playerId, ref message, isDeadMessage);
            }
            catch { return true; }
        }
    }
}
