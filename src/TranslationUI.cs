using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DeadlyTrickTranslator
{
    /// <summary>点击聊天框右侧的语言按钮：左键下一个语言、右键上一个语言；翻译未开启时点击即开启。
    /// 若 F9 配置了自定义语言，快捷按钮显示“自”，点一次取消自定义并按快捷语种继续循环。</summary>
    internal sealed class ChatLangClick : MonoBehaviour, IPointerClickHandler
    {
        public void OnPointerClick(PointerEventData eventData)
        {
            try
            {
                int dir = eventData != null && eventData.button == PointerEventData.InputButton.Right ? -1 : 1;
                TranslationUI.CycleLanguage(dir);
            }
            catch { }
        }
    }

    internal sealed class ChatImageClick : MonoBehaviour, IPointerClickHandler
    {
        public void OnPointerClick(PointerEventData eventData)
        {
            try { ImageOverlayManager.SendWindowVisible = true; } catch { }
        }
    }

    /// <summary>在游戏原生聊天框（UI_TrialChat）右侧挂语言按钮与图片发送入口按钮。仅使用游戏自带 uGUI 与 TMP。</summary>
    internal static class TranslationUI
    {
        private sealed class Entry
        {
            public UI_TrialChat Inst;
            public GameObject Btn;
            public TMP_Text Label;
            public GameObject ImgBtn;
            public TMP_Text ImgLabel;
        }

        private static readonly List<Entry> _entries = new List<Entry>();
        private static float _nextScan;
        private static float _lastHotkeyAt;

        private const float BTN_X = 531f;
        private const float BTN_Y = 16f;
        private const float BTN_W = 48f;
        private const float BTN_H = 46f;

        private static FieldInfo _openField;
        private static bool _openFieldTried;

        public static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= _nextScan)
            {
                _nextScan = now + 0.5f;
                Scan();
            }

            // F8：翻译总开关（任何场景可用）
            if (now - _lastHotkeyAt > 0.2f)
            {
                try
                {
                    if (Input.GetKeyDown(KeyCode.F8))
                    {
                        _lastHotkeyAt = now;
                        ToggleEnabled();
                    }
                }
                catch { }
            }

            var cfg = Translation.Cfg;
            string text = BuildLabel(cfg);
            float fontSize = text.Length > 6 ? 11f : (text.Length > 4 ? 13f : 19f);
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.Inst == null || e.Btn == null)
                {
                    _entries.RemoveAt(i);
                    continue;
                }
                try
                {
                    bool open = IsOpen(e.Inst);
                    if (e.Btn.activeSelf != open) e.Btn.SetActive(open);
                    if (e.Label != null)
                    {
                        if (e.Label.text != text) e.Label.text = text;
                        if (Math.Abs(e.Label.fontSize - fontSize) > 0.1f) e.Label.fontSize = fontSize;
                    }
                    if (e.ImgBtn != null)
                    {
                        if (e.ImgBtn.activeSelf != open) e.ImgBtn.SetActive(open);
                        string imgLabel = UiZh() ? "图" : "IMG";
                        if (e.ImgLabel != null && e.ImgLabel.text != imgLabel) e.ImgLabel.text = imgLabel;
                    }
                }
                catch { }
            }
        }

        private static void Scan()
        {
            try
            {
                var arr = UnityEngine.Object.FindObjectsOfType<UI_TrialChat>(true);
                if (arr == null) return;
                foreach (var inst in arr)
                {
                    if (inst == null) continue;
                    bool has = false;
                    for (int i = 0; i < _entries.Count; i++)
                    {
                        if (_entries[i].Inst == inst) { has = true; break; }
                    }
                    if (has) continue;
                    var entry = Build(inst);
                    if (entry != null) _entries.Add(entry);
                }
            }
            catch (Exception e) { Plugin.LogOnce("transui.scan", e); }
        }

        private static bool IsOpen(UI_TrialChat inst)
        {
            try
            {
                if (!_openFieldTried)
                {
                    _openFieldTried = true;
                    _openField = typeof(UI_TrialChat).GetField("_open", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (_openField != null) return (bool)_openField.GetValue(inst);
                return inst.IsOpen;
            }
            catch { return false; }
        }

        private static Entry Build(UI_TrialChat inst)
        {
            try
            {
                var root = inst.transform as RectTransform;
                if (root == null) return null;
                var input = Refl.GetField(inst, "_input") as TMP_InputField;
                if (input == null) return null;

                var go = new GameObject("DT_TransLangBtn", typeof(RectTransform));
                go.layer = inst.gameObject.layer;
                go.transform.SetParent(root, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.zero;
                rt.pivot = Vector2.zero;
                rt.anchoredPosition = new Vector2(BTN_X, BTN_Y);
                rt.sizeDelta = new Vector2(BTN_W, BTN_H);

                var img = go.AddComponent<Image>();
                img.color = new Color32(35, 40, 50, 255);
                img.raycastTarget = true;
                go.AddComponent<ChatLangClick>();

                var txtGo = new GameObject("Label", typeof(RectTransform));
                txtGo.layer = inst.gameObject.layer;
                txtGo.transform.SetParent(go.transform, false);
                var trt = (RectTransform)txtGo.transform;
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = Vector2.zero;
                trt.offsetMax = Vector2.zero;

                var tmp = txtGo.AddComponent<TextMeshProUGUI>();
                var src = input.textComponent;
                if (src != null)
                {
                    try { tmp.font = src.font; } catch { }
                    try { tmp.fontSharedMaterial = src.fontSharedMaterial; } catch { }
                }
                tmp.fontSize = 19f;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.color = new Color(1f, 1f, 1f, 0.95f);
                tmp.raycastTarget = false;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Ellipsis;
                tmp.text = BuildLabel(Translation.Cfg);

                // 图片发送入口按钮（位于语言按钮左侧空隙）
                var imgGo = new GameObject("DT_ChatImageBtn", typeof(RectTransform));
                imgGo.layer = inst.gameObject.layer;
                imgGo.transform.SetParent(root, false);
                var irt = (RectTransform)imgGo.transform;
                irt.anchorMin = Vector2.zero;
                irt.anchorMax = Vector2.zero;
                irt.pivot = Vector2.zero;
                irt.anchoredPosition = new Vector2(BTN_X - 43f, BTN_Y);
                irt.sizeDelta = new Vector2(40f, BTN_H);
                var imgComp = imgGo.AddComponent<Image>();
                imgComp.color = new Color32(35, 40, 50, 255);
                imgComp.raycastTarget = true;
                imgGo.AddComponent<ChatImageClick>();
                var itxtGo = new GameObject("Label", typeof(RectTransform));
                itxtGo.layer = inst.gameObject.layer;
                itxtGo.transform.SetParent(imgGo.transform, false);
                var itrt = (RectTransform)itxtGo.transform;
                itrt.anchorMin = Vector2.zero;
                itrt.anchorMax = Vector2.one;
                itrt.offsetMin = Vector2.zero;
                itrt.offsetMax = Vector2.zero;
                var itmp = itxtGo.AddComponent<TextMeshProUGUI>();
                if (src != null)
                {
                    try { itmp.font = src.font; } catch { }
                    try { itmp.fontSharedMaterial = src.fontSharedMaterial; } catch { }
                }
                itmp.fontSize = 16f;
                itmp.alignment = TextAlignmentOptions.Center;
                itmp.color = new Color(1f, 1f, 1f, 0.95f);
                itmp.raycastTarget = false;
                itmp.enableWordWrapping = false;
                itmp.text = UiZh() ? "图" : "IMG";
                imgGo.SetActive(false);

                go.SetActive(false);
                return new Entry { Inst = inst, Btn = go, Label = tmp, ImgBtn = imgGo, ImgLabel = itmp };
            }
            catch (Exception e)
            {
                Plugin.LogOnce("transui.build", e);
                return null;
            }
        }

        /// <summary>母语为简体/繁体中文时界面为中文；其他母语时界面为英文。</summary>
        private static bool UiZh()
        {
            return Translation.IsChineseLang(Translation.NativeLang(Translation.Cfg));
        }

        private static string BuildLabel(TranslateConfig cfg)
        {
            bool zh = UiZh();
            if (cfg == null) return zh ? "译:?" : "TR:?";
            if (!cfg.Enabled) return zh ? "译:关" : "TR:OFF";
            if (!string.IsNullOrWhiteSpace(cfg.CustomLanguage)) return zh ? "译:自" : "TR:CUSTOM";
            string code = Translation.NormalizeLang(cfg.TargetLanguage);
            var lang = Translation.FindLang(code);
            if (zh)
            {
                if (lang != null && lang.Quick && !string.IsNullOrEmpty(lang.ShortName)) return "译:" + lang.ShortName;
                return "译:自";
            }
            // 非中文母语：显示英文语言代码（如 EN / JA / ZH-CN）
            return "TR:" + (lang != null ? lang.Code : code).ToUpperInvariant();
        }

        public static void ToggleEnabled()
        {
            try
            {
                var cfg = Translation.Cfg;
                if (cfg == null) return;
                cfg.Enabled = !cfg.Enabled;
                Plugin.Store?.SaveConfig();
            }
            catch { }
        }

        public static void CycleLanguage(int dir)
        {
            try
            {
                var cfg = Translation.Cfg;
                if (cfg == null) return;
                if (!cfg.Enabled)
                {
                    cfg.Enabled = true;
                    Plugin.Store?.SaveConfig();
                    return;
                }
                var quick = Translation.QuickLanguages(cfg);
                if (quick.Count == 0) return;

                // 有自定义语言：点一次取消自定义，按快捷语种继续
                if (!string.IsNullOrWhiteSpace(cfg.CustomLanguage))
                {
                    cfg.CustomLanguage = "";
                    int lastIdx = IndexOf(quick, Translation.NormalizeLang(cfg.LastQuickLanguage));
                    if (lastIdx < 0) lastIdx = IndexOf(quick, Translation.NormalizeLang(cfg.TargetLanguage));
                    if (lastIdx < 0) lastIdx = 0;
                    int nidx = ((lastIdx + dir) % quick.Count + quick.Count) % quick.Count;
                    cfg.TargetLanguage = quick[nidx].Code;
                    cfg.LastQuickLanguage = quick[nidx].Code;
                    Plugin.Store?.SaveConfig();
                    return;
                }

                int idx = IndexOf(quick, Translation.NormalizeLang(cfg.TargetLanguage));
                if (idx < 0)
                {
                    // 当前目标不在快捷列表（或服务商不支持）：从首个/末个快捷语种开始
                    idx = dir > 0 ? -1 : quick.Count;
                    idx = ((idx + dir) % quick.Count + quick.Count) % quick.Count;
                }
                else
                {
                    idx = ((idx + dir) % quick.Count + quick.Count) % quick.Count;
                }
                cfg.TargetLanguage = quick[idx].Code;
                cfg.LastQuickLanguage = quick[idx].Code;
                Plugin.Store?.SaveConfig();
            }
            catch { }
        }

        private static int IndexOf(List<TranslateLang> list, string code)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Code, code, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }
}
