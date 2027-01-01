using System;
using System.Reflection;
using HarmonyLib;
using Protocol;
using Server.Game;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    internal static class Safe
    {
        public static void Run(Action a, string tag = null)
        {
            try { a(); }
            catch (Exception e) { Plugin.Log?.LogWarning("[DT-TR] " + (tag ?? "err") + ": " + e.GetType().Name + " " + e.Message); }
        }
    }

    /// <summary>私有成员反射桥。</summary>
    internal static class Refl
    {
        public static object GetField(object obj, string name)
        {
            try
            {
                if (obj == null) return null;
                var f = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                return f != null ? f.GetValue(obj) : null;
            }
            catch { return null; }
        }

        public static object Call(object obj, string name, params object[] args)
        {
            try
            {
                if (obj == null) return null;
                var t = obj.GetType();
                while (t != null)
                {
                    var m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
                    if (m != null && args.Length == 0) return m.Invoke(obj, null);
                    foreach (var mm in t.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                    {
                        if (mm.Name != name) continue;
                        var ps = mm.GetParameters();
                        if (ps.Length == args.Length) { return mm.Invoke(obj, args); }
                    }
                    t = t.BaseType;
                }
            }
            catch { }
            return null;
        }
    }

    internal static class Gate
    {
        /// <summary>仅当本机是房主、非单人实验室、房间实例存在时可用（断线重连接管）。</summary>
        public static bool HostActive()
        {
            try
            {
                if (Managers.Host == null || !Managers.Host.IsHost) return false;
                if (Managers.Network == null || Managers.Network.IsSoloLab) return false;
                return GameRoom.Instance != null;
            }
            catch { return false; }
        }
    }

    /// <summary>聊天发送拦截：翻译开启时把输入内容翻译成所选语言并突破 100 字上限分块发送。</summary>
    [HarmonyPatch]
    internal static class Patch_SendChatMessage
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(VoiceManager).GetMethod("SendChatMessage", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null); }
            catch { return null; }
        }

        private static bool Prefix(VoiceManager __instance, string message)
        {
            if (Translation.SendingChunk) return true;
            try
            {
                if (Translation.OnPlayerSend(message)) return false;
            }
            catch { }
            return true;
        }
    }

    /// <summary>聊天显示钩子：界面把消息加入聊天列表后，若开了入站翻译，异步追加译成母语的译文。</summary>
    [HarmonyPatch]
    internal static class Patch_ChatDisplayed
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = Type.GetType("UI_GameScene, Assembly-CSharp") ?? typeof(UI_GameScene);
                if (t != null)
                    return t.GetMethod("OnHandleChatReceived", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            }
            catch { }
            return null;
        }

        private static void Postfix(VoiceManager.ChatPayload payload, bool isDeadMessage)
        {
            try
            {
                Translation.OnChatDisplayed(payload.PlayerId, payload.Name, payload.Message, isDeadMessage);
            }
            catch { }
        }
    }

    /// <summary>解除聊天输入框的原生 100 字上限，让长消息可以翻译后分块发出。</summary>
    [HarmonyPatch]
    internal static class Patch_TrialChatBuildInput
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                return typeof(UI_TrialChat).GetMethod("BuildInput", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            }
            catch { return null; }
        }

        private static void Postfix(UI_TrialChat __instance)
        {
            try
            {
                var input = Refl.GetField(__instance, "_input") as TMPro.TMP_InputField;
                if (input != null)
                {
                    input.characterLimit = 0;
                    input.onValidateInput = null;
                }
            }
            catch { }
        }
    }

    /// <summary>设备/电脑聊天发送拦截：配置与普通聊天框一致（翻译/原文直发/目标语言/分块）。</summary>
    [HarmonyPatch]
    internal static class Patch_SendDeviceChatMessage
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(VoiceManager).GetMethod("SendDeviceChatMessage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int), typeof(string) }, null); }
            catch { return null; }
        }

        private static bool Prefix(VoiceManager __instance, int deviceId, string message)
        {
            if (Translation.SendingChunk) return true;
            try
            {
                if (Translation.OnDevicePlayerSend(deviceId, message)) return false;
            }
            catch { }
            return true;
        }
    }

    /// <summary>设备/电脑聊天显示钩子：把设备消息按与聊天框一致的配置翻译为母语并追加译文行。</summary>
    [HarmonyPatch]
    internal static class Patch_ChatDeviceAddRow
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_ChatDevicePopup).GetMethod("AddRow", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(VoiceManager.DeviceChatPayload) }, null); }
            catch { return null; }
        }

        private static void Postfix(UI_ChatDevicePopup __instance, VoiceManager.DeviceChatPayload payload)
        {
            try
            {
                if (Translation.AddingDeviceTranslation) return;
                Translation.OnDeviceChatDisplayed(__instance, payload.DeviceId, payload.Time, payload.Message);
            }
            catch { }
        }
    }

    /// <summary>解除设备/电脑聊天输入框的 100 字限制，让长消息可以翻译后分块发出（不新增按钮）。</summary>
    [HarmonyPatch]
    internal static class Patch_ChatDeviceInit
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_ChatDevicePopup).GetMethod("Init", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null); }
            catch { return null; }
        }

        private static void Postfix(UI_ChatDevicePopup __instance)
        {
            try
            {
                var input = Refl.GetField(__instance, "_input") as TMPro.TMP_InputField;
                if (input != null)
                {
                    input.characterLimit = 0;
                    input.onValidateInput = null;
                }
            }
            catch { }
        }
    }

    /// <summary>队伍内通信（黑/黑幕 Radio/SecretChat）发送拦截：配置与聊天框一致。</summary>
    [HarmonyPatch]
    internal static class Patch_SendRadioMessage
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(VoiceManager).GetMethod("SendRadioMessage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null); }
            catch { return null; }
        }

        private static bool Prefix(VoiceManager __instance, string message)
        {
            if (Translation.SendingChunk) return true;
            try
            {
                if (Translation.OnRadioPlayerSend(message)) return false;
            }
            catch { }
            return true;
        }
    }

    /// <summary>队伍内通信消息处理完成后钩子：翻译他人 Radio 消息并更新气泡显示。</summary>
    [HarmonyPatch]
    internal static class Patch_ProcessChatMessages
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(VoiceManager).GetMethod("ProcessChatMessages", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null); }
            catch { return null; }
        }

        private static void Postfix(VoiceManager __instance)
        {
            try { Translation.OnRadioMessagesProcessed(); } catch { }
        }
    }

    /// <summary>解除队伍内通信输入框 100 字限制，让长消息可以翻译后分块发出（不新增按钮）。</summary>
    [HarmonyPatch]
    internal static class Patch_RadioBuildInput
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_MastermindRadio).GetMethod("BuildInput", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); }
            catch { return null; }
        }

        private static void Postfix(UI_MastermindRadio __instance)
        {
            try
            {
                var input = Refl.GetField(__instance, "_input") as TMPro.TMP_InputField;
                if (input != null)
                {
                    input.characterLimit = 0;
                    input.onValidateInput = null;
                }
            }
            catch { }
        }
    }

    /// <summary>解除队伍内通信气泡的 2 行/宽度/高度/省略号限制：追加译文后完整显示，不被截断。</summary>
    [HarmonyPatch]
    internal static class Patch_RadioBubbleShow
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                var bubble = typeof(UI_MastermindRadio).GetNestedType("Bubble", BindingFlags.NonPublic | BindingFlags.Public);
                if (bubble == null) return null;
                return bubble.GetMethod("Show", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
            }
            catch { return null; }
        }

        private static void Prefix(ref string __0)
        {
            try
            {
                string display;
                if (Translation.TryGetRadioDisplay(__0, out display)) __0 = display;
            }
            catch { }
        }

        private static void Postfix(object __instance, string __0)
        {
            try
            {
                if (string.IsNullOrEmpty(__0)) return;
                var t = __instance.GetType();
                var root = t.GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(__instance) as RectTransform;
                var text = t.GetField("_text", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(__instance) as TMPro.TMP_Text;
                if (root == null || text == null) return;
                bool tailRight = false;
                var ft = t.GetField("_tailRight", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (ft != null) tailRight = (bool)ft.GetValue(__instance);
                float left = 0f, right = 0f;
                var fl = t.GetField("_left", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fl != null) left = (float)fl.GetValue(__instance);
                var fr = t.GetField("_right", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (fr != null) right = (float)fr.GetValue(__instance);

                text.enableAutoSizing = false;
                text.fontSize = 18f;
                text.overflowMode = TMPro.TextOverflowModes.Overflow;
                try { text.textWrappingMode = TMPro.TextWrappingModes.Normal; } catch { }
                try { text.enableWordWrapping = true; } catch { }
                text.maxVisibleCharacters = 99999;

                ChatEnhance.EnhanceTmpText(text);
                float width = 417f;
                root.sizeDelta = new Vector2(width, root.sizeDelta.y);
                text.ForceMeshUpdate();
                float h = Mathf.Max(40f, Mathf.Ceil(text.preferredHeight) + 8f);
                root.sizeDelta = new Vector2(width, h);
                if (tailRight)
                {
                    float num2 = width - 9f;
                    root.anchoredPosition = new Vector2(Mathf.Max(left, right - num2), root.anchoredPosition.y);
                }
            }
            catch { }
        }
    }

    /// <summary>普通聊天 / 设备聊天 / 法庭聊天 / 大厅直聊显示增强：emoji、蓝色超链接、图片 token 处理。</summary>
    [HarmonyPatch]
    internal static class Patch_EnhanceChatSubItem
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_ChatSubItem).GetMethod("SetInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(ECharacterType) }, null); }
            catch { return null; }
        }
        private static void Postfix(UI_ChatSubItem __instance) { EnhanceChildren(__instance); }
        internal static void EnhanceChildren(Component c)
        {
            try
            {
                if (c == null) return;
                var arr = c.GetComponentsInChildren<TMPro.TMP_Text>(true);
                for (int i = 0; i < arr.Length; i++) ChatEnhance.EnhanceTmpText(arr[i]);
            }
            catch { }
        }
    }

    [HarmonyPatch]
    internal static class Patch_EnhanceChatDeviceSubItem
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_ChatDeviceSubItem).GetMethod("SetInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string), typeof(string), typeof(int) }, null); }
            catch { return null; }
        }
        private static void Postfix(UI_ChatDeviceSubItem __instance) { Patch_EnhanceChatSubItem.EnhanceChildren(__instance); }
    }

    [HarmonyPatch]
    internal static class Patch_EnhanceTrialChatEntry
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(TrialChatEntry).GetMethod("SetInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(ECharacterType), typeof(int) }, null); }
            catch { return null; }
        }
        private static void Postfix(TrialChatEntry __instance)
        {
            try
            {
                var f = typeof(TrialChatEntry).GetField("_text", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var t = f != null ? f.GetValue(__instance) as TMPro.TMP_Text : null;
                if (t != null) ChatEnhance.EnhanceTmpText(t);
            }
            catch { }
        }
    }

    [HarmonyPatch]
    internal static class Patch_EnhanceDirectChatSubItem
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(UI_DirectChatSubItem).GetMethod("SetInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(bool), typeof(ECharacterType) }, null); }
            catch { return null; }
        }
        private static void Postfix(UI_DirectChatSubItem __instance) { Patch_EnhanceChatSubItem.EnhanceChildren(__instance); }
    }

    /// <summary>主机端自定义屏蔽词：服务端收到 C_CHAT_MESSAGE 时检查并替换为拦截提示（仅房主生效，所有聊天类型）。</summary>
    [HarmonyPatch]
    internal static class Patch_HostChatWordFilter
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                Type t = Type.GetType("Server.Game.HostPacketHandler, Assembly-CSharp");
                if (t == null)
                {
                    foreach (var tt in typeof(GameRoom).Assembly.GetTypes())
                        if (tt.Name == "HostPacketHandler") { t = tt; break; }
                }
                if (t != null)
                    return t.GetMethod("Handle_C_CHAT_MESSAGE", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch { }
            return null;
        }

        private static bool Prefix(object session, Packet packet)
        {
            try
            {
                var chat = packet != null ? packet.Pkt as C_CHAT_MESSAGE : null;
                if (chat == null || string.IsNullOrEmpty(chat.Text)) return true;
                if (!Gate.HostActive()) return true;
                var modCfg = Plugin.Store != null ? Plugin.Store.Config : null;
                // 主机端图片开关：关闭后拦截所有图片消息并提示
                if (modCfg != null && !modCfg.ChatImageEnabled && ChatEnhance.ContainsImageToken(chat.Text))
                {
                    chat.Text = "主机已关闭图片发送功能";
                    DebugLog.Add("SEC", "主机已关闭图片发送功能，已拦截图片消息");
                    return true;
                }
                // 管理员命令（!kick / !start）由主机端校验后执行
                string adminReply;
                if (AdminManager.TryProcessHostCommand(session, chat.Text, out adminReply))
                {
                    if (string.IsNullOrEmpty(adminReply)) return false;
                    chat.Text = adminReply.Length > 100 ? adminReply.Substring(0, 100) : adminReply;
                    return true;
                }
                // 主机端先进行安全检查（强制不可关闭），风险内容不转发给客户端
                string secNotice;
                if (ChatSecurity.HostScanAndBlockMessage(chat.Text, out secNotice))
                {
                    chat.Text = secNotice;
                    return true;
                }
                if (ChatWordFilter.IsBlocked(chat.Text))
                {
                    string prompt = ChatWordFilter.GetPrompt();
                    if (prompt.Length > 100) prompt = prompt.Substring(0, 100);
                    chat.Text = prompt;
                    DebugLog.Add("SEC", "主机屏蔽词拦截：消息已替换为拦截提示");
                }
            }
            catch { }
            return true;
        }
    }

    internal static class Patches
    {
        /// <summary>断线重连相关钩子：兼容性自检通过后挂接；返回是否全部成功。</summary>
        public static bool ApplyReconnect(Harmony harmony)
        {
            bool a = TryPatch(harmony, typeof(Patch_HandleEnterPlayer));
            bool b = TryPatch(harmony, typeof(Patch_CompletePacket));
            return a && b;
        }

        /// <summary>翻译相关钩子：不受版本限制、非主机也可用。</summary>
        public static void ApplyTranslation(Harmony harmony)
        {
            TryPatch(harmony, typeof(Patch_SendChatMessage));
            TryPatch(harmony, typeof(Patch_ChatDisplayed));
            TryPatch(harmony, typeof(Patch_FieldChatBubbleShow));
            TryPatch(harmony, typeof(Patch_TrialChatBuildInput));
            TryPatch(harmony, typeof(Patch_SendDeviceChatMessage));
            TryPatch(harmony, typeof(Patch_ChatDeviceAddRow));
            TryPatch(harmony, typeof(Patch_ChatDeviceInit));
            TryPatch(harmony, typeof(Patch_SendRadioMessage));
            TryPatch(harmony, typeof(Patch_ProcessChatMessages));
            TryPatch(harmony, typeof(Patch_RadioBuildInput));
            TryPatch(harmony, typeof(Patch_RadioBubbleShow));
            TryPatch(harmony, typeof(Patch_EnhanceChatSubItem));
            TryPatch(harmony, typeof(Patch_EnhanceChatDeviceSubItem));
            TryPatch(harmony, typeof(Patch_EnhanceTrialChatEntry));
            TryPatch(harmony, typeof(Patch_EnhanceDirectChatSubItem));
        }

        public static void ApplyChatFilter(Harmony harmony)
        {
            TryPatch(harmony, typeof(Patch_HostChatWordFilter));
        }

        /// <summary>变声器/音乐混音钩子：在 Dissonance 把音频帧交给编码器之前（SendSamplesToSubscribers Prefix）处理，确保变声真正生效且不会与发送竞态产生杂音。</summary>
        public static void ApplyVoiceChanger(Harmony harmony)
        {
            PatchPrefix(harmony, "Dissonance.Audio.Capture.BasePreprocessingPipeline", "SendSamplesToSubscribers");
        }

        private static void PatchPrefix(Harmony harmony, string typeName, string methodName)
        {
            try
            {
                var t = Type.GetType(typeName + ", DissonanceVoip");
                if (t == null)
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try { t = asm.GetType(typeName, false); } catch { }
                        if (t != null) break;
                    }
                }
                var m = t != null ? t.GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) : null;
                if (m == null) { Plugin.Log?.LogWarning("[DT-TR] 语音管线补丁跳过（找不到方法）: " + typeName + "." + methodName); return; }
                var prefix = new HarmonyMethod(typeof(VoiceChangerPatches).GetMethod("Prefix", BindingFlags.Static | BindingFlags.Public));
                harmony.Patch(m, prefix: prefix);
                Plugin.Log?.LogInfo("[DT-TR] Harmony 挂接成功: " + typeName + "." + methodName);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[DT-TR] Harmony 挂接失败 " + typeName + ": " + e.Message);
            }
        }

        private static bool TryPatch(Harmony harmony, Type type)
        {
            try
            {
                harmony.CreateClassProcessor(type).Patch();
                Plugin.Log?.LogInfo("[DT-TR] Harmony 挂接成功: " + type.Name);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("[DT-TR] Harmony 挂接失败 " + type.Name + ": " + e.Message);
                return false;
            }
        }
    }
}
