using System;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>现代化暗色主题音乐播放器 UI：悬浮迷你窗 / 展开完整播放器（F7 切换）。</summary>
    internal static class MusicUI
    {
        private static Rect _floatRect = new Rect(24f, 24f, 380f, 162f);
        private static Rect _fullRect = new Rect(120f, 60f, 920f, 660f);
        private static string _searchInput = "";
        private static string _importInput = "";
        private static Vector2 _resultScroll;
        private static Vector2 _playlistScroll;

        private static Texture2D _winBg, _panelBg, _accentBtn, _accentHover, _accentActive, _ghostBtn, _ghostHover, _ghostActive,
            _tfBg, _barBg, _barFill, _pillOn, _pillOff, _pillOffHover, _dangerBtn, _dangerHover;
        private static GUIStyle _winStyle, _titleStyle, _bigStyle, _subStyle, _smallStyle, _accentLabel,
            _btnAccent, _btnGhost, _btnPill, _btnPillOn, _btnDanger, _tfStyle, _rowStyle;

        private static bool Zh => Translation.UiIsChinese();
        private static string Z(string zh, string en) => Zh ? zh : en;

        private static Texture2D RoundedTex(Color fill, Color border, int radius)
        {
            const int s = 32;
            var t = new Texture2D(s, s, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float dx = 0f, dy = 0f;
                    if (x < radius) dx = radius - x; else if (x >= s - radius) dx = x - (s - 1 - radius);
                    if (y < radius) dy = radius - y; else if (y >= s - radius) dy = y - (s - 1 - radius);
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(radius - dist + 0.5f);
                    if (alpha <= 0f) { px[y * s + x] = new Color32(0, 0, 0, 0); continue; }
                    float edge = Mathf.Clamp01(radius - dist + 1.5f - 1.0f);
                    bool isBorder = edge < 0.75f && border.a > 0f;
                    Color c = isBorder ? border : fill;
                    c.a *= alpha;
                    px[y * s + x] = c;
                }
            }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        private static GUIStyle BtnStyle(Texture2D normal, Texture2D hover, Texture2D active, int fontSize, bool bold = false, int paddingX = 10)
        {
            var st = new GUIStyle(GUI.skin.button)
            {
                fontSize = fontSize,
                fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(10, 10, 10, 10),
                padding = new RectOffset(paddingX, paddingX, 5, 5),
                margin = new RectOffset(3, 3, 3, 3),
                richText = false
            };
            st.normal.background = normal; st.normal.textColor = Color.white;
            st.hover.background = hover; st.hover.textColor = Color.white;
            st.active.background = active; st.active.textColor = Color.white;
            st.focused.background = normal; st.focused.textColor = Color.white;
            return st;
        }

        private static GUIStyle LabelStyle(int size, Color color, bool bold = false)
        {
            var st = new GUIStyle(GUI.skin.label)
            {
                fontSize = size,
                fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                wordWrap = false,
                richText = false
            };
            st.normal.textColor = color;
            return st;
        }

        private static void EnsureStyles()
        {
            if (_winStyle != null) return;
            Color bg = new Color(0.071f, 0.082f, 0.11f, 0.97f);
            Color border = new Color(0.22f, 0.26f, 0.34f, 1f);
            Color panel = new Color(0.105f, 0.125f, 0.17f, 1f);
            Color accent = new Color(1f, 0.18f, 0.43f, 1f);
            Color accentHover = new Color(1f, 0.32f, 0.55f, 1f);
            Color accentActive = new Color(0.84f, 0.12f, 0.34f, 1f);
            Color ghost = new Color(0.16f, 0.19f, 0.26f, 1f);
            Color ghostHover = new Color(0.22f, 0.26f, 0.35f, 1f);
            Color ghostActive = new Color(0.13f, 0.15f, 0.21f, 1f);

            _winBg = RoundedTex(bg, border, 8);
            _panelBg = RoundedTex(panel, new Color(0.2f, 0.24f, 0.32f, 1f), 8);
            _accentBtn = RoundedTex(accent, accent, 8);
            _accentHover = RoundedTex(accentHover, accentHover, 8);
            _accentActive = RoundedTex(accentActive, accentActive, 8);
            _ghostBtn = RoundedTex(ghost, border, 8);
            _ghostHover = RoundedTex(ghostHover, border, 8);
            _ghostActive = RoundedTex(ghostActive, border, 8);
            _tfBg = RoundedTex(new Color(0.055f, 0.065f, 0.09f, 1f), border, 6);
            _barBg = RoundedTex(new Color(0.17f, 0.2f, 0.27f, 1f), Color.clear, 5);
            _barFill = RoundedTex(accent, Color.clear, 5);
            _pillOn = RoundedTex(accent, accent, 10);
            _pillOff = RoundedTex(new Color(0.16f, 0.19f, 0.26f, 1f), Color.clear, 10);
            _pillOffHover = RoundedTex(ghostHover, Color.clear, 10);
            _dangerBtn = RoundedTex(new Color(0.35f, 0.13f, 0.18f, 1f), new Color(0.55f, 0.2f, 0.26f, 1f), 8);
            _dangerHover = RoundedTex(new Color(0.48f, 0.16f, 0.22f, 1f), new Color(0.7f, 0.25f, 0.32f, 1f), 8);

            _winStyle = new GUIStyle(GUI.skin.window)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                border = new RectOffset(12, 12, 12, 12),
                padding = new RectOffset(16, 16, 14, 14)
            };
            _winStyle.normal.background = _winBg;
            _winStyle.normal.textColor = new Color(0.96f, 0.97f, 1f, 1f);
            _winStyle.onNormal.background = _winBg;
            _winStyle.onNormal.textColor = new Color(0.96f, 0.97f, 1f, 1f);

            _titleStyle = LabelStyle(17, new Color(0.97f, 0.98f, 1f, 1f), true);
            _bigStyle = LabelStyle(21, new Color(1f, 1f, 1f, 1f), true);
            _subStyle = LabelStyle(12, new Color(0.62f, 0.68f, 0.78f, 1f));
            _smallStyle = LabelStyle(11, new Color(0.55f, 0.6f, 0.7f, 1f));
            _accentLabel = LabelStyle(12, new Color(1f, 0.35f, 0.56f, 1f), true);
            _btnAccent = BtnStyle(_accentBtn, _accentHover, _accentActive, 14, true, 14);
            _btnGhost = BtnStyle(_ghostBtn, _ghostHover, _ghostActive, 13, false, 10);
            _btnPill = BtnStyle(_pillOff, _pillOffHover, _ghostActive, 12, false, 10);
            _btnPillOn = BtnStyle(_pillOn, _accentHover, _accentActive, 12, true, 10);
            _btnDanger = BtnStyle(_dangerBtn, _dangerHover, _accentActive, 12, false, 10);
            _tfStyle = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 13,
                border = new RectOffset(8, 8, 8, 8),
                padding = new RectOffset(10, 10, 7, 7)
            };
            _tfStyle.normal.background = _tfBg;
            _tfStyle.focused.background = _tfBg;
            _tfStyle.hover.background = _tfBg;
            _tfStyle.normal.textColor = new Color(0.92f, 0.94f, 1f, 1f);
            _tfStyle.focused.textColor = Color.white;
            _rowStyle = new GUIStyle(GUI.skin.box) { border = new RectOffset(10, 10, 10, 10), padding = new RectOffset(12, 12, 10, 10) };
            _rowStyle.normal.background = _panelBg;
        }

        private static void PanelBegin() => GUILayout.BeginVertical(_rowStyle);

        private static string FmtTime(float sec)
        {
            if (sec < 0) sec = 0;
            int s = (int)sec;
            return (s / 60).ToString("00") + ":" + (s % 60).ToString("00");
        }

        private static string Cut(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        /// <summary>通用可点击进度条/滑条。</summary>
        private static void Bar(float value, Action<float> onChange, float height = 8f, float width = -1f)
        {
            GUILayoutOption wOpt = width > 0 ? GUILayout.Width(width) : GUILayout.ExpandWidth(true);
            Rect r = GUILayoutUtility.GetRect(10f, height, wOpt, GUILayout.Height(height));
            GUI.DrawTexture(r, _barBg, ScaleMode.StretchToFill);
            float v = Mathf.Clamp01(value);
            if (v > 0f)
                GUI.DrawTexture(new Rect(r.x, r.y, r.width * v, r.height), _barFill, ScaleMode.StretchToFill);
            Event e = Event.current;
            if (e != null && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && r.Contains(e.mousePosition))
            {
                float nv = Mathf.Clamp01((e.mousePosition.x - r.x) / Mathf.Max(1f, r.width));
                onChange?.Invoke(nv);
                e.Use();
            }
        }

        public static void Draw()
        {
            var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
            if (cfg == null || !cfg.MusicWindowVisible) return;
            EnsureStyles();
            var oldWin = GUI.skin.window;
            GUI.skin.window = _winStyle;
            try
            {
                if (cfg.MusicWindowExpanded)
                    _fullRect = GUI.Window(0x44544D56, _fullRect, DrawFull, "♪ 网易云音乐");
                else
                    _floatRect = GUI.Window(0x44544D55, _floatRect, DrawFloat, "♪ " + Z("音乐播放器", "Music") + "  ·  F7");
            }
            finally { GUI.skin.window = oldWin; }
        }

        private static MusicSong CurrentSong()
        {
            int i = MusicPlayer.CurrentIndex;
            return i >= 0 && i < MusicPlayer.Playlist.Count ? MusicPlayer.Playlist[i] : null;
        }

        private static void DrawFloat(int id)
        {
            var cfg = Plugin.Store.Config;
            var song = CurrentSong();
            GUILayout.BeginVertical();
            GUILayout.BeginHorizontal();
            GUILayout.Label(song != null ? Cut(song.Name, 26) : Z("未播放", "No track"), _titleStyle, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("⤢", _btnGhost, GUILayout.Width(34), GUILayout.Height(26))) { cfg.MusicWindowExpanded = true; Plugin.Store.SaveConfig(); }
            if (GUILayout.Button("×", _btnGhost, GUILayout.Width(32), GUILayout.Height(26))) { cfg.MusicWindowVisible = false; Plugin.Store.SaveConfig(); GUILayout.EndHorizontal(); GUILayout.EndVertical(); GUI.DragWindow(); return; }
            GUILayout.EndHorizontal();
            GUILayout.Label(song != null ? Cut(song.Artists, 34) : MusicPlayer.Status, _subStyle);
            GUILayout.Space(3);
            float len = MusicPlayer.ClipLength;
            float cur = len > 0 ? MusicPlayer.ClipTime / len : 0f;
            Bar(cur, v => MusicPlayer.Seek(v), 7f);
            GUILayout.BeginHorizontal();
            GUILayout.Label(FmtTime(MusicPlayer.ClipTime) + " / " + FmtTime(len), _smallStyle, GUILayout.Width(92));
            GUILayout.FlexibleSpace();
            bool pto = GUILayout.Toggle(cfg.MusicPlayToOthers, " " + Z("播放给他人", "To others") + " ", cfg.MusicPlayToOthers ? _btnPillOn : _btnPill, GUILayout.Height(24));
            if (pto != cfg.MusicPlayToOthers) { cfg.MusicPlayToOthers = pto; Plugin.Store.SaveConfig(); }
            GUILayout.EndHorizontal();
            GUILayout.Space(2);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("⏮", _btnGhost, GUILayout.Width(42), GUILayout.Height(32))) MusicPlayer.Prev();
            if (GUILayout.Button(MusicPlayer.IsPlaying ? "⏸" : "▶", _btnAccent, GUILayout.Width(70), GUILayout.Height(32))) MusicPlayer.TogglePlayPause();
            if (GUILayout.Button("⏭", _btnGhost, GUILayout.Width(42), GUILayout.Height(32))) MusicPlayer.Next();
            GUILayout.Space(8);
            GUILayout.Label(Z("音量", "Vol"), _smallStyle, GUILayout.Width(30));
            Bar(cfg.MusicVolume, v => cfg.MusicVolume = Mathf.Round(v * 100f) / 100f, 6f, 92f);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, _floatRect.width, 24));
        }

        private static void DrawFull(int id)
        {
            var cfg = Plugin.Store.Config;
            var song = CurrentSong();
            GUILayout.BeginVertical();

            // 顶栏
            GUILayout.BeginHorizontal();
            GUILayout.Label("♪ " + Z("网易云音乐播放器", "NetEase Music Player"), _titleStyle, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(Z("◱ 悬浮窗", "◱ Mini"), _btnGhost, GUILayout.Width(92), GUILayout.Height(28))) { cfg.MusicWindowExpanded = false; Plugin.Store.SaveConfig(); }
            if (GUILayout.Button("×", _btnGhost, GUILayout.Width(34), GUILayout.Height(28))) { cfg.MusicWindowVisible = false; Plugin.Store.SaveConfig(); }
            GUILayout.EndHorizontal();

            // 正在播放卡片
            PanelBegin();
            GUILayout.BeginHorizontal();
            GUILayout.Label("●", _accentLabel, GUILayout.Width(16));
            GUILayout.BeginVertical();
            GUILayout.Label(song != null ? Cut(song.Name, 48) : Z("选择歌曲开始播放", "Select a song"), _bigStyle);
            GUILayout.Label(song != null ? (Cut(song.Artists, 36) + "  ·  " + Cut(song.Album, 36)) : "-", _subStyle);
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            GUILayout.BeginVertical();
            GUILayout.Label(MusicPlayer.Loading ? Z("加载中…", "Loading...") : (MusicPlayer.IsPlaying ? Z("播放中", "Playing") : Z("已暂停", "Paused")), _accentLabel, GUILayout.Width(120));
            GUILayout.Label(QualityLabelShort(cfg.MusicQuality), _smallStyle, GUILayout.Width(120));
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            float len = MusicPlayer.ClipLength;
            float cur = len > 0 ? MusicPlayer.ClipTime / len : 0f;
            Bar(cur, v => MusicPlayer.Seek(v), 9f);
            GUILayout.BeginHorizontal();
            GUILayout.Label(FmtTime(MusicPlayer.ClipTime), _smallStyle, GUILayout.Width(45));
            GUILayout.FlexibleSpace();
            GUILayout.Label(FmtTime(len), _smallStyle, GUILayout.Width(45));
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("⏮", _btnGhost, GUILayout.Width(48), GUILayout.Height(36))) MusicPlayer.Prev();
            if (GUILayout.Button(MusicPlayer.IsPlaying ? "⏸" : "▶", _btnAccent, GUILayout.Width(82), GUILayout.Height(36))) MusicPlayer.TogglePlayPause();
            if (GUILayout.Button("⏭", _btnGhost, GUILayout.Width(48), GUILayout.Height(36))) MusicPlayer.Next();
            GUILayout.Space(10);
            bool loop = GUILayout.Toggle(cfg.MusicLoop, " " + Z("自动连播", "Loop") + " ", cfg.MusicLoop ? _btnPillOn : _btnPill, GUILayout.Height(28));
            if (loop != cfg.MusicLoop) cfg.MusicLoop = loop;
            bool pto = GUILayout.Toggle(cfg.MusicPlayToOthers, " " + Z("播放给其他玩家", "Play to others") + " ", cfg.MusicPlayToOthers ? _btnPillOn : _btnPill, GUILayout.Height(28));
            if (pto != cfg.MusicPlayToOthers) { cfg.MusicPlayToOthers = pto; Plugin.Store.SaveConfig(); }
            GUILayout.Space(10);
            GUILayout.Label(Z("音量", "Vol"), _smallStyle, GUILayout.Width(30));
            Bar(cfg.MusicVolume, v => cfg.MusicVolume = Mathf.Round(v * 100f) / 100f, 7f, 130f);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("音质", "Quality"), _smallStyle, GUILayout.Width(44));
            foreach (var q in MusicPlayer.QualityKeys)
            {
                bool sel = string.Equals((cfg.MusicQuality ?? "lossless"), q, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button(" " + MusicPlayer.QualityLabel(q) + " ", sel ? _btnPillOn : _btnPill, GUILayout.Height(26)))
                { cfg.MusicQuality = q; Plugin.Store.SaveConfig(); }
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(2);
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("歌曲缓存 ", "Song cache ") + (MusicPlayer.CacheSizeBytes() / (1024 * 1024)) + " MB / " + cfg.MusicCacheMaxMB + " MB", _smallStyle, GUILayout.Width(190));
            int maxMb = Mathf.RoundToInt(GUILayout.HorizontalSlider(cfg.MusicCacheMaxMB, 50, 5000, GUILayout.Width(140)));
            if (maxMb != cfg.MusicCacheMaxMB) cfg.MusicCacheMaxMB = maxMb;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Z("清空缓存", "Clear cache"), _btnGhost, GUILayout.Width(90), GUILayout.Height(26))) MusicPlayer.ClearCache();
            if (GUILayout.Button(Z("保存设置", "Save"), _btnGhost, GUILayout.Width(74), GUILayout.Height(26))) Plugin.Store.SaveConfig();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6);

            // 搜索与导入
            GUILayout.BeginHorizontal();
            _searchInput = GUILayout.TextField(_searchInput ?? "", _tfStyle, GUILayout.ExpandWidth(true), GUILayout.Height(32));
            if (GUILayout.Button(Z("搜索", "Search"), _btnAccent, GUILayout.Width(78), GUILayout.Height(32))) MusicPlayer.Search(_searchInput);
            GUILayout.Space(8);
            _importInput = GUILayout.TextField(_importInput ?? "", _tfStyle, GUILayout.Width(250), GUILayout.Height(32));
            if (GUILayout.Button(Z("导入歌单", "Import"), _btnGhost, GUILayout.Width(92), GUILayout.Height(32))) MusicPlayer.ImportPlaylist(_importInput);
            GUILayout.EndHorizontal();
            GUILayout.Label(Z("粘贴网易云歌单链接或 ID 可完整导入全部歌曲（无数量上限）；搜索后点 + 添加到本地歌单。",
                "Paste a NetEase playlist link/ID to import all songs (no limit); search then click + to add."), _smallStyle);

            if (MusicPlayer.SearchResults.Count > 0)
            {
                GUILayout.Space(4);
                GUILayout.Label(Z("搜索结果", "Search results") + "  (" + MusicPlayer.SearchResults.Count + ")", _accentLabel);
                _resultScroll = GUILayout.BeginScrollView(_resultScroll, GUILayout.Height(108));
                for (int i = 0; i < MusicPlayer.SearchResults.Count; i++)
                {
                    var s = MusicPlayer.SearchResults[i];
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Cut(s.Name, 42) + "  -  " + Cut(s.Artists, 26), _subStyle, GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("+", _btnAccent, GUILayout.Width(30), GUILayout.Height(24)))
                    {
                        if (!MusicPlayer.Playlist.Exists(x => x.Id == s.Id))
                        {
                            MusicPlayer.Playlist.Add(s);
                            MusicPlayer.SavePlaylist();
                            MusicPlayer.Status = Z("已添加：", "Added: ") + s.Name;
                        }
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
            }

            // 本地歌单
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label(Z("本地歌单", "Local playlist") + "  (" + MusicPlayer.Playlist.Count + ")", _accentLabel, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(Z("一键清空歌单", "Clear playlist"), _btnDanger, GUILayout.Width(120), GUILayout.Height(26)))
                MusicPlayer.ClearPlaylist();
            GUILayout.EndHorizontal();
            _playlistScroll = GUILayout.BeginScrollView(_playlistScroll, GUILayout.ExpandHeight(true));
            for (int i = 0; i < MusicPlayer.Playlist.Count; i++)
            {
                var s = MusicPlayer.Playlist[i];
                bool isCur = i == MusicPlayer.CurrentIndex;
                GUILayout.BeginHorizontal();
                string label = (isCur ? "▶  " : "") + (i + 1).ToString().PadLeft(3) + ".  " + Cut(s.Name, 40) + "  -  " + Cut(s.Artists, 26);
                if (GUILayout.Button(label, isCur ? _btnPillOn : _btnPill, GUILayout.ExpandWidth(true), GUILayout.Height(28)))
                    MusicPlayer.PlayIndex(i);
                if (GUILayout.Button("×", _btnGhost, GUILayout.Width(28), GUILayout.Height(28)))
                {
                    MusicPlayer.Playlist.RemoveAt(i);
                    if (MusicPlayer.CurrentIndex == i) MusicPlayer.CurrentIndex = -1;
                    else if (MusicPlayer.CurrentIndex > i) MusicPlayer.CurrentIndex--;
                    MusicPlayer.SavePlaylist();
                    break;
                }
                GUILayout.EndHorizontal();
            }
            if (MusicPlayer.Playlist.Count == 0)
                GUILayout.Label(Z("歌单为空：搜索并点击 + 添加，或粘贴网易云歌单链接后点击「导入歌单」。", "Playlist empty: search and click +, or paste a playlist link and click Import."), _subStyle);
            GUILayout.EndScrollView();

            GUILayout.Space(2);
            GUILayout.Label(Z("状态：", "Status: ") + MusicPlayer.Status, _smallStyle);
            GUILayout.EndVertical();
        }

        private static string QualityLabelShort(string q)
        {
            switch ((q ?? "").ToLowerInvariant())
            {
                case "standard": return Z("标准 128k", "128k");
                case "higher": return Z("较高 192k", "192k");
                case "lossless": return Z("无损 WAV", "WAV Lossless");
                default: return Z("极高 320k", "320k");
            }
        }
    }
}
