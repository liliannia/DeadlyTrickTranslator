using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace DeadlyTrickTranslator
{
    /// <summary>第三方图床上传（freeimage.host / iili.io）：图片压缩后上传，返回短链 https://iili.io/<id>.jpg。</summary>
    internal static class ImageHost
    {
        public const int ProviderFreeImage = 1;
        // freeimage.host 的公共演示 API Key（可在 F9 换成自己免费申请的 Key）
        public const string DefaultApiKey = "6d207e02198a847aa98d0a2a901485a5";
        private const string UploadEndpoint = "https://freeimage.host/api/1/upload";
        private static readonly Regex IiliRegex = new Regex(@"^https?://iili\.io/([A-Za-z0-9]{1,8})\.(?:jpg|jpeg)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HttpClient Http = CreateHttp();

        public sealed class UploadResult
        {
            public bool Ok;
            public string Url;
            public string Id;
            public string Error;
        }

        private static HttpClient CreateHttp()
        {
            try
            {
                var h = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = true };
                var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(18) };
                c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 DeadlyTrickTranslator/1.0");
                return c;
            }
            catch { return new HttpClient(); }
        }

        public static string GetApiKey()
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                string k = cfg != null ? (cfg.ImageHostApiKey ?? "").Trim() : "";
                return k.Length > 0 ? k : DefaultApiKey;
            }
            catch { return DefaultApiKey; }
        }

        /// <summary>同步上传（调用方放到 Task.Run，避免卡主线程）。</summary>
        public static UploadResult UploadJpg(byte[] jpg, string apiKey)
        {
            var res = new UploadResult();
            try
            {
                if (jpg == null || jpg.Length == 0) { res.Error = "空图片"; return res; }
                string key = string.IsNullOrWhiteSpace(apiKey) ? DefaultApiKey : apiKey.Trim();
                using (var form = new MultipartFormDataContent())
                {
                    form.Add(new StringContent(key), "key");
                    form.Add(new StringContent("upload"), "action");
                    form.Add(new StringContent("json"), "format");
                    var file = new ByteArrayContent(jpg);
                    file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                    form.Add(file, "source", "dt_image.jpg");
                    using (var resp = Http.PostAsync(UploadEndpoint, form).GetAwaiter().GetResult())
                    {
                        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!resp.IsSuccessStatusCode)
                        {
                            res.Error = "HTTP " + (int)resp.StatusCode + " " + (body ?? "").Trim();
                            if (res.Error.Length > 180) res.Error = res.Error.Substring(0, 180);
                            return res;
                        }
                        string url = null;
                        try
                        {
                            var jo = JObject.Parse(body);
                            var img = jo["image"];
                            if (img != null)
                            {
                                url = img["url"] != null ? img["url"].ToString() : null;
                                if (string.IsNullOrEmpty(url) && img["display_url"] != null) url = img["display_url"].ToString();
                            }
                        }
                        catch { }
                        if (string.IsNullOrEmpty(url)) { res.Error = "响应缺少 image.url"; return res; }
                        var m = IiliRegex.Match(url.Trim());
                        if (!m.Success) { res.Error = "图床返回非预期地址: " + url; return res; }
                        res.Id = m.Groups[1].Value;
                        res.Url = "https://iili.io/" + res.Id + ".jpg";
                        res.Ok = true;
                        return res;
                    }
                }
            }
            catch (Exception e)
            {
                res.Error = e.GetBaseException().Message;
                return res;
            }
        }
    }
}
