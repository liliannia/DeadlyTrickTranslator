using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// GitHub Release 更新检查（仓库 liliannia/DeadlyTrickTranslator）。
    /// 从 v1.0.8-beta 起 GitHub 发行包使用与 PluginVersion 对应的 tag（如 v1.0.8-beta），本模块读取 latest release 的 tag_name 比较版本。
    /// </summary>
    internal static class UpdateChecker
    {
        public const string GitHubUrl = "https://github.com/liliannia/DeadlyTrickTranslator";
        private const string ApiLatest = "https://api.github.com/repos/liliannia/DeadlyTrickTranslator/releases/latest";
        private static readonly HttpClient Http = CreateHttp();
        private static readonly ConcurrentQueue<Action> MainQueue = new ConcurrentQueue<Action>();

        public static volatile bool Checking;
        public static volatile bool HasUpdate;
        public static volatile string LatestTag = "";
        public static volatile string LatestUrl = "";
        public static volatile string LatestAssetUrl = "";
        public static volatile string StatusZh = "";
        public static volatile string StatusEn = "";
        private static float _nextAutoAt = -1f;
        private static bool _autoTried;
        private static float _lastManualAt;

        private static HttpClient CreateHttp()
        {
            try
            {
                var h = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = true };
                var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(12) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeadlyTrickTranslator/" + Plugin.PluginVersion);
                c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                return c;
            }
            catch { return new HttpClient(); }
        }

        public static void Tick()
        {
            try
            {
                Action a;
                while (MainQueue.TryDequeue(out a)) { try { a(); } catch { } }
                if (_autoTried || Checking) return;
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || !cfg.AutoCheckUpdates) return;
                float now = Time.realtimeSinceStartup;
                if (_nextAutoAt < 0f) { _nextAutoAt = now + 6f; return; } // 启动后延迟 6 秒再检查
                if (now < _nextAutoAt) return;
                _autoTried = true;
                CheckAsync(false);
            }
            catch { }
        }

        public static void CheckAsync(bool manual)
        {
            try
            {
                if (Checking) return;
                float now = Time.realtimeSinceStartup;
                if (manual && now - _lastManualAt < 3f) return;
                if (manual) _lastManualAt = now;
                Checking = true;
                if (manual)
                {
                    StatusZh = "正在检查更新...";
                    StatusEn = "Checking for updates...";
                }
                Task.Run(async () =>
                {
                    bool ok = false;
                    string tag = "", url = "", asset = "", err = "";
                    try
                    {
                        using (var resp = await Http.GetAsync(ApiLatest).ConfigureAwait(false))
                        {
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (resp.IsSuccessStatusCode)
                            {
                                var jo = JObject.Parse(body);
                                tag = jo["tag_name"] != null ? jo["tag_name"].ToString() : "";
                                url = jo["html_url"] != null ? jo["html_url"].ToString() : GitHubUrl;
                                if (jo["assets"] is JArray arr && arr.Count > 0)
                                {
                                    foreach (var a in arr)
                                    {
                                        string nm = a["name"] != null ? a["name"].ToString() : "";
                                        string dl = a["browser_download_url"] != null ? a["browser_download_url"].ToString() : "";
                                        if (string.IsNullOrEmpty(dl)) continue;
                                        if (nm.IndexOf("Compiled", StringComparison.OrdinalIgnoreCase) >= 0 || nm.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                                        {
                                            asset = dl;
                                            if (nm.IndexOf("Compiled", StringComparison.OrdinalIgnoreCase) >= 0) break;
                                        }
                                    }
                                }
                                ok = !string.IsNullOrWhiteSpace(tag);
                            }
                            else
                            {
                                err = "HTTP " + (int)resp.StatusCode;
                            }
                        }
                    }
                    catch (Exception e) { err = e.GetBaseException().Message; }
                    MainQueue.Enqueue(() =>
                    {
                        Checking = false;
                        if (ok)
                        {
                            LatestTag = tag;
                            LatestUrl = string.IsNullOrWhiteSpace(url) ? GitHubUrl : url;
                            LatestAssetUrl = asset;
                            int cmp = CompareVersion(tag, Plugin.PluginVersion);
                            HasUpdate = cmp > 0;
                            if (HasUpdate)
                            {
                                StatusZh = "发现新版本：" + tag + "（当前 " + Plugin.PluginVersion + "）";
                                StatusEn = "New version available: " + tag + " (current " + Plugin.PluginVersion + ")";
                            }
                            else
                            {
                                StatusZh = "已是最新版本（" + Plugin.PluginVersion + "）";
                                StatusEn = "Up to date (" + Plugin.PluginVersion + ")";
                            }
                        }
                        else if (manual)
                        {
                            StatusZh = "检查更新失败（可能仓库尚未发布 Release 或网络不可用）" + (string.IsNullOrEmpty(err) ? "" : "：" + err);
                            StatusEn = "Update check failed (no release published yet or network unavailable)" + (string.IsNullOrEmpty(err) ? "" : ": " + err);
                        }
                    });
                });
            }
            catch (Exception e)
            {
                Checking = false;
                if (manual) { StatusZh = "检查更新失败：" + e.Message; StatusEn = "Update check failed: " + e.Message; }
            }
        }

        public static void OpenReleasePage()
        {
            try { Application.OpenURL(string.IsNullOrWhiteSpace(LatestUrl) ? GitHubUrl : LatestUrl); } catch { }
        }

        public static void OpenGitHub()
        {
            try { Application.OpenURL(GitHubUrl); } catch { }
        }

        private static int CompareVersion(string remoteTag, string localVersion)
        {
            try
            {
                int[] r = ParseVer(remoteTag);
                int[] l = ParseVer(localVersion);
                if (r == null || l == null) return 0;
                for (int i = 0; i < 3; i++)
                {
                    if (r[i] > l[i]) return 1;
                    if (r[i] < l[i]) return -1;
                }
                return 0;
            }
            catch { return 0; }
        }

        private static int[] ParseVer(string s)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                s = s.Trim();
                if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
                int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
                if (cut >= 0) s = s.Substring(0, cut);
                var parts = s.Split('.');
                int[] r = new int[3];
                for (int i = 0; i < 3; i++)
                {
                    int v = 0;
                    if (i < parts.Length) int.TryParse(parts[i], out v);
                    r[i] = v;
                }
                return r;
            }
            catch { return null; }
        }
    }
}
