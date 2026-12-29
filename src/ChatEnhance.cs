using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace DeadlyTrickTranslator
{
    /// <summary>普通聊天增强：emoji shortcode、超链接（蓝色 + Ctrl+点击）、图片（主机校验/压缩后经本地 HTTP 中转，客户端以图片浮窗显示）。
    /// 所有内容均不参与翻译：图片 token 直接发送，链接/emoji 保留原样。</summary>
    internal static class ChatEnhance
    {
        private static readonly HashSet<string> ValidTlds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "com","cn","net","org","io","cc","me","tv","co","xyz","top","info","biz","app","dev","link","site","online",
            "tech","cloud","fun","pro","edu","gov","gg","vip","be","us","uk","de","jp","fr","ru","kr","hk","tw","so","la",
            "ly","to","ai","sh","im","it","es","ca","au","br","in","nl","se","no","fi","pl","eu","icu","club","work","life",
            "world","live","news","store","shop","art","design","blog","fans","ink","one","mobi","asia","name","wang","xin",
            "ren","pub","bid","loan","win","men","date","party","science","trade","webcam","cyou","buzz","page","wiki","space"
        };
        private const string UrlPattern = @"(https?://[^\s<>]+|(?<![\w@.])(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,}(?::\d{1,5})?(?:/[^\s<>]*)?)";
        private static readonly Regex UrlRegex = new Regex(UrlPattern, RegexOptions.Compiled);
        private static readonly Dictionary<TMP_Text, string> LastEnhanced = new Dictionary<TMP_Text, string>();

        /// <summary>提取文本中所有链接并规范化为 http/https URL（含不带协议的裸域名）。</summary>
        public static List<string> ExtractNormalizedUrls(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            try
            {
                foreach (Match m in UrlRegex.Matches(text))
                {
                    string url = m.Value.TrimEnd('。', '，', ',', '.', ')', '）', ']', '】', ';', '；', '！', '!', '?', '？');
                    if (url.Length == 0) continue;
                    bool explicitScheme = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                    if (!explicitScheme)
                    {
                        string host = url;
                        int slash = host.IndexOf('/');
                        if (slash >= 0) host = host.Substring(0, slash);
                        int colon = host.IndexOf(':');
                        if (colon >= 0) host = host.Substring(0, colon);
                        int dot = host.LastIndexOf('.');
                        string tld = dot >= 0 ? host.Substring(dot + 1) : "";
                        if (!ValidTlds.Contains(tld)) continue;
                        url = "https://" + url;
                    }
                    if (!list.Contains(url)) list.Add(url);
                }
            }
            catch { }
            return list;
        }

        /// <summary>去掉消息中的图片 token [IMG:url]，图片不参与翻译。</summary>
        public static string StripImageTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                string s = Regex.Replace(text, @"\[图片\][\u200B\u2060]{80}", "");
                s = Regex.Replace(s, @"(?:<alpha=#00>)?\[IMG:https?://[^\]\s]+\](?:</alpha>)?(?:\[图片\])?", "");
                return s.Trim();
            }
            catch { return text; }
        }

        private const char ImgBit0 = '\u200B';
        private const char ImgBit1 = '\u2060';

        /// <summary>把 图片地址（IP 4B + 端口 2B + 哈希 4B = 80bit）编码为 [图片] 后的 80 个零宽字符；
        /// 非模组玩家只看到 [图片]，模组客户端可解码并内嵌显示图片。</summary>
        public static string EncodeImageToken(string ip, int port, string hash8)
        {
            try
            {
                byte[] ipBytes = IPAddress.Parse(ip).GetAddressBytes();
                if (ipBytes.Length != 4) return "[图片]";
                byte[] portBytes = BitConverter.GetBytes((ushort)port);
                byte[] hashBytes = new byte[4];
                for (int i = 0; i < 4; i++) hashBytes[i] = Convert.ToByte(hash8.Substring(i * 2, 2), 16);
                var sb = new StringBuilder("[图片]");
                AppendBits(sb, ipBytes);
                AppendBits(sb, portBytes);
                AppendBits(sb, hashBytes);
                return sb.ToString();
            }
            catch { return "[图片]"; }
        }

        private static void AppendBits(StringBuilder sb, byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
                for (int b = 7; b >= 0; b--)
                    sb.Append(((data[i] >> b) & 1) == 1 ? ImgBit1 : ImgBit0);
        }

        private const byte RemoteTokenMarker = 0; // 合法 IPv4 首字节不会是 0，用作远程图床 token 标记

        /// <summary>远程图床 token：80bit = [0][provider][8 字节 ASCII id]；接收端拼成 https://iili.io/&lt;id&gt;.jpg。</summary>
        public static string EncodeRemoteImageToken(int provider, string id)
        {
            try
            {
                byte[] all = new byte[10];
                all[0] = RemoteTokenMarker;
                all[1] = (byte)provider;
                string safe = (id ?? "").Trim();
                if (safe.Length > 8) safe = safe.Substring(0, 8);
                byte[] idBytes = Encoding.ASCII.GetBytes(safe);
                for (int i = 0; i < idBytes.Length && i < 8; i++) all[2 + i] = idBytes[i];
                var sb = new StringBuilder("[图片]");
                AppendBits(sb, all);
                return sb.ToString();
            }
            catch { return "[图片]"; }
        }

        public static string DecodeImageToken(string bits)
        {
            try
            {
                if (string.IsNullOrEmpty(bits) || bits.Length < 80) return null;
                byte[] all = new byte[10];
                for (int i = 0; i < 80; i++)
                {
                    if (bits[i] == ImgBit1) all[i / 8] |= (byte)(1 << (7 - (i % 8)));
                    else if (bits[i] != ImgBit0) return null;
                }
                if (all[0] == RemoteTokenMarker)
                {
                    int prov = all[1];
                    var idb = new StringBuilder();
                    for (int i = 2; i < 10; i++)
                    {
                        if (all[i] == 0) continue;
                        if (all[i] < 0x21 || all[i] > 0x7E) return null;
                        idb.Append((char)all[i]);
                    }
                    string id = idb.ToString();
                    if (id.Length < 1 || id.Length > 8 || !Regex.IsMatch(id, "^[A-Za-z0-9]+$")) return null;
                    if (prov == ImageHost.ProviderFreeImage) return "https://iili.io/" + id + ".jpg";
                    return null;
                }
                string ip = all[0] + "." + all[1] + "." + all[2] + "." + all[3];
                int port = BitConverter.ToUInt16(all, 4);
                if (port <= 0) return null;
                string hash = "";
                for (int i = 6; i < 10; i++) hash += all[i].ToString("x2");
                return "http://" + ip + ":" + port + "/img/" + hash + ".jpg";
            }
            catch { return null; }
        }

        /// <summary>判断消息是否包含图片 token（新零宽编码或旧 [IMG:url]）。</summary>
        public static bool ContainsImageToken(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            try { return Regex.IsMatch(text, @"\[图片\][\u200B\u2060]{80}") || Regex.IsMatch(text, @"\[IMG:https?://"); }
            catch { return false; }
        }

        private static readonly Dictionary<string, string> EmojiMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {":smile:", "😄"}, {":grin:", "😁"}, {":joy:", "😂"}, {":rofl:", "🤣"}, {":wink:", "😉"},
            {":heart:", "❤️"}, {":thumbsup:", "👍"}, {":thumbsdown:", "👎"}, {":ok:", "👌"}, {":clap:", "👏"},
            {":fire:", "🔥"}, {":star:", "⭐"}, {":cry:", "😭"}, {":sob:", "😭"}, {":angry:", "😠"},
            {":think:", "🤔"}, {":cool:", "😎"}, {":party:", "🥳"}, {":skull:", "💀"}, {":ghost:", "👻"},
            {":cat:", "🐱"}, {":dog:", "🐶"}, {":music:", "🎵"}, {":heart_eyes:", "😍"}, {":sweat:", "😅"},
            {":wave:", "👋"}, {":pray:", "🙏"}, {":eyes:", "👀"}, {":100:", "💯"}, {":question:", "❓"},
            {":exclamation:", "❗"}, {":check:", "✅"}, {":cross:", "❌"}, {":sparkles:", "✨"}, {":tada:", "🎉"}
        };

        public static string ExpandEmoji(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf(':') < 0) return text;
            string s = text;
            foreach (var kv in EmojiMap)
                if (s.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    s = Regex.Replace(s, Regex.Escape(kv.Key), kv.Value, RegexOptions.IgnoreCase);
            return s;
        }

        /// <summary>增强 TMP 文本：emoji shortcode 展开、图片 token 转为 [图片] 并触发图片浮窗、URL 变蓝色超链接（Ctrl+点击打开）。</summary>
        public static void EnhanceTmpText(TMP_Text tmp)
        {
            try
            {
                if (tmp == null) return;
                string raw = tmp.text ?? "";
                string lastRaw;
                if (LastEnhanced.TryGetValue(tmp, out lastRaw) && lastRaw == raw) return;
                ImageOverlayManager.PrepareTmp(tmp);
                if (raw.Length == 0) { LastEnhanced[tmp] = raw; return; }
                string text = ExpandEmoji(raw);
                bool inlineAttached = false;
                string withoutTokens = Regex.Replace(text, @"\[图片\][\u200B\u2060]{80}", "");
                withoutTokens = Regex.Replace(withoutTokens, @"(?:<alpha=#00>)?\[IMG:https?://[^\]\s]+\](?:</alpha>)?(?:\[图片\])?", "").Trim();
                bool hasOtherText = withoutTokens.Length > 0;
                // 1a) 处理不可见 Unicode 编码的图片 token：[图片] + 80 个零宽字符（非模组玩家只看到 [图片]）
                text = Regex.Replace(text, @"\[图片\]([\u200B\u2060]{80})", m =>
                {
                    string url = DecodeImageToken(m.Groups[1].Value);
                    if (string.IsNullOrEmpty(url)) return "[图片]";
                    string tool, detail;
                    if (ChatSecurity.CheckUrl(url, out tool, out detail))
                    {
                        ChatSecurity.NotifyBlocked(tool, "外链图片：" + detail, ChatSecurity.SideLabel());
                        return "\u0002";
                    }
                    if (ImageOverlayManager.ScheduleInlineImage(tmp, url, hasOtherText))
                    {
                        inlineAttached = true;
                        return "\u0001"; // 先保留 [图片] 占位，加载成功后由 ApplyInlineTexture 清空
                    }
                    return "[图片]";
                });
                // 1b) 兼容旧 token
                text = Regex.Replace(text, @"(?:<alpha=#00>)?\[IMG:(https?://[^\]\s]+)\](?:</alpha>)?(?:\[图片\])?", m =>
                {
                    string url = m.Groups[1].Value;
                    string tool, detail;
                    if (ChatSecurity.CheckUrl(url, out tool, out detail))
                    {
                        ChatSecurity.NotifyBlocked(tool, "外链图片：" + detail, ChatSecurity.SideLabel());
                        return "\u0002";
                    }
                    if (ImageOverlayManager.ScheduleInlineImage(tmp, url, hasOtherText))
                    {
                        inlineAttached = true;
                        return "\u0001"; // 先保留 [图片] 占位，加载成功后由 ApplyInlineTexture 清空
                    }
                    ImageOverlayManager.Enqueue(url);
                    return "\u0001";
                });
                // 2) 转义富文本字符后识别链接（http/https 与不带协议的网络域名）
                bool hasUrl = false;
                try { hasUrl = UrlRegex.IsMatch(text); } catch { }
                if (hasUrl)
                {
                    text = text.Replace("<", "＜").Replace(">", "＞");
                    text = UrlRegex.Replace(text, m =>
                    {
                        string rawVal = m.Value;
                        string url = rawVal.TrimEnd('。', '，', ',', '.', ')', '）', ']', '】', ';', '；', '！', '!', '?', '？');
                        string suffix = rawVal.Substring(url.Length);
                        if (url.Length == 0) return rawVal;
                        bool explicitScheme = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                        string normalized = url;
                        if (!explicitScheme)
                        {
                            // 校验裸域名的 TLD，避免把文件名/小数/缩写误判为网址
                            string host = url;
                            int slash = host.IndexOf('/');
                            if (slash >= 0) host = host.Substring(0, slash);
                            int colon = host.IndexOf(':');
                            if (colon >= 0) host = host.Substring(0, colon);
                            int dot = host.LastIndexOf('.');
                            string tld = dot >= 0 ? host.Substring(dot + 1) : "";
                            if (!ValidTlds.Contains(tld)) return rawVal;
                            normalized = "https://" + url;
                        }
                        string tool, detail;
                        if (ChatSecurity.CheckUrl(normalized, out tool, out detail))
                        {
                            ChatSecurity.NotifyBlocked(tool, detail, ChatSecurity.SideLabel());
                            return "<color=#FF6B6B>[已屏蔽风险链接]</color>" + suffix;
                        }
                        return "<color=#4DA3FF><link=\"" + normalized + "\">" + url + "</link></color>" + suffix;
                    });
                }
                text = text.Replace("\u0001", "<color=#4DA3FF>[图片]</color>");
                text = text.Replace("\u0002", "<color=#FF6B6B>[已屏蔽风险图片]</color>");
                if (text != raw || hasUrl || inlineAttached)
                {
                    tmp.richText = true;
                    if (text != raw) tmp.text = text;
                    tmp.raycastTarget = true;
                    var opener = tmp.GetComponent<LinkOpener>();
                    if (opener == null) opener = tmp.gameObject.AddComponent<LinkOpener>();
                    opener.Text = tmp;
                    LinkClickManager.Register(tmp);
                }
                if (LastEnhanced.Count > 512)
                {
                    var dead = new List<TMP_Text>();
                    foreach (var kv in LastEnhanced) if (kv.Key == null) dead.Add(kv.Key);
                    for (int di = 0; di < dead.Count; di++) LastEnhanced.Remove(dead[di]);
                    if (LastEnhanced.Count > 1024) LastEnhanced.Clear();
                }
                LastEnhanced[tmp] = tmp.text ?? "";
            }
            catch { }
        }
    }

    /// <summary>全局 Ctrl+点击链接打开：不依赖 UI 射线命中（避免文字被父级透明 Image/Button 挡住导致点击无效）。
    /// 每帧检测 Ctrl+左键，对所有已增强的 TMP 文本做链接命中测试或文本矩形兜底。</summary>
    internal static class LinkClickManager
    {
        private static readonly List<TMP_Text> Texts = new List<TMP_Text>();
        private static float _lastOpenAt;

        public static void Register(TMP_Text t)
        {
            try
            {
                if (t == null) return;
                if (Texts.Contains(t)) return;
                if (Texts.Count > 800) Texts.RemoveAt(0);
                Texts.Add(t);
            }
            catch { }
        }

        private static void Open(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return;
                if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return;
                float now = Time.realtimeSinceStartup;
                if (now - _lastOpenAt < 0.4f) return;
                _lastOpenAt = now;
                Application.OpenURL(url);
                DebugLog.Add("TRANS", "打开超链接：" + url);
            }
            catch { }
        }

        public static void Tick()
        {
            try
            {
                if (!Input.GetMouseButtonDown(0)) return;
                if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
                Vector3 mouse = Input.mousePosition;
                for (int i = Texts.Count - 1; i >= 0; i--)
                {
                    var t = Texts[i];
                    if (t == null) { Texts.RemoveAt(i); continue; }
                    if (!t.isActiveAndEnabled || !t.gameObject.activeInHierarchy) continue;
                    Camera cam = null;
                    try
                    {
                        var c = t.GetComponentInParent<Canvas>();
                        if (c != null && c.renderMode != RenderMode.ScreenSpaceOverlay) cam = c.worldCamera;
                    }
                    catch { }
                    int idx = -1;
                    try { idx = TMP_TextUtilities.FindIntersectingLink(t, mouse, cam); } catch { }
                    if (idx >= 0 && t.textInfo != null && idx < t.textInfo.linkCount)
                    {
                        string url = t.textInfo.linkInfo[idx].GetLinkID();
                        if (!string.IsNullOrEmpty(url)) { Open(url); return; }
                    }
                    // 兜底：Ctrl+点击落在文本矩形内但 TMP 链接索引未命中，打开文本中的第一个链接
                    bool inside = false;
                    try { inside = RectTransformUtility.RectangleContainsScreenPoint(t.rectTransform, mouse, cam); } catch { }
                    if (inside)
                    {
                        try
                        {
                            var links = ChatEnhance.ExtractNormalizedUrls(t.text ?? "");
                            if (links.Count > 0) { Open(links[0]); return; }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    /// <summary>点击聊天内嵌图片缩略图：放大查看。</summary>
    internal sealed class InlineImageClick : MonoBehaviour, IPointerClickHandler
    {
        public string Url;
        public bool HasText;
        public bool Failed;
        public bool Applied;
        public string OriginalText;
        public float BaseBubbleW;
        public float BaseBubbleH;
        public float BaseRootH;
        public float CurBubbleH;
        public float CurRootH;
        public RectTransform Bubble;
        public TMPro.TMP_Text ChatText;
        public void OnPointerClick(PointerEventData eventData)
        {
            try { ImageOverlayManager.OpenOverlayForUrl(Url); } catch { }
        }
    }

    /// <summary>Ctrl+点击蓝色链接打开浏览器（仅 http/https）。</summary>
    internal sealed class LinkOpener : MonoBehaviour, IPointerClickHandler
    {
        public TMP_Text Text;

        public void OnPointerClick(PointerEventData eventData)
        {
            try
            {
                if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
                if (Text == null) return;
                Camera cam = eventData != null ? eventData.pressEventCamera : null;
                int idx = TMP_TextUtilities.FindIntersectingLink(Text, Input.mousePosition, cam);
                if (idx < 0 && cam != null) idx = TMP_TextUtilities.FindIntersectingLink(Text, Input.mousePosition, null);
                if (idx < 0 && Camera.main != null) idx = TMP_TextUtilities.FindIntersectingLink(Text, Input.mousePosition, Camera.main);
                string url = null;
                if (idx >= 0 && idx < Text.textInfo.linkCount)
                {
                    var info = Text.textInfo.linkInfo[idx];
                    url = info.GetLinkID();
                }
                // 兜底：TMP 链接索引未命中时，Ctrl+点击文本中任意位置打开第一个 http/https 链接
                if (string.IsNullOrEmpty(url))
                {
                    try
                    {
                        var links = ChatEnhance.ExtractNormalizedUrls(Text.text ?? "");
                        if (links.Count > 0) url = links[0];
                    }
                    catch { }
                }
                if (string.IsNullOrEmpty(url)) return;
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    Application.OpenURL(url);
            }
            catch { }
        }
    }

    /// <summary>主机图片中转与图片消息发送/接收：校验、重编码压缩、本地只读 HTTP 服务（/img/<hash>.jpg）。</summary>
    internal static class ImageOverlayManager
    {
        public static volatile string ImageStatus = "";
        public static bool SendWindowVisible;
        private static float _lastHotkey;

        private static readonly ConcurrentQueue<string> PendingUrls = new ConcurrentQueue<string>();
        private static readonly List<ImageEntry> Images = new List<ImageEntry>();
        private static readonly Dictionary<string, Texture2D> TexCache = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, List<Action<Texture2D>>> InlineWaiters = new Dictionary<string, List<Action<Texture2D>>>();

        private sealed class PendingInline { public TMP_Text Tmp; public string Url; public bool HasText; }
        private static readonly List<PendingInline> PendingInlineList = new List<PendingInline>();
        private sealed class PendingApply { public GameObject Go; public Texture2D Tex; }
        private static readonly List<PendingApply> PendingApplyList = new List<PendingApply>();

        private static bool IsTextVisible(TMP_Text tmp)
        {
            try
            {
                if (tmp == null || !tmp.gameObject.activeInHierarchy) return false;
                var t = tmp.transform;
                int guard = 0;
                while (t != null && guard++ < 16)
                {
                    var cg = t.GetComponent<CanvasGroup>();
                    if (cg != null && cg.alpha < 0.5f) return false;
                    t = t.parent;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>聊天框未打开时延迟挂载内嵌图片，等聊天框可见后再显示，避免关闭状态图片残留/堆积。</summary>
        public static bool ScheduleInlineImage(TMP_Text tmp, string url, bool hasOtherText)
        {
            try
            {
                if (tmp == null || string.IsNullOrEmpty(url)) return false;
                if (IsTextVisible(tmp))
                    return AttachInlineImage(tmp, url, hasOtherText);
                for (int i = 0; i < PendingInlineList.Count; i++)
                    if (PendingInlineList[i].Tmp == tmp && PendingInlineList[i].Url == url) return true;
                PendingInlineList.Add(new PendingInline { Tmp = tmp, Url = url, HasText = hasOtherText });
                return true;
            }
            catch { return false; }
        }

        /// <summary>消息条目复用（尤其聊天关闭时的 2 个预览槽）前清除旧内嵌图片并恢复气泡尺寸，防止旧图残留到别人的文本下方。</summary>
        public static void PrepareTmp(TMP_Text tmp)
        {
            try
            {
                if (tmp == null) return;
                for (int i = PendingInlineList.Count - 1; i >= 0; i--)
                    if (PendingInlineList[i].Tmp == tmp) PendingInlineList.RemoveAt(i);
                var bubble = tmp.transform.parent as RectTransform;
                if (bubble == null) return;
                var arr = bubble.GetComponentsInChildren<InlineImageClick>(true);
                for (int i = 0; i < arr.Length; i++)
                {
                    var c = arr[i];
                    if (c == null || c.ChatText != tmp) continue;
                    UnityEngine.Object.Destroy(c.gameObject);
                }
                try { tmp.verticalAlignment = VerticalAlignmentOptions.Middle; } catch { }
            }
            catch { }
        }

        private static void RestoreBubble(InlineImageClick c)
        {
            try
            {
                if (c == null) return;
                var bubble = c.Bubble != null ? c.Bubble : c.transform.parent as RectTransform;
                if (bubble != null && c.BaseBubbleH > 0f)
                    bubble.sizeDelta = new Vector2(c.BaseBubbleW > 0f ? c.BaseBubbleW : bubble.sizeDelta.x, c.BaseBubbleH);
                var root = bubble != null ? bubble.parent as RectTransform : null;
                if (root != null && c.BaseRootH > 0f)
                    root.sizeDelta = new Vector2(root.sizeDelta.x, c.BaseRootH);
                c.CurBubbleH = c.BaseBubbleH;
                c.CurRootH = c.BaseRootH;
                c.Applied = false;
                if (c.ChatText != null) c.ChatText.verticalAlignment = VerticalAlignmentOptions.Middle;
            }
            catch { }
        }

        /// <summary>把图片尺寸/状态文本写回气泡并同步父级高度，保证文字不超出气泡。</summary>
        private static void SetBubbleLayout(InlineImageClick c, float width, float height)
        {
            try
            {
                if (c == null) return;
                var bubble = c.Bubble != null ? c.Bubble : c.transform.parent as RectTransform;
                if (bubble == null) return;
                if (c.BaseBubbleH <= 0f)
                {
                    c.BaseBubbleW = bubble.sizeDelta.x;
                    c.BaseBubbleH = bubble.sizeDelta.y;
                    var r0 = bubble.parent as RectTransform;
                    c.BaseRootH = r0 != null ? r0.sizeDelta.y : 0f;
                    c.CurBubbleH = c.BaseBubbleH;
                    c.CurRootH = c.BaseRootH;
                }
                float oldH = c.CurBubbleH > 0f ? c.CurBubbleH : bubble.sizeDelta.y;
                float delta = height - oldH;
                bubble.sizeDelta = new Vector2(width, height);
                var root = bubble.parent as RectTransform;
                if (root != null)
                {
                    float targetRoot = Mathf.Max(29f, (c.BaseRootH > 0f ? c.BaseRootH : root.sizeDelta.y) + (height - c.BaseBubbleH));
                    root.sizeDelta = new Vector2(root.sizeDelta.x, targetRoot);
                    c.CurRootH = targetRoot;
                }
                c.CurBubbleH = height;
            }
            catch { }
        }

        /// <summary>Steam P2P 接收完整图片后回调：直接应用到匹配该 hash 的内嵌图片消息。</summary>
        /// <summary>供 Steam P2P：主机端启动图片中继 HTTP 服务。</summary>
        public static void EnsureHostRelayPublic()
        {
            try { EnsureServerStarted(); } catch { }
        }

        /// <summary>本机所有可用图片地址（顺序：配置的公网/DDNS → 物理局域网 IP → 其它/虚拟局域网 IP）。</summary>
        public static List<string> GetCandidateAddresses()
        {
            var list = new List<string>();
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                string pub = cfg != null ? (cfg.ChatImagePublicIP ?? "").Trim() : "";
                if (pub.Length > 0 && !list.Contains(pub)) list.Add(pub);
            }
            catch { }
            try
            {
                string lan = GetLanIp();
                if (!string.IsNullOrEmpty(lan) && lan != "127.0.0.1" && !list.Contains(lan)) list.Add(lan);
            }
            catch { }
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var ipProps = nic.GetIPProperties();
                    if (ipProps == null || ipProps.UnicastAddresses == null) continue;
                    foreach (var ua in ipProps.UnicastAddresses)
                    {
                        if (ua == null || ua.Address == null || ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                        if (!list.Contains(ip)) list.Add(ip);
                    }
                }
            }
            catch { }
            return list;
        }

        public static void OnSteamImageReady(string hash, byte[] bytes)
        {
            try
            {
                // 主机端同时把图片写入自己的中继目录，供其他玩家通过主机 HTTP 回退获取
                if (Gate.HostActive() && !string.IsNullOrEmpty(hash) && bytes != null && bytes.Length > 100)
                {
                    try
                    {
                        string f = Path.Combine(ImageDir, hash + ".jpg");
                        if (!File.Exists(f)) File.WriteAllBytes(f, bytes);
                        _wasHostImageUser = true;
                        EnforceImageCacheLimit(f);
                        EnsureServerStarted();
                    }
                    catch { }
                }
                var tex = LoadTextureLimited(bytes);
                if (tex == null) return;
                var all = UnityEngine.Object.FindObjectsOfType<InlineImageClick>();
                for (int i = 0; i < all.Length; i++)
                {
                    var c = all[i];
                    if (c == null || string.IsNullOrEmpty(c.Url)) continue;
                    if (c.Url.IndexOf(hash + ".jpg", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    TexCache[c.Url] = tex;
                    ApplyInlineIfVisible(c, tex);
                }
            }
            catch (Exception e) { Plugin.LogOnce("steamimg.apply", e); }
        }

        /// <summary>聊天框关闭/隐藏时不改气泡布局，等文字可见后再应用图片，避免图片挂到错误位置。</summary>
        private static void ApplyInlineIfVisible(InlineImageClick c, Texture2D tex)
        {
            try
            {
                if (c == null || tex == null) return;
                if (c.ChatText != null && IsTextVisible(c.ChatText))
                {
                    ApplyInlineTexture(c.gameObject, tex);
                }
                else
                {
                    for (int i = 0; i < PendingApplyList.Count; i++)
                    {
                        if (PendingApplyList[i].Go == c.gameObject) { PendingApplyList[i].Tex = tex; return; }
                    }
                    PendingApplyList.Add(new PendingApply { Go = c.gameObject, Tex = tex });
                }
            }
            catch { }
        }

        private static void ProcessPendingInline()
        {
            try
            {
                for (int i = PendingInlineList.Count - 1; i >= 0; i--)
                {
                    var p = PendingInlineList[i];
                    if (p.Tmp == null) { PendingInlineList.RemoveAt(i); continue; }
                    if (!IsTextVisible(p.Tmp)) continue;
                    PendingInlineList.RemoveAt(i);
                    AttachInlineImage(p.Tmp, p.Url, p.HasText);
                }
                for (int i = PendingApplyList.Count - 1; i >= 0; i--)
                {
                    var pa = PendingApplyList[i];
                    if (pa.Go == null) { PendingApplyList.RemoveAt(i); continue; }
                    var c = pa.Go.GetComponent<InlineImageClick>();
                    if (c == null) { PendingApplyList.RemoveAt(i); continue; }
                    if (c.ChatText == null || !IsTextVisible(c.ChatText)) continue;
                    PendingApplyList.RemoveAt(i);
                    ApplyInlineTexture(pa.Go, pa.Tex);
                }
            }
            catch { }
        }

        /// <summary>在聊天消息气泡内直接嵌入图片缩略图；返回是否已挂载到气泡。</summary>
        public static bool AttachInlineImage(TMP_Text tmp, string url, bool hasOtherText = true)
        {
            try
            {
                if (tmp == null || string.IsNullOrEmpty(url)) return false;
                var bubble = tmp.transform.parent as RectTransform;
                if (bubble == null) return false;
                var existing = bubble.GetComponentsInChildren<InlineImageClick>(true);
                for (int i = 0; i < existing.Length; i++)
                    if (existing[i] != null && existing[i].Url == url) return true;
                var go = new GameObject("DT_InlineImage", typeof(RectTransform));
                go.layer = tmp.gameObject.layer;
                go.transform.SetParent(bubble, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = new Vector2(0f, 0f);
                rt.sizeDelta = new Vector2(2f, 2f);
                var raw = go.AddComponent<RawImage>();
                raw.raycastTarget = true;
                raw.color = new Color(1f, 1f, 1f, 0.01f);
                var click = go.AddComponent<InlineImageClick>();
                click.Url = url;
                click.HasText = hasOtherText;
                click.Bubble = bubble;
                click.ChatText = tmp;
                try { click.OriginalText = tmp.text; } catch { }
                var bubbleRoot = bubble.parent as RectTransform;
                click.BaseBubbleW = bubble.sizeDelta.x;
                click.BaseBubbleH = bubble.sizeDelta.y;
                click.BaseRootH = bubbleRoot != null ? bubbleRoot.sizeDelta.y : 0f;
                click.CurBubbleH = click.BaseBubbleH;
                click.CurRootH = click.BaseRootH;
                Texture2D cached;
                if (TexCache.TryGetValue(url, out cached) && cached != null)
                {
                    ApplyInlineIfVisible(click, cached);
                }
                else
                {
                    List<Action<Texture2D>> list;
                    if (!InlineWaiters.TryGetValue(url, out list))
                    {
                        list = new List<Action<Texture2D>>();
                        InlineWaiters[url] = list;
                    }
                    var captured = click;
                    list.Add(t => { if (captured != null) ApplyInlineIfVisible(captured, t); });
                    Enqueue(url);
                }
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("chatimg.inline.attach", e); return false; }
        }

        private static void ApplyInlineTexture(GameObject go, Texture2D tex)
        {
            try
            {
                if (go == null || tex == null) return;
                var raw = go.GetComponent<RawImage>();
                var rt = go.GetComponent<RectTransform>();
                var click = go.GetComponent<InlineImageClick>();
                if (raw == null || rt == null) return;
                raw.texture = tex;
                raw.color = Color.white;
                if (click != null) click.Failed = false;
                var bubble = go.transform.parent as RectTransform;
                if (bubble == null) return;
                bool hasText = click == null || click.HasText;

                // 图片缩略图尺寸：根据气泡/屏幕自适应
                float maxW = 240f;
                float maxH = 180f;
                float scale = Mathf.Min(maxW / Mathf.Max(1, tex.width), maxH / Mathf.Max(1, tex.height));
                if (scale > 1f) scale = 1f;
                float w = Mathf.Max(1f, tex.width * scale);
                float h = Mathf.Max(1f, tex.height * scale);

                float baseW = click != null && click.BaseBubbleW > 0f ? click.BaseBubbleW : bubble.sizeDelta.x;
                float baseH = click != null && click.BaseBubbleH > 0f ? click.BaseBubbleH : bubble.sizeDelta.y;
                float newH, newW, imgY;
                if (hasText)
                {
                    // 文字保留在气泡顶部，图片排在文字下方；气泡保持足够宽度避免文字被挤到气泡外
                    if (click != null && click.ChatText != null)
                        click.ChatText.verticalAlignment = VerticalAlignmentOptions.Top;
                    newH = baseH + h + 10f;
                    newW = Mathf.Min(Mathf.Max(baseW, 24f + w), 407f);
                    imgY = -(baseH + 2f);
                }
                else
                {
                    // 纯图片消息：气泡贴合图片尺寸，不修改文字 RectTransform 尺寸（避免复用/重试时文字溢出）
                    newH = h + 12f;
                    newW = 24f + w;
                    imgY = -6f;
                    if (click != null && click.ChatText != null)
                    {
                        click.ChatText.verticalAlignment = VerticalAlignmentOptions.Middle;
                        try { click.ChatText.text = ""; } catch { }
                    }
                }
                rt.sizeDelta = new Vector2(w, h);
                rt.anchoredPosition = new Vector2(12f, imgY);
                if (click != null)
                {
                    click.Applied = true;
                    SetBubbleLayout(click, newW, newH);
                }
                else
                {
                    bubble.sizeDelta = new Vector2(newW, newH);
                    var root0 = bubble.parent as RectTransform;
                    if (root0 != null)
                    {
                        float deltaH = newH - baseH;
                        root0.sizeDelta = new Vector2(root0.sizeDelta.x, Mathf.Max(29f, root0.sizeDelta.y + deltaH));
                    }
                }
                var root = bubble.parent as RectTransform;
                // 布局刷新 + 让聊天滚动到底部，避免新图片在视口下方被截断
                try
                {
                    Canvas.ForceUpdateCanvases();
                    LayoutRebuilder.ForceRebuildLayoutImmediate(bubble);
                    if (root != null) LayoutRebuilder.ForceRebuildLayoutImmediate(root);
                    var sr = go.GetComponentInParent<ScrollRect>();
                    if (sr != null && Plugin.Instance != null)
                        Plugin.Instance.StartCoroutine(CoScrollBottom(sr));
                    else if (sr != null)
                        sr.verticalNormalizedPosition = 0f;
                }
                catch { }
            }
            catch (Exception e) { Plugin.LogOnce("chatimg.inline.apply", e); }
        }

        private static IEnumerator CoScrollBottom(ScrollRect sr)
        {
            yield return null;
            try
            {
                Canvas.ForceUpdateCanvases();
                if (sr != null && sr.content != null) LayoutRebuilder.ForceRebuildLayoutImmediate(sr.content);
                Canvas.ForceUpdateCanvases();
                if (sr != null) sr.verticalNormalizedPosition = 0f;
            }
            catch { }
        }

        /// <summary>失败/重试占位文本：按文本实际宽高重算气泡和父级高度，避免文字超出气泡。</summary>
        private static void ShowInlineStatus(InlineImageClick c, string message)
        {
            try
            {
                if (c == null) return;
                var tmp = c.ChatText;
                var bubble = c.Bubble != null ? c.Bubble : (tmp != null ? tmp.transform.parent as RectTransform : null);
                if (tmp == null || bubble == null) return;
                if (c.BaseBubbleH <= 0f)
                {
                    c.BaseBubbleW = bubble.sizeDelta.x;
                    c.BaseBubbleH = bubble.sizeDelta.y;
                    var r0 = bubble.parent as RectTransform;
                    c.BaseRootH = r0 != null ? r0.sizeDelta.y : 0f;
                    c.CurBubbleH = c.BaseBubbleH;
                    c.CurRootH = c.BaseRootH;
                }
                tmp.richText = true;
                tmp.enableAutoSizing = false;
                try { tmp.fontSize = 18f; } catch { }
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.verticalAlignment = VerticalAlignmentOptions.Middle;
                tmp.text = message ?? "";
                float prefW = 0f, prefH = 0f;
                try
                {
                    Vector2 pv = tmp.GetPreferredValues(tmp.text, 380f, 0f);
                    prefW = pv.x; prefH = pv.y;
                }
                catch { }
                if (float.IsNaN(prefW) || prefW <= 0f) prefW = Mathf.Min(380f, Mathf.Max(24f, (message ?? "").Length * 18f));
                if (float.IsNaN(prefH) || prefH <= 0f) prefH = 24f;
                float newW = Mathf.Min(407f, Mathf.Max(60f, Mathf.Ceil(prefW) + 27f));
                if (c.HasText && c.BaseBubbleW > 0f) newW = Mathf.Max(newW, Mathf.Min(c.BaseBubbleW, 407f));
                float newH = Mathf.Max(35f, Mathf.Ceil(prefH) + 8f);
                SetBubbleLayout(c, newW, newH);
                var raw = c.GetComponent<RawImage>();
                if (raw != null) { raw.texture = null; raw.color = new Color(1f, 1f, 1f, 0.01f); }
                c.Applied = false;
            }
            catch { }
        }

        private static void FailInlineWaiters(string url, string message)
        {
            try
            {
                List<Action<Texture2D>> list;
                if (InlineWaiters.TryGetValue(url, out list))
                {
                    InlineWaiters.Remove(url);
                    for (int i = 0; i < list.Count; i++) { /* 保留等待者以便重试不清除列表? 直接改为文本提示 */ }
                }
                var all = UnityEngine.Object.FindObjectsOfType<InlineImageClick>();
                for (int i = 0; i < all.Length; i++)
                {
                    var c = all[i];
                    if (c != null && c.Url == url && c.ChatText != null)
                    {
                        c.Failed = true;
                        ShowInlineStatus(c, "<color=#FF6B6B>" + message + "</color>");
                    }
                }
            }
            catch { }
        }

        private static void NotifyInlineWaiters(string url, Texture2D tex)
        {
            try
            {
                TexCache[url] = tex;
                List<Action<Texture2D>> list;
                if (InlineWaiters.TryGetValue(url, out list))
                {
                    InlineWaiters.Remove(url);
                    for (int i = 0; i < list.Count; i++)
                    {
                        try { list[i](tex); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>点击聊天内嵌图片/图片标记：放大查看。</summary>
        public static void OpenOverlayForUrl(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return;
                for (int i = 0; i < Images.Count; i++)
                {
                    if (Images[i].Url == url) { _viewIndex = i; _overlayVisible = false; _enlarged = true; return; }
                }
                Texture2D t;
                if (TexCache.TryGetValue(url, out t) && t != null)
                {
                    Images.Add(new ImageEntry { Url = url, Tex = t });
                    _viewIndex = Images.Count - 1;
                    _overlayVisible = false;
                    _enlarged = true;
                    return;
                }
                _requestedOpenUrl = url;
                Enqueue(url);
            }
            catch { }
        }
        private static int _viewIndex;
        private static bool _overlayVisible;
        private static bool _enlarged;
        private static string _requestedOpenUrl;
        private static Rect _overlayRect = new Rect(260f, 100f, 320f, 360f);
        private static Rect _sendRect = new Rect(300f, 110f, 520f, 290f);
        private static string _pathOrUrl = "";
        private static volatile bool _wasHostImageUser;
        private static Texture2D _darkTex;

        private sealed class ImageEntry { public string Url; public Texture2D Tex; public string Sender; }

        public static string ImageDir
        {
            get
            {
                string d = Path.Combine(LocalModels.AppDir, "chat_images");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static void Enqueue(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return;
            foreach (var e in Images) if (e.Url == url) { _overlayVisible = true; return; }
            PendingUrls.Enqueue(url);
        }

        private static void CheckInlineRetryClick()
        {
            try
            {
                if (!Input.GetMouseButtonDown(0)) return;
                Vector3 mouse = Input.mousePosition;
                var all = UnityEngine.Object.FindObjectsOfType<InlineImageClick>();
                for (int i = 0; i < all.Length; i++)
                {
                    var c = all[i];
                    if (c == null || !c.Failed || c.ChatText == null || !c.ChatText.gameObject.activeInHierarchy) continue;
                    Camera cam = null;
                    try
                    {
                        var canvas = c.ChatText.GetComponentInParent<Canvas>();
                        if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) cam = canvas.worldCamera;
                    }
                    catch { }
                    bool inside = false;
                    try { inside = RectTransformUtility.RectangleContainsScreenPoint(c.ChatText.rectTransform, mouse, cam); } catch { }
                    if (!inside) continue;
                    RetryInline(c);
                    return;
                }
            }
            catch { }
        }

        private static void RetryInline(InlineImageClick c)
        {
            try
            {
                if (c == null) return;
                c.Failed = false;
                string placeholder = !string.IsNullOrEmpty(c.OriginalText) ? c.OriginalText : "<color=#4DA3FF>[图片]</color>";
                ShowInlineStatus(c, placeholder);
                string url = c.Url;
                var clickRef = c;
                List<Action<Texture2D>> list;
                if (!InlineWaiters.TryGetValue(url, out list))
                {
                    list = new List<Action<Texture2D>>();
                    InlineWaiters[url] = list;
                }
                list.Add(t => { if (clickRef != null) ApplyInlineIfVisible(clickRef, t); });
                Enqueue(url);
                ImageStatus = "正在重试加载图片...";
                DebugLog.Add("IMG", "点击重试加载图片：" + url);
            }
            catch { }
        }

        public static void Tick()
        {
            try
            {
                DrainMain();
                PollFileDialog();
                ProcessPendingInline();
                CheckInlineRetryClick();
                string url;
                while (PendingUrls.TryDequeue(out url))
                {
                    if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(CoDownload(url));
                }
                float now = Time.realtimeSinceStartup;
                if (now - _lastHotkey > 0.25f)
                {
                    if (Input.GetKeyDown(KeyCode.F6)) { _lastHotkey = now; SendWindowVisible = !SendWindowVisible; }
                    // 聊天输入框聚焦时 Ctrl+V：若剪贴板是截图则直接作为图片发送（不影响文本粘贴）
                    if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V))
                    {
                        bool inputFocused = false;
                        try
                        {
                            var es = EventSystem.current;
                            if (es != null && es.currentSelectedGameObject != null && es.currentSelectedGameObject.activeInHierarchy
                                && es.currentSelectedGameObject.GetComponent<TMP_InputField>() != null)
                                inputFocused = true;
                        }
                        catch { }
                        if (inputFocused && IsClipboardImgAvailable())
                        {
                            _lastHotkey = now;
                            SendClipboardImage();
                        }
                    }
                }
            }
            catch { }
        }

        private static readonly HttpClient ImgHttp = CreateImgHttp(false);
        private static readonly HttpClient ImgHttpProxy = CreateImgHttp(true);
        private static HttpClient CreateImgHttp(bool useProxy)
        {
            try
            {
                var h = new HttpClientHandler { UseProxy = useProxy, AllowAutoRedirect = true };
                var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(12) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeadlyTrickTranslator/1.0");
                return c;
            }
            catch { return new HttpClient(); }
        }

        private static byte[] HttpGetBytes(string url)
        {
            // 先直连；失败再用系统代理重试（部分玩家网络需代理访问外链图床）
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var client = attempt == 0 ? ImgHttp : ImgHttpProxy;
                    using (var resp = client.GetAsync(url).GetAwaiter().GetResult())
                    {
                        if (!resp.IsSuccessStatusCode) continue;
                        byte[] b = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        if (b != null && b.Length > 0) return b;
                    }
                }
                catch { }
            }
            return null;
        }

        private static IEnumerator CoDownload(string url)
        {
            string st, sd;
            if (ChatSecurity.CheckUrl(url, out st, out sd))
            {
                ChatSecurity.NotifyBlocked(st, "外链图片：" + sd, ChatSecurity.SideLabel());
                yield break;
            }
            DebugLog.Add("IMG", "开始加载图片：" + url);
            // 候选地址：原 URL；如果是局域网 IP，再尝试 127.0.0.1（本机测试/回环）
            var candidates = new List<string> { url };
            try
            {
                var u = new Uri(url);
                bool isLoop = string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase);
                IPAddress ip;
                if (IPAddress.TryParse(u.Host, out ip)) isLoop = IPAddress.IsLoopback(ip);
                if (!isLoop)
                    candidates.Add("http://127.0.0.1:" + u.Port + u.PathAndQuery);
            }
            catch { }
            byte[] bytes = null;
            string lastErr = "";
            // 方案1：Steam P2P 已接收缓存
            try
            {
                string fileName = Path.GetFileName(new Uri(url).AbsolutePath);
                string hash = fileName != null && fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? fileName.Substring(0, fileName.Length - 4) : fileName;
                byte[] sb;
                if (!string.IsNullOrEmpty(hash) && SteamImageTransfer.TryGetImage(hash, out sb) && sb != null && sb.Length > 100)
                {
                    bytes = sb;
                    DebugLog.Add("IMG", "使用 Steam P2P 图片缓存：" + url);
                }
            }
            catch { }
            // 方案2/3：HTTP 回退：主机公网/DDNS → 发送者公网/DDNS → 虚拟局域网 → 局域网：统一由 SteamImageTransfer.GetHttpCandidates 提供
            if (bytes == null)
            {
                try
                {
                    string fn2 = Path.GetFileName(new Uri(url).AbsolutePath);
                    string h2 = fn2 != null && fn2.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? fn2.Substring(0, fn2.Length - 4) : fn2;
                    var extra = SteamImageTransfer.GetHttpCandidates(h2);
                    if (extra != null && extra.Count > 0)
                    {
                        int insertAt = 0;
                        for (int ei = extra.Count - 1; ei >= 0; ei--)
                        {
                            string eu = extra[ei];
                            if (!string.IsNullOrEmpty(eu) && !candidates.Contains(eu)) candidates.Insert(insertAt, eu);
                        }
                    }
                }
                catch { }
                foreach (var u in candidates)
                {
                    var task = Task.Run(() => HttpGetBytes(u));
                    while (!task.IsCompleted) yield return null;
                    if (task.IsFaulted || task.IsCanceled) { lastErr = task.IsFaulted ? task.Exception.InnerException?.Message ?? "err" : "cancel"; continue; }
                    var b = task.Result;
                    if (b != null && b.Length > 100)
                    {
                        bytes = b;
                        break;
                    }
                    lastErr = "空响应/连接失败";
                }
            }
            if (bytes == null)
            {
                // 失败重试一次（防火墙/服务尚未完全启动时）
                yield return new WaitForSecondsRealtime(1.2f);
                foreach (var u in candidates)
                {
                    var task = Task.Run(() => HttpGetBytes(u));
                    while (!task.IsCompleted) yield return null;
                    if (!task.IsFaulted && !task.IsCanceled && task.Result != null && task.Result.Length > 100) { bytes = task.Result; break; }
                }
            }
            if (bytes == null)
            {
                ImageStatus = "图片下载失败：" + lastErr;
                DebugLog.Add("IMG", "图片下载失败：" + url + " (" + lastErr + ")");
                FailInlineWaiters(url, "图片加载失败(点击重试)");
                yield break;
            }
            if (bytes.Length > 6 * 1024 * 1024) { ImageStatus = "图片过大，已忽略"; DebugLog.Add("IMG", "图片过大：" + bytes.Length); FailInlineWaiters(url, "[图片]"); yield break; }
            // 客户端检查结束之前不显示图片内容，防止中毒
            string tool, detail;
            if (ChatSecurity.CheckFile(bytes, "chat_image.jpg", out tool, out detail))
            {
                ChatSecurity.NotifyBlocked(tool, "外链图片：" + detail, ChatSecurity.SideLabel());
                ImageStatus = "安全检测已拦截图片";
                FailInlineWaiters(url, "安全检测已拦截图片");
                yield break;
            }
            var tex = LoadTextureLimited(bytes);
            if (tex != null)
            {
                bool hadInline = InlineWaiters.ContainsKey(url);
                bool existed = false;
                for (int i = 0; i < Images.Count; i++) if (Images[i].Url == url) { Images[i].Tex = tex; existed = true; break; }
                if (!existed)
                {
                    if (Images.Count >= 4) { var old = Images[0]; Images.RemoveAt(0); if (old.Tex != null && !TexCache.ContainsValue(old.Tex)) UnityEngine.Object.Destroy(old.Tex); }
                    Images.Add(new ImageEntry { Url = url, Tex = tex, Sender = "" });
                }
                _viewIndex = Images.Count - 1;
                NotifyInlineWaiters(url, tex);
                // 不再自动弹出图片悬浮窗（聊天框内已内嵌显示）；仅在用户主动点击图片放大时打开全屏查看
                if (_requestedOpenUrl == url) { _requestedOpenUrl = null; _overlayVisible = false; _enlarged = true; }
                ImageStatus = "图片已加载 " + tex.width + "x" + tex.height;
                DebugLog.Add("IMG", "图片加载成功 " + tex.width + "x" + tex.height + " " + bytes.Length + "B" + (hadInline ? " (内嵌聊天)" : ""));
            }
            else
            {
                ImageStatus = "不支持的图片格式（仅 PNG/JPG）";
                DebugLog.Add("IMG", "图片格式不支持，大小 " + bytes.Length);
                FailInlineWaiters(url, "[图片]");
            }
        }

        // ───────────────────────── 主机图片处理与发送 ─────────────────────────

        public static void SendClipboardImage()
        {
            Texture2D tex;
            if (!TryGetClipboardImage(out tex)) { ImageStatus = "剪贴板中没有图片（请先截图/复制图片）"; return; }
            try { SendTexture(tex, null); } finally { if (tex != null) UnityEngine.Object.Destroy(tex); }
        }

        // ───────────────────────── 本地图片文件选择框（独立 STA 线程，避免 Unity 主线程模态弹窗崩溃；记住上次文件夹） ─────────────────────────

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OPENFILENAMEW
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public IntPtr lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public IntPtr lpstrInitialDir;
            public IntPtr lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public IntPtr lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public IntPtr lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

        private static volatile bool _picking;
        private static volatile bool _pickDone;
        private static string _pickedPath = "";

        private static IntPtr AllocUni(string s)
        {
            string text = s ?? "";
            int chars = text.Length;
            IntPtr p = Marshal.AllocHGlobal((chars + 2) * 2);
            if (chars > 0) Marshal.Copy(text.ToCharArray(), 0, p, chars);
            Marshal.WriteInt16(p, chars * 2, 0);
            Marshal.WriteInt16(p, (chars + 1) * 2, 0);
            return p;
        }

        private static string ShowOpenDialog(string initialDir)
        {
            IntPtr pFilter = IntPtr.Zero, pFile = IntPtr.Zero, pTitle = IntPtr.Zero, pInitial = IntPtr.Zero;
            try
            {
                pFilter = AllocUni("图片文件 (*.png;*.jpg;*.jpeg)\0*.png;*.jpg;*.jpeg\0所有文件 (*.*)\0*.*\0");
                int maxFile = 1024;
                pFile = Marshal.AllocHGlobal(maxFile * 2);
                for (int i = 0; i < 64; i++) Marshal.WriteInt16(pFile, i * 2, 0);
                pTitle = AllocUni(Translation.UiIsChinese() ? "选择要发送的图片" : "Select an image");
                pInitial = AllocUni(initialDir ?? "");
                var ofn = new OPENFILENAMEW
                {
                    lStructSize = Marshal.SizeOf(typeof(OPENFILENAMEW)),
                    lpstrFilter = pFilter,
                    nFilterIndex = 1,
                    lpstrFile = pFile,
                    nMaxFile = maxFile,
                    lpstrInitialDir = pInitial,
                    lpstrTitle = pTitle,
                    Flags = 0x00001000 | 0x00000800 | 0x00000008 | 0x00080000 // FILEMUSTEXIST|PATHMUSTEXIST|NOCHANGEDIR|EXPLORER
                };
                if (GetOpenFileNameW(ref ofn))
                    return Marshal.PtrToStringUni(pFile) ?? "";
            }
            catch (Exception e) { Plugin.LogOnce("chatimg.filedialog", e); }
            finally
            {
                try { if (pFilter != IntPtr.Zero) Marshal.FreeHGlobal(pFilter); } catch { }
                try { if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile); } catch { }
                try { if (pTitle != IntPtr.Zero) Marshal.FreeHGlobal(pTitle); } catch { }
                try { if (pInitial != IntPtr.Zero) Marshal.FreeHGlobal(pInitial); } catch { }
            }
            return null;
        }

        public static void PickAndSendLocalImage()
        {
            if (_picking) return;
            _picking = true;
            _pickDone = false;
            _pickedPath = "";
            var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
            string initial = cfg != null ? (cfg.ChatImageLastDir ?? "").Trim() : "";
            if (string.IsNullOrEmpty(initial) || !Directory.Exists(initial))
            {
                try { initial = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); } catch { initial = ""; }
            }
            try
            {
                var th = new System.Threading.Thread(() =>
                {
                    try { _pickedPath = ShowOpenDialog(initial) ?? ""; }
                    catch (Exception e) { Plugin.LogOnce("chatimg.filedialog.thread", e); _pickedPath = ""; }
                    finally { _pickDone = true; }
                });
                th.IsBackground = true;
                th.SetApartmentState(System.Threading.ApartmentState.STA);
                th.Start();
            }
            catch (Exception e) { _picking = false; Plugin.LogOnce("chatimg.filedialog.start", e); }
        }

        private static void PollFileDialog()
        {
            if (!_picking || !_pickDone) return;
            _picking = false;
            _pickDone = false;
            string file = _pickedPath ?? "";
            _pickedPath = "";
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir) && cfg != null)
                {
                    cfg.ChatImageLastDir = dir;
                    Plugin.Store.SaveConfig();
                }
            }
            catch { }
            SendLocalImage(file);
        }

        public static void SendLocalImage(string path)
        {
            try
            {
                path = (path ?? "").Trim().Trim('"');
                if (!File.Exists(path)) { ImageStatus = "找不到图片文件"; return; }
                var fi = new FileInfo(path);
                if (fi.Length > 32 * 1024 * 1024) { ImageStatus = "图片文件过大（限制 32MB，超出无法自动压缩）"; return; }
                byte[] bytes = File.ReadAllBytes(path);
                string st, sd;
                if (ChatSecurity.CheckFile(bytes, Path.GetFileName(path), out st, out sd))
                {
                    ChatSecurity.NotifyBlocked(st, sd, ChatSecurity.SideLabel());
                    ImageStatus = "安全检测已拦截";
                    return;
                }
                // 客户端/主机端发送前统一自动压缩到目标大小（800px / ChatImageMaxKB），防止过大发不出
                var tex = LoadTextureLimited(bytes);
                if (tex == null) { ImageStatus = "不支持的图片格式（仅 PNG/JPG）"; return; }
                try { SendTexture(tex, null); } finally { UnityEngine.Object.Destroy(tex); }
            }
            catch (Exception e) { ImageStatus = "发送失败: " + e.Message; }
        }

        public static void SendExternalImage(string url)
        {
            url = (url ?? "").Trim();
            if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            { ImageStatus = "请输入 http/https 图片链接"; return; }
            string st, sd;
            if (ChatSecurity.CheckUrl(url, out st, out sd))
            {
                ChatSecurity.NotifyBlocked(st, "外链图片：" + sd, ChatSecurity.SideLabel());
                ImageStatus = "安全检测已拦截";
                return;
            }
            ImageStatus = "正在下载外链图片...";
            Task.Run(async () =>
            {
                try
                {
                    byte[] bytes = null;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) })
                    {
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) { MainEnqueue(() => ImageStatus = "外链下载失败 HTTP " + (int)resp.StatusCode); return; }
                            var ct = resp.Content.Headers.ContentType;
                            if (ct != null && ct.MediaType != null && !ct.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                            { MainEnqueue(() => ImageStatus = "外链不是图片"); return; }
                            bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        }
                    }
                    if (bytes == null || bytes.Length == 0 || bytes.Length > 16 * 1024 * 1024) { MainEnqueue(() => ImageStatus = "外链图片过大（限制 16MB，可保存到本地后导入自动压缩）或为空"); return; }
                    MainEnqueue(() => SendImageBytes(bytes));
                }
                catch (Exception e) { MainEnqueue(() => ImageStatus = "外链下载失败: " + e.Message); }
            });
        }

        private static readonly ConcurrentQueue<Action> MainActs = new ConcurrentQueue<Action>();
        private static void MainEnqueue(Action a) { MainActs.Enqueue(a); }
        public static void DrainMain() { Action a; while (MainActs.TryDequeue(out a)) { try { a(); } catch { } } }

        private static void SendImageBytes(byte[] bytes)
        {
            string st, sd;
            if (ChatSecurity.CheckFile(bytes, "external_image", out st, out sd))
            {
                ChatSecurity.NotifyBlocked(st, sd, ChatSecurity.SideLabel());
                ImageStatus = "安全检测已拦截";
                return;
            }
            var tex = LoadTextureLimited(bytes);
            if (tex == null) { ImageStatus = "不支持的图片格式（仅 PNG/JPG）"; return; }
            try { SendTexture(tex, null); } finally { UnityEngine.Object.Destroy(tex); }
        }

        private static Texture2D LoadTextureLimited(byte[] bytes)
        {
            try
            {
                if (bytes == null || bytes.Length < 8 || bytes.Length > 32 * 1024 * 1024) return null;
                // 只接受 PNG / JPEG 魔数
                bool png = bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
                bool jpg = bytes[0] == 0xFF && bytes[1] == 0xD8;
                if (!png && !jpg) return null;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!t.LoadImage(bytes)) { UnityEngine.Object.Destroy(t); return null; }
                if (t.width <= 0 || t.height <= 0 || t.width > 8192 || t.height > 8192) { UnityEngine.Object.Destroy(t); return null; }
                return t;
            }
            catch { return null; }
        }

        private static void SendTexture(Texture2D src, string sender)
        {
            try
            {
                if (src == null) return;
                int w = src.width, h = src.height;
                int maxKb = Plugin.Store != null ? Mathf.Clamp(Plugin.Store.Config.ChatImageMaxKB, 64, 2048) : 512;
                int maxBytes = maxKb * 1024;
                byte[] jpgBytes = null;
                int maxDim = 800;
                while (true)
                {
                    // 动态调整分辨率 + 质量，直到不超过目标大小（防止图片过大发不出）
                    float scale = Mathf.Min(1f, (float)maxDim / Mathf.Max(w, h));
                    int nw = Mathf.Max(1, Mathf.RoundToInt(w * scale));
                    int nh = Mathf.Max(1, Mathf.RoundToInt(h * scale));
                    RenderTexture rt = null;
                    Texture2D resized = null;
                    try
                    {
                        if (nw != w || nh != h)
                        {
                            rt = RenderTexture.GetTemporary(nw, nh, 0, RenderTextureFormat.ARGB32);
                            Graphics.Blit(src, rt);
                            var prev = RenderTexture.active;
                            RenderTexture.active = rt;
                            resized = new Texture2D(nw, nh, TextureFormat.RGBA32, false);
                            resized.ReadPixels(new Rect(0, 0, nw, nh), 0, 0);
                            resized.Apply();
                            RenderTexture.active = prev;
                        }
                        Texture2D work = resized != null ? resized : src;
                        for (int q = 82; q >= 35; q -= 12)
                        {
                            byte[] tryBytes = work.EncodeToJPG(q);
                            if (tryBytes != null && (jpgBytes == null || tryBytes.Length < jpgBytes.Length)) jpgBytes = tryBytes;
                            if (tryBytes != null && tryBytes.Length <= maxBytes) { jpgBytes = tryBytes; break; }
                        }
                    }
                    finally
                    {
                        if (rt != null) RenderTexture.ReleaseTemporary(rt);
                        if (resized != null) UnityEngine.Object.Destroy(resized);
                    }
                    if (jpgBytes != null && jpgBytes.Length <= maxBytes) break;
                    if (maxDim <= 96) break;
                    maxDim = Mathf.Max(64, Mathf.RoundToInt(maxDim * 0.75f));
                }
                if (jpgBytes == null) { ImageStatus = "图片压缩失败"; return; }
                    var cfgNow = Plugin.Store != null ? Plugin.Store.Config : null;
                    if (cfgNow != null && !cfgNow.ChatImageEnabled && Gate.HostActive())
                    {
                        ImageStatus = "主机端已关闭图片发送功能";
                        return;
                    }
                    string hash = Md5Hex(jpgBytes).Substring(0, 8);
                    string fileName = hash + ".jpg";
                    string full = Path.Combine(ImageDir, fileName);
                    File.WriteAllBytes(full, jpgBytes);
                    _wasHostImageUser = true;
                    EnforceImageCacheLimit(full);
                    if (cfgNow != null && cfgNow.ImageHostEnabled)
                    {
                        // 主方案：上传第三方图床（freeimage.host / iili.io），接收端直接按短链下载，不依赖 NAT/局域网
                        ImageStatus = "正在上传图床...";
                        DebugLog.Add("IMG", "开始上传图床：hash=" + hash + " 大小=" + jpgBytes.Length + "B");
                        var localJpg = jpgBytes;
                        var cfgRef = cfgNow;
                        string apiKey = ImageHost.GetApiKey();
                        string hashRef = hash;
                        try
                        {
                            Task.Run(() =>
                            {
                                var up = ImageHost.UploadJpg(localJpg, apiKey);
                                MainEnqueue(() => OnHostUploadDone(up, localJpg, hashRef, cfgRef));
                            });
                        }
                        catch (Exception te)
                        {
                            DebugLog.Add("IMG", "图床上传任务启动失败，回退本地：" + te.Message);
                            SendLocalImageFallback(jpgBytes, hash, cfgNow);
                        }
                        return;
                    }
                    SendLocalImageFallback(jpgBytes, hash, cfgNow);
            }
            catch (Exception e) { ImageStatus = "发送图片失败: " + e.Message; }
        }

        private static void OnHostUploadDone(ImageHost.UploadResult up, byte[] jpgBytes, string hash, ModConfig cfgNow)
        {
            try
            {
                if (up != null && up.Ok && !string.IsNullOrEmpty(up.Url))
                {
                    // 使用兼容所有版本的可见 [IMG:url] 标记：旧版/新版模组都能解析并内嵌显示，
                    // 不依赖接收端是否已升级到支持 80bit 远程 token 的版本。
                    string token = "[IMG:" + up.Url + "]";
                    if (SendImageToken(token))
                    {
                        ImageStatus = "图片已发送（图床 " + (jpgBytes.Length / 1024) + " KB）";
                        DebugLog.Add("IMG", "图床上传成功：" + up.Url + " hash=" + hash + " 发送格式=IMG-URL 长度=" + token.Length);
                        return;
                    }
                    DebugLog.Add("IMG", "图床 token 生成失败，回退本地：url=" + up.Url);
                }
                else
                {
                    DebugLog.Add("IMG", "图床上传失败，回退 Steam/局域网：" + (up != null ? (up.Error ?? "unknown") : "null"));
                }
                ImageStatus = "图床上传失败，已回退局域网/Steam";
                SendLocalImageFallback(jpgBytes, hash, cfgNow);
            }
            catch (Exception e) { ImageStatus = "发送图片失败: " + e.Message; }
        }

        private static bool SendImageToken(string token)
        {
            try
            {
                if (string.IsNullOrEmpty(token) || token.Length > 100) return false;
                Translation.SendingChunk = true;
                Refl.Call(Managers.Voice, "SendChatPacket", Protocol.EChatType.NormalChat, token, 0);
                return true;
            }
            catch { return false; }
            finally { Translation.SendingChunk = false; }
        }

        /// <summary>图床不可用时的旧方案：Steam P2P + 局域网 HTTP 地址 token。</summary>
        private static void SendLocalImageFallback(byte[] jpgBytes, string hash, ModConfig cfgNow)
        {
            try
            {
                EnsureServerStarted();
                int port = cfgNow != null ? cfgNow.ChatImagePort : 18765;
                string ip = GetLanIp();
                try
                {
                    if (Gate.HostActive() && cfgNow != null && !string.IsNullOrWhiteSpace(cfgNow.ChatImagePublicIP))
                    {
                        IPAddress pub;
                        if (IPAddress.TryParse(cfgNow.ChatImagePublicIP.Trim(), out pub) && pub.AddressFamily == AddressFamily.InterNetwork)
                            ip = pub.ToString();
                    }
                }
                catch { }
                try { SteamImageTransfer.SendImageToRoom(jpgBytes, hash); } catch { }
                string token = ChatEnhance.EncodeImageToken(ip, port, hash);
                if (!SendImageToken(token)) { ImageStatus = "图片链接过长"; return; }
                ImageStatus = "图片已发送（" + (jpgBytes.Length / 1024) + " KB，本地回退）";
            }
            catch (Exception e) { ImageStatus = "发送图片失败: " + e.Message; }
        }

        private static string Md5Hex(byte[] data)
        {
            using (var md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(data);
                var sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // ───────────────────────── 主机只读图片 HTTP 服务（防投毒：仅哈希 .jpg、只读、大小受限） ─────────────────────────

        private static TcpListener _listener;
        private static volatile bool _serverRunning;

        private static void EnsureServerStarted()
        {
            if (_serverRunning) return;
            try
            {
                int port = Plugin.Store != null ? Mathf.Clamp(Plugin.Store.Config.ChatImagePort, 1024, 65535) : 18765;
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                _serverRunning = true;
                var th = new Thread(ServerLoop) { IsBackground = true };
                th.Start();
                DebugLog.Add("TRANS", "图片中转服务已启动: 端口 " + port);
            }
            catch (Exception e) { ImageStatus = "图片服务启动失败: " + e.Message; Plugin.LogOnce("chatimg.server", e); }
        }

        private static void ServerLoop()
        {
            while (_serverRunning)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch { if (!_serverRunning) break; Thread.Sleep(50); }
            }
        }

        private static void HandleClient(TcpClient client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                using (client)
                using (var stream = client.GetStream())
                {
                    var buf = new byte[4096];
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) return;
                    string req = Encoding.ASCII.GetString(buf, 0, n);
                    string first = req.Split('\n')[0].Trim();
                    var parts = first.Split(' ');
                    if (parts.Length < 2 || parts[0] != "GET") { WriteHttp(stream, 404, "text/plain", Encoding.ASCII.GetBytes("Not Found")); return; }
                    string path = parts[1];
                    var m = Regex.Match(path, "^/img/([a-f0-9]{8,64}\\.jpg)$");
                    if (!m.Success) { WriteHttp(stream, 404, "text/plain", Encoding.ASCII.GetBytes("Not Found")); return; }
                    string file = Path.Combine(ImageDir, m.Groups[1].Value);
                    if (!File.Exists(file)) { WriteHttp(stream, 404, "text/plain", Encoding.ASCII.GetBytes("Not Found")); return; }
                    var fi = new FileInfo(file);
                    if (fi.Length > 2 * 1024 * 1024) { WriteHttp(stream, 404, "text/plain", Encoding.ASCII.GetBytes("Too Large")); return; }
                    byte[] data = File.ReadAllBytes(file);
                    WriteHttp(stream, 200, "image/jpeg", data);
                }
            }
            catch { }
        }

        private static void WriteHttp(Stream s, int code, string contentType, byte[] body)
        {
            try
            {
                string head = "HTTP/1.0 " + code + (code == 200 ? " OK" : " Not Found") + "\r\nContent-Type: " + contentType +
                              "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(head);
                s.Write(hb, 0, hb.Length);
                s.Write(body, 0, body.Length);
                s.Flush();
            }
            catch { }
        }

        private static string GetLanIp()
        {
            try
            {
                string best = null;
                int bestScore = -1000;
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = (nic.Description ?? "") + " " + (nic.Name ?? "");
                    bool virtualNic = desc.IndexOf("virtual", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("wsl", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("hyper-v", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("vmware", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("vethernet", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("vpn", StringComparison.OrdinalIgnoreCase) >= 0
                        || desc.IndexOf("tap", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool hasGateway = false;
                    try
                    {
                        var ipProps = nic.GetIPProperties();
                        if (ipProps != null && ipProps.GatewayAddresses != null)
                            foreach (var gw in ipProps.GatewayAddresses)
                                if (gw != null && gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any)) { hasGateway = true; break; }
                        if (ipProps == null || ipProps.UnicastAddresses == null) continue;
                        foreach (var ua in ipProps.UnicastAddresses)
                        {
                            if (ua == null || ua.Address == null || ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            var ip = ua.Address;
                            if (IPAddress.IsLoopback(ip)) continue;
                            byte[] b = ip.GetAddressBytes();
                            if (b[0] == 169 && b[1] == 254) continue; // APIPA
                            int score = 0;
                            if (b[0] == 192 && b[1] == 168) score += 6;
                            else if (b[0] == 10) score += 4;
                            else if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) score += 2;
                            if (hasGateway) score += 3;
                            if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 2;
                            if (virtualNic) score -= 8;
                            if (score > bestScore) { bestScore = score; best = ip.ToString(); }
                        }
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(best)) return best;
            }
            catch { }
            try
            {
                var addrs = Dns.GetHostAddresses(Dns.GetHostName());
                foreach (var a in addrs)
                    if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) return a.ToString();
            }
            catch { }
            return "127.0.0.1";
        }

        // ───────────────────────── 剪贴板图片（CF_DIB） ─────────────────────────

        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalSize(IntPtr hMem);

        private static readonly uint CF_PNG = SafePngFormat();
        private static uint SafePngFormat() { try { return RegisterClipboardFormat("PNG"); } catch { return 0; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);

        private static bool IsClipboardImgAvailable()
        {
            try
            {
                return IsClipboardFormatAvailable(8) || IsClipboardFormatAvailable(17)
                    || IsClipboardFormatAvailable(2)
                    || (CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG));
            }
            catch { return false; }
        }

        private static bool TryOpenClipboard()
        {
            for (int i = 0; i < 6; i++)
            {
                if (OpenClipboard(IntPtr.Zero)) return true;
                System.Threading.Thread.Sleep(25);
            }
            return false;
        }

        private static bool TryGetClipboardImage(out Texture2D tex)
        {
            tex = null;
            try
            {
                bool hasPng = CF_PNG != 0 && IsClipboardFormatAvailable(CF_PNG);
                bool hasDib8 = IsClipboardFormatAvailable(8);
                bool hasDib5 = IsClipboardFormatAvailable(17);
                bool hasBmp = IsClipboardFormatAvailable(2);
                if (!hasPng && !hasDib8 && !hasDib5 && !hasBmp) return false;
                if (!TryOpenClipboard()) return false;
                try
                {
                    // 1) PNG 剪贴板格式
                    if (hasPng)
                    {
                        IntPtr hp = GetClipboardData(CF_PNG);
                        if (hp != IntPtr.Zero)
                        {
                            IntPtr pp = GlobalLock(hp);
                            if (pp != IntPtr.Zero)
                            {
                                try
                                {
                                    long sz = (long)GlobalSize(hp);
                                    if (sz > 64 && sz < 16 * 1024 * 1024)
                                    {
                                        byte[] png = new byte[sz];
                                        Marshal.Copy(pp, png, 0, (int)sz);
                                        var t = LoadTextureLimited(png);
                                        if (t != null) { tex = t; return true; }
                                    }
                                }
                                finally { GlobalUnlock(hp); }
                            }
                        }
                    }
                    // 2) CF_DIB（优先，兼容性最好）→ CF_DIBV5
                    uint[] formats = hasDib8 && hasDib5 ? new uint[] { 8u, 17u } : (hasDib8 ? new uint[] { 8u } : (hasDib5 ? new uint[] { 17u } : new uint[0]));
                    foreach (uint fmt in formats)
                    {
                        IntPtr h = GetClipboardData(fmt);
                        if (h == IntPtr.Zero) continue;
                        IntPtr p = GlobalLock(h);
                        if (p == IntPtr.Zero) continue;
                        try
                        {
                            long avail = (long)GlobalSize(h);
                            if (TryReadDib(p, avail, out tex)) return true;
                        }
                        finally { GlobalUnlock(h); }
                    }
                    // 3) CF_BITMAP 兜底（通过 GetDIBits 转为 32bpp）
                    if (hasBmp)
                    {
                        IntPtr hbmp = GetClipboardData(2);
                        if (hbmp != IntPtr.Zero && TryReadHBitmap(hbmp, out tex)) return true;
                    }
                    return false;
                }
                finally { CloseClipboard(); }
            }
            catch { return false; }
        }

        private static bool TryReadDib(IntPtr p, long avail, out Texture2D tex)
        {
            tex = null;
            try
            {
                int hdrSize = Marshal.ReadInt32(p, 0);
                int width = Marshal.ReadInt32(p, 4);
                int height = Marshal.ReadInt32(p, 8);
                int bitCount = Marshal.ReadInt16(p, 14);
                int compression = Marshal.ReadInt32(p, 16);
                if (width <= 0 || width > 8192) return false;
                bool topDown = height < 0;
                int hAbs = Math.Abs(height);
                if (hAbs <= 0 || hAbs > 8192) return false;
                if (bitCount != 24 && bitCount != 32) return false;
                if (compression != 0 && compression != 3) return false; // BI_RGB / BI_BITFIELDS
                int stride = ((width * bitCount + 31) / 32) * 4;
                long total = (long)stride * hAbs;
                if (total <= 0 || total > 64L * 1024 * 1024) return false;
                if (hdrSize < 40) hdrSize = 40;
                if (avail > 0 && avail < hdrSize + total) return false;
                byte[] raw = new byte[total];
                Marshal.Copy(IntPtr.Add(p, hdrSize), raw, 0, (int)total);
                Color32[] pix = new Color32[width * hAbs];
                int bytesPer = bitCount / 8;
                for (int y = 0; y < hAbs; y++)
                {
                    int srcRow = topDown ? y : (hAbs - 1 - y);
                    int src = srcRow * stride;
                    int dstRow = (hAbs - 1 - y) * width;
                    for (int x = 0; x < width; x++)
                    {
                        int b = src + x * bytesPer;
                        byte bl = raw[b], g = raw[b + 1], r = raw[b + 2];
                        pix[dstRow + x] = new Color32(r, g, bl, 255);
                    }
                }
                var t = new Texture2D(width, hAbs, TextureFormat.RGBA32, false);
                t.SetPixels32(pix);
                t.Apply();
                tex = t;
                return true;
            }
            catch { return false; }
        }

        private static bool TryReadHBitmap(IntPtr hbmp, out Texture2D tex)
        {
            tex = null;
            try
            {
                BITMAP bmp;
                if (GetObject(hbmp, Marshal.SizeOf(typeof(BITMAP)), out bmp) == 0) return false;
                int w = bmp.bmWidth, h = Math.Abs(bmp.bmHeight);
                if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return false;
                var bi = new BITMAPINFOHEADER
                {
                    biSize = 40,
                    biWidth = w,
                    biHeight = h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                };
                int stride = w * 4;
                byte[] raw = new byte[stride * h];
                IntPtr hdc = GetDC(IntPtr.Zero);
                try
                {
                    if (GetDIBits(hdc, hbmp, 0, (uint)h, raw, ref bi, 0) == 0) return false;
                }
                finally { if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc); }
                Color32[] pix = new Color32[w * h];
                for (int y = 0; y < h; y++)
                {
                    int src = y * stride; // bottom-up
                    int dstRow = (h - 1 - y) * w;
                    for (int x = 0; x < w; x++)
                    {
                        int b = src + x * 4;
                        pix[dstRow + x] = new Color32(raw[b + 2], raw[b + 1], raw[b], 255);
                    }
                }
                var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
                t.SetPixels32(pix);
                t.Apply();
                tex = t;
                return true;
            }
            catch { return false; }
        }

        public static long ImageCacheBytes()
        {
            try
            {
                string dir = ImageDir;
                if (!Directory.Exists(dir)) return 0;
                long total = 0;
                foreach (var f in Directory.GetFiles(dir, "*.jpg"))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
                return total;
            }
            catch { return 0; }
        }

        /// <summary>图片缓存达到上限时按最旧文件依次清理（保留当前刚写入的文件）。</summary>
        public static void EnforceImageCacheLimit(string keepPath = null)
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                int maxMb = cfg != null ? cfg.ChatImageCacheMaxMB : 64;
                if (maxMb <= 0) return;
                string dir = ImageDir;
                if (!Directory.Exists(dir)) return;
                long maxBytes = (long)maxMb * 1024L * 1024L;
                var files = Directory.GetFiles(dir, "*.jpg")
                    .Select(f => new FileInfo(f))
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();
                long total = files.Sum(f => f.Length);
                foreach (var f in files)
                {
                    if (total <= maxBytes) break;
                    if (!string.IsNullOrEmpty(keepPath) && string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                    try { long len = f.Length; f.Delete(); total -= len; } catch { }
                }
            }
            catch (Exception e) { Plugin.LogOnce("chatimg.cache", e); }
        }

        public static void ClearImageCache()
        {
            try
            {
                string dir = ImageDir;
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir))
                    { try { File.Delete(f); } catch { } }
                ImageStatus = "图片缓存已清空";
            }
            catch { }
        }

        public static void Shutdown()
        {
            try { _serverRunning = false; if (_listener != null) _listener.Stop(); } catch { }
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (_wasHostImageUser && cfg != null && cfg.ChatImageClearOnExit)
                {
                    string dir = ImageDir;
                    if (Directory.Exists(dir))
                        foreach (var f in Directory.GetFiles(dir))
                        { try { File.Delete(f); } catch { } }
                    DebugLog.Add("TRANS", "主机关闭游戏，已清空图片缓存");
                }
            }
            catch { }
            try
            {
                foreach (var e in Images) if (e.Tex != null) UnityEngine.Object.Destroy(e.Tex);
                Images.Clear();
                if (_darkTex != null) UnityEngine.Object.Destroy(_darkTex);
                _darkTex = null;
            }
            catch { }
        }

        // ───────────────────────── UI：图片浮窗 + 发送窗口 ─────────────────────────

        public static void Draw()
        {
            if (_enlarged && Images.Count > 0) { DrawEnlarged(); }
            else if (_overlayVisible) DrawOverlay();
            DrawSendWindow();
        }

        private static void EnsureDarkTex()
        {
            if (_darkTex != null) return;
            _darkTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _darkTex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.78f));
            _darkTex.Apply();
        }

        private static void DrawOverlay()
        {
            if (!_overlayVisible || Images.Count == 0) return;
            if (_viewIndex < 0 || _viewIndex >= Images.Count) _viewIndex = Images.Count - 1;
            var e = Images[_viewIndex];
            _overlayRect = GUI.Window(0x4454494D, _overlayRect, (id) =>
            {
                GUILayout.BeginVertical();
                GUILayout.BeginHorizontal();
                GUILayout.Label("🖼 图片 " + (_viewIndex + 1) + "/" + Images.Count, GUILayout.ExpandWidth(true));
                if (_viewIndex > 0 && GUILayout.Button("◀", GUILayout.Width(28))) _viewIndex--;
                if (_viewIndex < Images.Count - 1 && GUILayout.Button("▶", GUILayout.Width(28))) _viewIndex++;
                if (GUILayout.Button("×", GUILayout.Width(28))) { _overlayVisible = false; _enlarged = false; }
                GUILayout.EndHorizontal();
                if (e.Tex != null)
                {
                    // 默认显示合适大小的缩略图，点击放大查看
                    float maxW = Mathf.Min(250f, _overlayRect.width - 24f);
                    float maxH = 190f;
                    float scale = Mathf.Min(maxW / Mathf.Max(1, e.Tex.width), maxH / Mathf.Max(1, e.Tex.height));
                    float w = Mathf.Max(1f, e.Tex.width * scale);
                    float h = Mathf.Max(1f, e.Tex.height * scale);
                    GUILayout.BeginHorizontal();
                    GUILayout.FlexibleSpace();
                    Rect r = GUILayoutUtility.GetRect(w, h, GUILayout.Width(w), GUILayout.Height(h));
                    GUI.DrawTexture(r, e.Tex, ScaleMode.ScaleToFit);
                    // 透明按钮覆盖图片区域，点击放大
                    if (GUI.Button(r, GUIContent.none, GUIStyle.none)) _enlarged = true;
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    GUILayout.Label("点击图片放大查看", GUILayout.ExpandWidth(true));
                }
                GUILayout.EndVertical();
                GUI.DragWindow(new Rect(0, 0, 10000, 20));
            }, "图片缩略图");
        }

        private static void DrawEnlarged()
        {
            if (Images.Count == 0) { _enlarged = false; return; }
            if (_viewIndex < 0 || _viewIndex >= Images.Count) _viewIndex = Images.Count - 1;
            var e = Images[_viewIndex];
            EnsureDarkTex();
            // 遮罩层
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _darkTex, ScaleMode.StretchToFill);
            float sw = Screen.width, sh = Screen.height;
            float maxW = sw * 0.88f, maxH = sh * 0.86f;
            float iw = e.Tex != null ? e.Tex.width : 1;
            float ih = e.Tex != null ? e.Tex.height : 1;
            float scale = Mathf.Min(maxW / Mathf.Max(1, iw), maxH / Mathf.Max(1, ih));
            float w = Mathf.Max(1f, iw * scale);
            float h = Mathf.Max(1f, ih * scale);
            Rect imgRect = new Rect((sw - w) * 0.5f, (sh - h) * 0.5f, w, h);
            if (e.Tex != null) GUI.DrawTexture(imgRect, e.Tex, ScaleMode.ScaleToFit);

            // 图片右上角 X 关闭
            Rect closeRect = new Rect(imgRect.xMax - 40f, imgRect.yMin + 8f, 34f, 34f);
            GUI.backgroundColor = new Color(0.9f, 0.2f, 0.25f, 0.95f);
            if (GUI.Button(closeRect, "×")) { _enlarged = false; GUI.backgroundColor = Color.white; Event.current.Use(); return; }
            GUI.backgroundColor = Color.white;

            // 点击图片外空白区域关闭
            Event ev = Event.current;
            if (ev != null && ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (!imgRect.Contains(ev.mousePosition) && !closeRect.Contains(ev.mousePosition))
                {
                    _enlarged = false;
                    ev.Use();
                }
            }
            // 避免穿透点击到下层 UI
            if (ev != null && ev.type == EventType.MouseDown) ev.Use();
        }

        private static void DrawSendWindow()
        {
            if (!SendWindowVisible) return;
            _sendRect = GUI.Window(0x4454494E, _sendRect, (id) =>
            {
                GUILayout.BeginVertical();
                GUILayout.BeginHorizontal();
                GUILayout.Label("发送图片（客户端/主机端）", GUILayout.ExpandWidth(true));
                if (GUILayout.Button("×", GUILayout.Width(28))) SendWindowVisible = false;
                GUILayout.EndHorizontal();
                GUILayout.Label("截图后按 Ctrl+V 可在聊天框直接发送；本地图片点击下方按钮打开文件夹选择：");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("发送剪贴板图片")) SendClipboardImage();
                if (GUILayout.Button("选择本地图片并发送")) PickAndSendLocalImage();
                GUILayout.EndHorizontal();
                GUILayout.Label("外链图片 URL：");
                _pathOrUrl = GUILayout.TextField(_pathOrUrl ?? "", GUILayout.ExpandWidth(true));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("发送外链图片")) SendExternalImage(_pathOrUrl);
                GUILayout.EndHorizontal();
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                long usedMb = ImageCacheBytes() / (1024 * 1024);
                int limitMb = cfg != null ? cfg.ChatImageCacheMaxMB : 64;
                GUILayout.BeginHorizontal();
                GUILayout.Label("图片缓存 " + usedMb + " MB / " + limitMb + " MB（超出按最旧依次清理）", GUILayout.ExpandWidth(true));
                if (GUILayout.Button("清空图片缓存", GUILayout.Width(100))) ClearImageCache();
                GUILayout.EndHorizontal();
                GUILayout.Label("状态：" + ImageStatus);
                GUILayout.EndVertical();
                GUI.DragWindow(new Rect(0, 0, 10000, 20));
            }, "图片发送 (F6)");
        }
    }
}
