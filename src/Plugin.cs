using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    [BepInPlugin(PluginGuid, PluginName, PluginBepVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.deadlytrick.translator";
        public const string PluginName = "DeadlyTrickTranslator";
        // BepInEx 5 的 BepInPlugin 版本必须是纯数字（System.Version 可解析），否则会被判定版本非法并跳过加载
        public const string PluginBepVersion = "1.0.8";
        // 展示/打包用版本号
        public const string PluginVersion = "1.0.8-beta";

        public static ManualLogSource Log;
        public static ConfigStore Store;
        public static bool VersionOk = true;
        public static Plugin Instance;

        private Harmony _harmony;
        private Harmony _transHarmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            try
            {
                string dir = Path.Combine(Paths.ConfigPath, "DeadlyTrickTranslator");
                Store = new ConfigStore(dir);
                Store.LoadAll();
                try { Translation.LoadCache(); } catch { }
                try { MusicPlayer.Init(); } catch { }
                try { ChatSecurity.Init(); } catch { }
                try { SteamImageTransfer.Init(); } catch { }
            }
            catch (Exception e) { Log?.LogError("[DT-TR] 配置初始化失败: " + e); }

            // 断线重连：版本不一致时自动做兼容性自检；自检通过则继续生效，不通过则仅屏蔽重连功能（其他功能不受影响）
            try
            {
                string ver = Application.version ?? "";
                bool versionMatch = ver.StartsWith("0.2.5");
                string reason;
                bool compat = ReconnectCompat.Check(out reason);
                if (!compat)
                {
                    VersionOk = false;
                    Log?.LogWarning("[DT-TR] 断线重连兼容性自检未通过，已自动屏蔽重连功能（翻译/变声器/面板等其它功能不受影响）：" + reason);
                }
                else
                {
                    try
                    {
                        _harmony = new Harmony(PluginGuid);
                        bool patched = Patches.ApplyReconnect(_harmony);
                        if (patched)
                        {
                            VersionOk = true;
                            ReconnectManager.Enabled = true;
                            if (!versionMatch)
                                Log?.LogWarning("[DT-TR] 游戏版本 " + ver + " 与适配版本 0.2.5a 不一致，但断线重连兼容性自检通过，继续启用。");
                            else
                                Log?.LogInfo("[DT-TR] 断线重连兼容性自检通过，已启用。");
                        }
                        else
                        {
                            VersionOk = false;
                            ReconnectManager.Enabled = false;
                            Log?.LogWarning("[DT-TR] 断线重连补丁挂接失败，已自动屏蔽重连功能（其它功能不受影响）。");
                        }
                    }
                    catch (Exception e2)
                    {
                        VersionOk = false;
                        ReconnectManager.Enabled = false;
                        Log?.LogWarning("[DT-TR] 断线重连初始化异常，已自动屏蔽重连功能（其它功能不受影响）：" + e2.Message);
                    }
                }
            }
            catch (Exception e) { VersionOk = false; ReconnectManager.Enabled = false; Log?.LogWarning("[DT-TR] 重连模块自检异常，已自动屏蔽: " + e.Message); }

            // 翻译模块：独立 Harmony 实例，不受版本门 / 主机门限制
            try
            {
                _transHarmony = new Harmony(PluginGuid + ".translation");
                Patches.ApplyTranslation(_transHarmony);
                Patches.ApplyVoiceChanger(_transHarmony);
                Patches.ApplyChatFilter(_transHarmony);
            }
            catch (Exception e) { Log?.LogWarning("[DT-TR] 翻译模块挂载失败: " + e.Message); }

            Log?.LogInfo("[DT-TR] 插件已加载 v" + PluginVersion + "（按 F9 打开控制面板，F8 翻译开关）");
        }

        private void Update()
        {
            try { Store?.CheckReload(); } catch { }
            try { Translation.Tick(); } catch (Exception e) { LogOnce("trans.tick", e); }
            try { TrialAssistant.Tick(); } catch { }
            try { UpdateChecker.Tick(); } catch { }
            try { TranslationUI.Tick(); } catch (Exception e) { LogOnce("transui", e); }
            try { ControlPanel.Tick(); } catch { }
            try { VoiceChanger.Tick(); } catch (Exception e) { LogOnce("voice.tick", e); }
            try { MusicPlayer.Tick(); } catch (Exception e) { LogOnce("music.tick", e); }
            try { ImageOverlayManager.DrainMain(); ImageOverlayManager.Tick(); } catch (Exception e) { LogOnce("chatimg.tick", e); }
            try { ChatSecurity.Tick(); } catch (Exception e) { LogOnce("security.tick", e); }
            try { ChatWordFilter.Tick(); } catch (Exception e) { LogOnce("chatfilter.tick", e); }
            try { LinkClickManager.Tick(); } catch (Exception e) { LogOnce("linkclick.tick", e); }
            try { SteamImageTransfer.Tick(); } catch (Exception e) { LogOnce("steamimg.tick", e); }
            try
            {
                if (Store != null && Store.Config != null && Store.Config.Stt != null && Store.Config.Stt.Enabled && VoiceSttRunner.Instance == null && Instance != null)
                    Instance.gameObject.AddComponent<VoiceSttRunner>();
            }
            catch (Exception e) { LogOnce("stt.add", e); }
        }

        private void OnGUI()
        {
            try { TrialAssistant.Draw(); } catch { }
            try { MusicUI.Draw(); } catch { }
            try { ImageOverlayManager.Draw(); } catch { }
            try { ControlPanel.DrawSettingsEntry(); } catch { }
            try { ControlPanel.Draw(); } catch { }
        }

        private void OnDestroy()
        {
            try { Translation.SaveCache(); } catch { }
            try { MusicPlayer.Shutdown(); } catch { }
            try { ImageOverlayManager.Shutdown(); } catch { }
            try { LocalModels.Shutdown(); } catch { }
            try { VoiceChanger.Shutdown(); } catch { }
        }

        private static string _lastTag;
        private static float _lastAt;

        internal static void LogOnce(string tag, Exception e)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (tag == _lastTag && now - _lastAt < 10f) return;
            _lastTag = tag;
            _lastAt = now;
            Log?.LogWarning("[DT-TR] " + tag + ": " + e.GetType().Name + " " + e.Message);
        }
    }
}
