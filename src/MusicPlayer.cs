using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace DeadlyTrickTranslator
{
    [Serializable]
    public class MusicSong
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Artists { get; set; } = "";
        public string Album { get; set; } = "";
        public string PicUrl { get; set; } = "";
        public int DurationMs { get; set; }
    }

    /// <summary>网易云音乐播放器：搜索/导入歌单/本地歌单/缓存/音质/播放给其他玩家。</summary>
    internal static class MusicPlayer
    {
        public static readonly List<MusicSong> Playlist = new List<MusicSong>();
        public static readonly List<MusicSong> SearchResults = new List<MusicSong>();
        public static volatile string Status = "就绪";
        public static volatile bool Loading;
        public static int CurrentIndex = -1;

        private static AudioSource _source;
        private static GameObject _go;
        private static long _requestSeq;
        private static bool _wantPlaying;
        private static string _currentPath = "";
        private static float _lastF7;

        private static readonly Queue<Action> MainQueue = new Queue<Action>();
        private static readonly object MainLock = new object();

        private static readonly HttpClient Http = CreateHttp();
        private static HttpClient CreateHttp()
        {
            try
            {
                var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
                return c;
            }
            catch { return new HttpClient(); }
        }

        // 音乐播放给其他玩家：AudioSource 的 OnAudioFilterRead 采集到的 PCM 环形缓冲
        private static readonly object MixLock = new object();
        private static readonly Queue<float> MixQueue = new Queue<float>();
        private const int MixMaxSamples = 48000 * 3;
        public static volatile bool PlayToOthersActive;

        public static string[] QualityKeys = { "standard", "higher", "exhigh", "lossless" };

        public static string QualityLabel(string q)
        {
            switch ((q ?? "").ToLowerInvariant())
            {
                case "standard": return Translation.UiIsChinese() ? "标准 128k" : "Standard 128k";
                case "higher": return Translation.UiIsChinese() ? "较高 192k" : "Higher 192k";
                case "lossless": return Translation.UiIsChinese() ? "无损 WAV" : "Lossless WAV";
                default: return Translation.UiIsChinese() ? "极高 320k" : "ExHigh 320k";
            }
        }

        public static string PlaylistPath
        {
            get { try { return Path.Combine(LocalModels.AppDir, "music_playlist.json"); } catch { return "music_playlist.json"; } }
        }

        public static string CacheDir
        {
            get
            {
                try
                {
                    var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                    string custom = cfg != null ? (cfg.MusicCacheDir ?? "").Trim().Trim('"') : "";
                    if (!string.IsNullOrEmpty(custom))
                    {
                        if (!Path.IsPathRooted(custom)) custom = Path.Combine(LocalModels.ModRoot, custom);
                        return Path.GetFullPath(custom);
                    }
                }
                catch { }
                return Path.Combine(LocalModels.AppDir, "music_cache");
            }
        }

        public static void Init()
        {
            try
            {
                if (File.Exists(PlaylistPath))
                {
                    var list = JsonConvert.DeserializeObject<List<MusicSong>>(File.ReadAllText(PlaylistPath, Encoding.UTF8));
                    if (list != null)
                    {
                        Playlist.Clear();
                        Playlist.AddRange(list);
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.load", e); }
        }

        public static void SavePlaylist()
        {
            try
            {
                string p = PlaylistPath;
                string dir = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(p, JsonConvert.SerializeObject(Playlist, Formatting.Indented), new UTF8Encoding(false));
            }
            catch (Exception e) { Plugin.LogOnce("music.save", e); }
        }

        public static void Shutdown()
        {
            try { UpdateOpenVoiceMode(false); } catch { }
            try { if (_source != null) _source.Stop(); } catch { }
            SavePlaylist();
        }

        public static void ClearPlaylist()
        {
            try
            {
                Playlist.Clear();
                CurrentIndex = -1;
                _wantPlaying = false;
                if (_source != null) try { _source.Stop(); _source.clip = null; } catch { }
                SavePlaylist();
                Status = Translation.UiIsChinese() ? "歌单已一键清空" : "Playlist cleared";
            }
            catch (Exception e) { Plugin.LogOnce("music.clear", e); }
        }

        private static void Enqueue(Action a)
        {
            lock (MainLock) MainQueue.Enqueue(a);
        }

        public static void EnsureAudioSource()
        {
            try
            {
                if (_go == null && Plugin.Instance != null)
                {
                    _go = new GameObject("DT_MusicPlayer");
                    UnityEngine.Object.DontDestroyOnLoad(_go);
                    _source = _go.AddComponent<AudioSource>();
                    _source.playOnAwake = false;
                    _source.spatialBlend = 0f;
                    _source.loop = false;
                    _go.AddComponent<MusicTap>();
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.source", e); }
        }

        public static void Tick()
        {
            try
            {
                List<Action> actions = null;
                lock (MainLock)
                {
                    if (MainQueue.Count > 0)
                    {
                        actions = new List<Action>(MainQueue);
                        MainQueue.Clear();
                    }
                }
                if (actions != null)
                {
                    for (int i = 0; i < actions.Count; i++)
                    {
                        try { actions[i](); } catch { }
                    }
                }
                EnsureAudioSource();
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null) return;

                // F7 切换音乐悬浮窗
                float now = Time.realtimeSinceStartup;
                if (now - _lastF7 > 0.25f)
                {
                    try
                    {
                        if (Input.GetKeyDown(KeyCode.F7))
                        {
                            _lastF7 = now;
                            cfg.MusicWindowVisible = !cfg.MusicWindowVisible;
                            Plugin.Store.SaveConfig();
                        }
                    }
                    catch { }
                }

                if (_source != null)
                {
                    _source.volume = Mathf.Clamp01(cfg.MusicVolume);
                    PlayToOthersActive = cfg.MusicPlayToOthers && _source.isPlaying && _source.clip != null;
                    UpdateOpenVoiceMode(PlayToOthersActive);
                    if (!PlayToOthersActive)
                    {
                        lock (MixLock) MixQueue.Clear();
                    }
                    // 播完自动下一首
                    if (_wantPlaying && !Loading && _source.clip != null && !_source.isPlaying)
                    {
                        if (cfg.MusicLoop && Playlist.Count > 0)
                        {
                            int next = CurrentIndex < 0 ? 0 : (CurrentIndex + 1) % Playlist.Count;
                            PlayIndex(next);
                        }
                        else
                        {
                            _wantPlaying = false;
                            Status = "播放结束";
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.tick", e); }
        }

        // ───────────────────────── 播放控制 ─────────────────────────

        public static bool IsPlaying { get { try { return _source != null && _source.isPlaying; } catch { return false; } } }
        public static float ClipLength { get { try { return _source != null && _source.clip != null ? _source.clip.length : 0f; } catch { return 0f; } } }
        public static float ClipTime { get { try { return _source != null ? _source.time : 0f; } catch { return 0f; } } }

        public static void TogglePlayPause()
        {
            try
            {
                EnsureAudioSource();
                if (_source == null) return;
                if (_source.clip == null)
                {
                    if (Playlist.Count > 0) PlayIndex(CurrentIndex >= 0 ? CurrentIndex : 0);
                    return;
                }
                if (_source.isPlaying) { _source.Pause(); _wantPlaying = false; Status = "已暂停"; }
                else { _source.UnPause(); _wantPlaying = true; Status = "播放中"; }
            }
            catch (Exception e) { Plugin.LogOnce("music.toggle", e); }
        }

        public static void Seek(float normalized)
        {
            try
            {
                if (_source != null && _source.clip != null && _source.clip.length > 0)
                    _source.time = Mathf.Clamp01(normalized) * _source.clip.length;
            }
            catch { }
        }

        public static void Next() { if (Playlist.Count > 0) PlayIndex((Mathf.Max(0, CurrentIndex) + 1) % Playlist.Count); }
        public static void Prev() { if (Playlist.Count > 0) PlayIndex((Mathf.Max(0, CurrentIndex) - 1 + Playlist.Count) % Playlist.Count); }

        public static void PlayIndex(int idx)
        {
            if (idx < 0 || idx >= Playlist.Count) return;
            EnsureAudioSource();
            CurrentIndex = idx;
            var song = Playlist[idx];
            long req = ++_requestSeq;
            Loading = true;
            _wantPlaying = true;
            Status = "加载中: " + song.Name;
            Task.Run(async () =>
            {
                try
                {
                    string path = await GetCachedOrDownloadAsync(song).ConfigureAwait(false);
                    if (_requestSeq != req) return;
                    Enqueue(() =>
                    {
                        if (_requestSeq != req) return;
                        if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(CoLoadClip(path, req));
                    });
                }
                catch (Exception e)
                {
                    string msg = e.Message;
                    Enqueue(() => { if (_requestSeq == req) { Loading = false; Status = "播放失败: " + msg; } });
                }
            });
        }

        private static AudioType AudioTypeForPath(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext == ".wav") return AudioType.WAV;
            if (ext == ".ogg" || ext == ".oga") return AudioType.OGGVORBIS;
            if (ext == ".aif" || ext == ".aiff") return AudioType.AIFF;
            return AudioType.MPEG;
        }

        private static IEnumerator CoLoadClip(string path, long req)
        {
            string uri = new Uri(path).AbsoluteUri;
            UnityWebRequest reqObj = null;
            try { reqObj = UnityWebRequestMultimedia.GetAudioClip(uri, AudioTypeForPath(path)); }
            catch (Exception e) { Status = "加载失败: " + e.Message; Loading = false; yield break; }
            yield return reqObj.SendWebRequest();
            try
            {
                if (reqObj.result == UnityWebRequest.Result.Success)
                {
                    AudioClip clip = DownloadHandlerAudioClip.GetContent(reqObj);
                    if (_requestSeq != req) { if (clip != null) UnityEngine.Object.Destroy(clip); yield break; }
                    if (clip == null) { Loading = false; Status = "加载失败: 空音频"; yield break; }
                    if (_source == null) EnsureAudioSource();
                    _source.Stop();
                    _source.clip = clip;
                    _currentPath = path;
                    _source.volume = Mathf.Clamp01(Plugin.Store.Config.MusicVolume);
                    _source.Play();
                    _wantPlaying = true;
                    Loading = false;
                    Status = "播放中";
                }
                else
                {
                    Loading = false;
                    Status = "加载失败: " + reqObj.error;
                }
            }
            finally { try { reqObj.Dispose(); } catch { } }
        }

        // ───────────────────────── 网易云 API ─────────────────────────

        public static void Search(string keyword)
        {
            keyword = (keyword ?? "").Trim();
            if (keyword.Length == 0) return;
            Status = "搜索中: " + keyword;
            Task.Run(async () =>
            {
                try
                {
                    var list = await SearchApiAsync(keyword).ConfigureAwait(false);
                    Enqueue(() =>
                    {
                        SearchResults.Clear();
                        SearchResults.AddRange(list);
                        Status = "搜索到 " + list.Count + " 首";
                    });
                }
                catch (Exception e)
                {
                    string msg = e.Message;
                    Enqueue(() => Status = "搜索失败: " + msg);
                }
            });
        }

        private static async Task<List<MusicSong>> SearchApiAsync(string keyword)
        {
            var result = new List<MusicSong>();
            string url = "https://music.163.com/api/search/get/web?csrf_token=&s=" + Uri.EscapeDataString(keyword) + "&type=1&offset=0&total=true&limit=30";
            string body = await GetStringAsync(url).ConfigureAwait(false);
            var jo = JObject.Parse(body);
            var songs = jo.SelectToken("result.songs") as JArray;
            if (songs != null)
            {
                foreach (var s in songs)
                {
                    var song = new MusicSong
                    {
                        Id = ToLong(s["id"]),
                        Name = s["name"] != null ? s["name"].ToString() : "",
                        Album = s["album"] != null && s["album"]["name"] != null ? s["album"]["name"].ToString() : "",
                        DurationMs = ToInt(s["duration"])
                    };
                    var artists = s["artists"] as JArray;
                    if (artists != null) song.Artists = string.Join("/", artists.Select(a => a["name"] != null ? a["name"].ToString() : "").Where(x => x.Length > 0).ToArray());
                    result.Add(song);
                }
            }
            return result;
        }

        public static void ImportPlaylist(string linkOrId)
        {
            string raw = (linkOrId ?? "").Trim();
            if (raw.Length == 0) return;
            string id = ExtractPlaylistId(raw);
            if (string.IsNullOrEmpty(id)) { Status = "无法识别歌单 ID"; return; }
            Status = "导入歌单 " + id + "...";
            Task.Run(async () =>
            {
                try
                {
                    var list = await PlaylistApiAsync(id).ConfigureAwait(false);
                    Enqueue(() =>
                    {
                        int added = 0;
                        foreach (var s in list)
                        {
                            if (s.Id <= 0) continue;
                            if (Playlist.Any(x => x.Id == s.Id)) continue;
                            Playlist.Add(s);
                            added++;
                        }
                        SavePlaylist();
                        Status = "已导入 " + added + " 首（歌单共 " + list.Count + " 首，当前歌单 " + Playlist.Count + " 首）";
                    });
                }
                catch (Exception e)
                {
                    string msg = e.Message;
                    Enqueue(() => Status = "导入失败: " + msg);
                }
            });
        }

        private static string ExtractPlaylistId(string input)
        {
            if (Regex.IsMatch(input, "^\\d+$")) return input;
            var m = Regex.Match(input, "(?:playlist\\?.*?id=|playlist/|playlist[^0-9]*)(\\d{3,})");
            if (m.Success) return m.Groups[1].Value;
            var m2 = Regex.Match(input, "id=(\\d+)");
            if (m2.Success) return m2.Groups[1].Value;
            return "";
        }

        private static async Task<List<MusicSong>> PlaylistApiAsync(string id)
        {
            var result = new List<MusicSong>();
            string url = "https://music.163.com/api/v6/playlist/detail?id=" + Uri.EscapeDataString(id) + "&n=1000&s=0";
            string body = await GetStringAsync(url).ConfigureAwait(false);
            var jo = JObject.Parse(body);
            var seen = new HashSet<long>();
            var tracks = jo.SelectToken("playlist.tracks") as JArray;
            if (tracks != null)
            {
                foreach (var t in tracks)
                {
                    var song = ParseSong(t, true);
                    if (song.Id > 0 && seen.Add(song.Id)) result.Add(song);
                }
            }
            // 歌单曲目可能只返回前 10 首：用 trackIds 获取完整 ID 列表，再分批拉取歌曲详情（无上限）
            var trackIds = jo.SelectToken("playlist.trackIds") as JArray;
            if (trackIds != null)
            {
                var missing = new List<long>();
                foreach (var ti in trackIds)
                {
                    long tid = ToLong(ti["id"]);
                    if (tid > 0 && !seen.Contains(tid)) missing.Add(tid);
                }
                for (int off = 0; off < missing.Count; off += 200)
                {
                    int take = Math.Min(200, missing.Count - off);
                    var batch = missing.GetRange(off, take);
                    string ids = "[" + string.Join(",", batch.Select(x => x.ToString()).ToArray()) + "]";
                    string u2 = "https://music.163.com/api/song/detail?ids=" + Uri.EscapeDataString(ids);
                    try
                    {
                        string b2 = await GetStringAsync(u2).ConfigureAwait(false);
                        var jo2 = JObject.Parse(b2);
                        var songs = jo2["songs"] as JArray;
                        if (songs != null)
                        {
                            foreach (var s in songs)
                            {
                                var song = ParseSong(s, false);
                                if (song.Id > 0 && seen.Add(song.Id)) result.Add(song);
                            }
                        }
                    }
                    catch { }
                }
            }
            return result;
        }

        private static MusicSong ParseSong(JToken t, bool v6)
        {
            var song = new MusicSong
            {
                Id = ToLong(t["id"]),
                Name = t["name"] != null ? t["name"].ToString() : "",
                DurationMs = v6 ? ToInt(t["dt"]) : ToInt(t["duration"])
            };
            JArray ar = v6 ? (t["ar"] as JArray) : (t["artists"] as JArray);
            if (ar != null) song.Artists = string.Join("/", ar.Select(a => a["name"] != null ? a["name"].ToString() : "").Where(x => x.Length > 0).ToArray());
            JToken al = v6 ? t["al"] : t["album"];
            if (al != null)
            {
                song.Album = al["name"] != null ? al["name"].ToString() : "";
                song.PicUrl = al["picUrl"] != null ? al["picUrl"].ToString() : "";
            }
            return song;
        }

        private static async Task<string> GetStringAsync(string url)
        {
            using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode);
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        // ───────────────────────── 缓存与下载 ─────────────────────────

        private static string NormalizeQuality(string q)
        {
            q = (q ?? "").Trim().ToLowerInvariant();
            if (q == "standard" || q == "higher" || q == "exhigh" || q == "lossless") return q;
            return "exhigh";
        }

        private sealed class SongSource { public string Url; public string Type; public string Level; }

        private static async Task<string> GetCachedOrDownloadAsync(MusicSong song)
        {
            var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
            string quality = NormalizeQuality(cfg != null ? cfg.MusicQuality : "lossless");
            string dir = CacheDir;
            Directory.CreateDirectory(dir);

            // 无损 WAV：优先直接使用已缓存 WAV；否则 FLAC(网易云无损) -> flac.exe 解码 WAV
            if (quality == "lossless")
            {
                string wavPath = Path.Combine(dir, song.Id + "_lossless.wav");
                try
                {
                    if (File.Exists(wavPath) && new FileInfo(wavPath).Length > 5000)
                    {
                        File.SetLastWriteTimeUtc(wavPath, DateTime.UtcNow);
                        return wavPath;
                    }
                }
                catch { }
                try
                {
                    SongSource src = await GetSongSourceAsync(song.Id, "lossless").ConfigureAwait(false);
                    if (src != null && !string.IsNullOrEmpty(src.Url) && src.Type == "flac")
                    {
                        string flacTool = await EnsureFlacToolAsync().ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(flacTool))
                        {
                            string flacPath = Path.Combine(dir, song.Id + "_lossless.flac.part");
                            byte[] fb = await DownloadBytesAsync(src.Url).ConfigureAwait(false);
                            if (fb != null && fb.Length > 5000 && fb[0] == (byte)'f' && fb[1] == (byte)'L')
                            {
                                File.WriteAllBytes(flacPath, fb);
                                string wavTmp = wavPath + ".tmp";
                                if (RunFlacDecode(flacTool, flacPath, wavTmp))
                                {
                                    if (File.Exists(wavPath)) File.Delete(wavPath);
                                    File.Move(wavTmp, wavPath);
                                    try { File.SetLastWriteTimeUtc(wavPath, DateTime.UtcNow); } catch { }
                                    EnforceCacheLimit(wavPath);
                                    try { File.Delete(flacPath); } catch { }
                                    return wavPath;
                                }
                            }
                            try { if (File.Exists(flacPath)) File.Delete(flacPath); } catch { }
                        }
                    }
                }
                catch { }
                // 无法获取 FLAC 或解码工具失败 -> 回退最高可用 MP3
                quality = "exhigh";
            }

            string path = Path.Combine(dir, song.Id + "_" + quality + ".mp3");
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > 5000)
                {
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                    return path;
                }
            }
            catch { }

            SongSource src2 = await GetSongSourceAsync(song.Id, quality).ConfigureAwait(false);
            if (src2 == null || string.IsNullOrWhiteSpace(src2.Url)) throw new Exception("无可用播放地址（可能为 VIP 或版权受限歌曲）");
            byte[] bytes = await DownloadBytesAsync(src2.Url).ConfigureAwait(false);
            if (bytes == null || bytes.Length < 5000) throw new Exception("音频下载失败或文件为空");
            if (bytes[0] == (byte)'<' || bytes[0] == (byte)'{') throw new Exception("返回内容不是音频");
            string tmp = path + ".part";
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
            EnforceCacheLimit(path);
            return path;
        }

        private static async Task<SongSource> GetSongSourceAsync(long id, string quality)
        {
            var levels = new List<string>();
            if (quality == "lossless") levels.Add("lossless");
            else if (quality == "exhigh") levels.AddRange(new[] { "exhigh", "higher", "standard" });
            else if (quality == "higher") levels.AddRange(new[] { "higher", "standard" });
            else levels.Add("standard");
            foreach (var level in levels)
            {
                try
                {
                    string encode = level == "lossless" ? "flac" : "mp3";
                    string body = "ids=[" + id + "]&level=" + level + "&encodeType=" + encode;
                    using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20)))
                    using (var req = new HttpRequestMessage(HttpMethod.Post, "https://music.163.com/api/song/enhance/player/url/v1"))
                    {
                        req.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
                        using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) continue;
                            string r = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var jo = JObject.Parse(r);
                            var d = jo.SelectToken("data[0]");
                            if (d == null) continue;
                            string type = d["type"] != null ? d["type"].ToString().ToLowerInvariant() : "";
                            string url = d["url"] != null ? d["url"].ToString() : "";
                            if (string.IsNullOrEmpty(url)) continue;
                            if (level == "lossless" && type == "flac")
                                return new SongSource { Url = url.Replace("http://", "https://"), Type = "flac", Level = level };
                            if (level != "lossless" && (type == "mp3" || type == ""))
                                return new SongSource { Url = url.Replace("http://", "https://"), Type = "mp3", Level = level };
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        // ───────────────────────── 无损解码工具 flac.exe（自动下载，国内优先镜像回退原站） ─────────────────────────

        private static string _flacExe;

        private static string ToolsDir => Path.Combine(LocalModels.AppDir, "tools", "flac");

        private static async Task<string> EnsureFlacToolAsync()
        {
            try
            {
                if (!string.IsNullOrEmpty(_flacExe) && File.Exists(_flacExe)) return _flacExe;
                if (Directory.Exists(ToolsDir))
                {
                    var found = Directory.GetFiles(ToolsDir, "flac.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrEmpty(found)) { _flacExe = found; return found; }
                }
                // PATH 中已有 flac.exe？
                try
                {
                    var psi = new ProcessStartInfo("where", "flac.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                    using (var p = Process.Start(psi))
                    {
                        if (p != null)
                        {
                            string outp = p.StandardOutput.ReadToEnd();
                            p.WaitForExit(2000);
                            string first = (outp ?? "").Split('\n').FirstOrDefault()?.Trim();
                            if (!string.IsNullOrEmpty(first) && File.Exists(first)) { _flacExe = first; return first; }
                        }
                    }
                }
                catch { }

                // 下载 flac-1.4.3-win.zip（约 1.1MB）：简体中文优先 gh-proxy 镜像，失败回退 GitHub 原站；其他语言原站
                string original = "https://github.com/xiph/flac/releases/download/1.4.3/flac-1.4.3-win.zip";
                bool zh = string.Equals(Translation.NormalizeLang(Translation.NativeLang(Plugin.Store != null ? Plugin.Store.Config.Translate : null)), "zh-CN", StringComparison.OrdinalIgnoreCase);
                string[] urls = zh ? new[] { "https://gh-proxy.com/" + original, original } : new[] { original };
                Directory.CreateDirectory(ToolsDir);
                string zip = Path.Combine(ToolsDir, "flac.zip");
                bool ok = false;
                foreach (var url in urls)
                {
                    try
                    {
                        using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(40)))
                        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) })
                        {
                            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                            using (var resp = await http.GetAsync(url, cts.Token).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode) continue;
                                byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                if (bytes != null && bytes.Length > 100000) { File.WriteAllBytes(zip, bytes); ok = true; break; }
                            }
                        }
                    }
                    catch { }
                }
                if (!ok) return null;
                try
                {
                    using (var za = ZipFile.OpenRead(zip))
                    {
                        foreach (var entry in za.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name)) continue;
                            if (!entry.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                !entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                                !entry.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                            string full = Path.GetFullPath(Path.Combine(ToolsDir, entry.FullName));
                            if (!full.StartsWith(Path.GetFullPath(ToolsDir), StringComparison.OrdinalIgnoreCase)) continue;
                            Directory.CreateDirectory(Path.GetDirectoryName(full));
                            entry.ExtractToFile(full, true);
                        }
                    }
                    try { File.Delete(zip); } catch { }
                }
                catch { }
                var exe = Directory.GetFiles(ToolsDir, "flac.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(exe)) { _flacExe = exe; DebugLog.Add("TRANS", "无损解码工具已就绪: " + exe); }
                return exe;
            }
            catch (Exception e) { Plugin.LogOnce("music.flactool", e); return null; }
        }

        private static bool RunFlacDecode(string flacExe, string inputFlac, string outputWav)
        {
            try
            {
                if (File.Exists(outputWav)) File.Delete(outputWav);
                var psi = new ProcessStartInfo
                {
                    FileName = flacExe,
                    Arguments = "-d -f -s -o \"" + outputWav + "\" \"" + inputFlac + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(flacExe) ?? ToolsDir
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0 && File.Exists(outputWav) && new FileInfo(outputWav).Length > 1000;
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.flacdecode", e); return false; }
        }

        private static async Task<byte[]> DownloadBytesAsync(string url)
        {
            try
            {
                using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60)))
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
            catch { return null; }
        }

        public static long CacheSizeBytes()
        {
            try
            {
                string dir = CacheDir;
                if (!Directory.Exists(dir)) return 0;
                long total = 0;
                foreach (var f in Directory.GetFiles(dir))
                {
                    if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    try { total += new FileInfo(f).Length; } catch { }
                }
                return total;
            }
            catch { return 0; }
        }

        public static void EnforceCacheLimit(string keepPath = null)
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                int maxMb = cfg != null ? cfg.MusicCacheMaxMB : 500;
                if (maxMb <= 0) return;
                string dir = CacheDir;
                if (!Directory.Exists(dir)) return;
                long maxBytes = (long)maxMb * 1024L * 1024L;
                var files = Directory.GetFiles(dir)
                    .Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new FileInfo(f))
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();
                long total = files.Sum(f => f.Length);
                foreach (var f in files)
                {
                    if (total <= maxBytes) break;
                    if (!string.IsNullOrEmpty(keepPath) && string.Equals(f.FullName, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(_currentPath) && string.Equals(f.FullName, _currentPath, StringComparison.OrdinalIgnoreCase)) continue;
                    try { long len = f.Length; f.Delete(); total -= len; } catch { }
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.cache.trim", e); }
        }

        public static void ClearCache()
        {
            try
            {
                string dir = CacheDir;
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); } catch { }
                }
                Status = "缓存已清空";
            }
            catch { }
        }

        // ───────────────────────── 播放给其他玩家：混音 ─────────────────────────

        private static object _voiceTrigger;
        private static object _savedTriggerMode;
        private static bool _modeOverridden;

        /// <summary>播放给其他玩家时把 Dissonance 广播触发模式临时切为 Open（持续发送），否则 VAD 不会把混入的音乐发出去。</summary>
        private static void UpdateOpenVoiceMode(bool open)
        {
            if (open == _modeOverridden) return;
            try
            {
                var vm = Managers.Voice;
                if (vm == null) return;
                if (_voiceTrigger == null) _voiceTrigger = Refl.GetField(vm, "_trigger");
                if (_voiceTrigger == null) return;
                var p = _voiceTrigger.GetType().GetProperty("Mode");
                if (p == null) return;
                if (open)
                {
                    _savedTriggerMode = p.GetValue(_voiceTrigger, null);
                    p.SetValue(_voiceTrigger, Enum.Parse(p.PropertyType, "Open"), null);
                    _modeOverridden = true;
                    DebugLog.Add("MUSIC", "播放给其他玩家：语音发送模式临时切换为 Open（持续发送）");
                }
                else
                {
                    if (_savedTriggerMode != null) p.SetValue(_voiceTrigger, _savedTriggerMode, null);
                    _savedTriggerMode = null;
                    _modeOverridden = false;
                    DebugLog.Add("MUSIC", "停止播放给其他玩家：已恢复语音激活模式");
                }
            }
            catch (Exception e) { Plugin.LogOnce("music.openmode", e); }
        }

        public static void PushMixSamples(float[] data, int channels)
        {
            try
            {
                if (!PlayToOthersActive || data == null || data.Length == 0) return;
                int ch = Mathf.Max(1, channels);
                int frames = data.Length / ch;
                int srcRate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
                bool resample = srcRate != 48000;
                double step = resample ? (double)srcRate / 48000.0 : 1.0;
                lock (MixLock)
                {
                    if (!resample)
                    {
                        for (int i = 0; i < frames; i++)
                        {
                            float s = 0f;
                            int b = i * ch;
                            for (int c = 0; c < ch && b + c < data.Length; c++) s += data[b + c];
                            s /= ch;
                            if (MixQueue.Count >= MixMaxSamples) MixQueue.Dequeue();
                            MixQueue.Enqueue(s);
                        }
                    }
                    else
                    {
                        for (double pos = 0; pos < frames - 1; pos += step)
                        {
                            int i0 = (int)pos;
                            int i1 = Math.Min(frames - 1, i0 + 1);
                            float t = (float)(pos - i0);
                            float s0 = 0f, s1 = 0f;
                            int b0 = i0 * ch, b1 = i1 * ch;
                            for (int c = 0; c < ch && b0 + c < data.Length; c++) s0 += data[b0 + c];
                            for (int c = 0; c < ch && b1 + c < data.Length; c++) s1 += data[b1 + c];
                            s0 /= ch; s1 /= ch;
                            float s = s0 * (1f - t) + s1 * t;
                            if (MixQueue.Count >= MixMaxSamples) MixQueue.Dequeue();
                            MixQueue.Enqueue(s);
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>在 Dissonance 发送帧中混入音乐（由 VoiceChanger.ProcessFrame 调用，音频线程）。</summary>
        public static void MixIntoFrame(float[] frame, int sampleRate)
        {
            try
            {
                if (!PlayToOthersActive || frame == null || frame.Length == 0) return;
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                float vol = cfg != null ? Mathf.Clamp01(cfg.MusicVolume) : 0.8f;
                vol *= 0.85f;
                lock (MixLock)
                {
                    for (int i = 0; i < frame.Length; i++)
                    {
                        if (MixQueue.Count > 0)
                        {
                            float m = MixQueue.Dequeue();
                            frame[i] = Mathf.Clamp(frame[i] + m * vol, -1f, 1f);
                        }
                    }
                }
            }
            catch { }
        }

        private static long ToLong(JToken t) { try { return t != null ? (long)t : 0; } catch { return 0; } }
        private static int ToInt(JToken t) { try { return t != null ? (int)t : 0; } catch { return 0; } }
    }

    /// <summary>挂在音乐 AudioSource 同对象：OnAudioFilterRead 采集实际播放的 PCM 给“播放给其他玩家”混音。</summary>
    internal sealed class MusicTap : MonoBehaviour
    {
        private void OnAudioFilterRead(float[] data, int channels)
        {
            try
            {
                if (MusicPlayer.PlayToOthersActive)
                    MusicPlayer.PushMixSamples(data, channels);
            }
            catch { }
        }
    }

}
