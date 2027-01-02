using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 开发者赞助 API Key 保险库（仅 DeepL Free 翻译 + 硅基流动 STT 默认免费模型 SenseVoiceSmall）。
    /// 更新/更换 Key：只需生成新的 AES-256-CBC + HMAC-SHA256 密文（每条格式 IV16 + MAC32 + 密文，整体 Base64）
    /// 替换下方 DeeplFreeBlobs / SiliconFlowBlobs 数组即可；数组下标+1 即日志中的 Key 编号（#1..#N）。
    /// 若连主密钥也轮换，需同步替换 KeyParts（每段 8 字节 Base64，与 KeyPad 异或恢复 32 字节 AES 密钥）。
    /// 密钥以 AES-256-CBC + HMAC-SHA256 密文存放，运行时由分散混淆的密钥片段恢复后仅在内存解密；
    /// 256 位对称加密在 Grover 模型下仍有约 128 位量子安全强度，但客户端内置密钥无法从密码学上阻止
    /// 有能力逆向工程本机 DLL 的攻击者提取；若需要真正的服务端保密，应改为自建代理服务器。
    /// 硅基流动 Key 不会用于 LLM，仅用于 STT 且仅限 SenseVoiceSmall。
    /// </summary>
    internal static class DeveloperKeys
    {
        private const string DefaultSttModel = "FunAudioLLM/SenseVoiceSmall";
        private const string SiliconFlowHost = "api.siliconflow.cn";

        // AES-256-CBC + HMAC-SHA256 密文（每条：IV16 + HMAC32 + Cipher）
        private static readonly string[] DeeplFreeBlobs =
        {
            "8WRZOLC7eRixko36NEzZ1ihzPlWL5txdg0XCmhRJ80BEGUOB55W+GC6dAbvFyRaaJydewHCDjPzKvSvSmlNR65iyZ/8nwjrOx1wkAjWIMxYzgfqo6eeX5XK7hkTI/NYJ",
            "iuJAROUTPq/5plMRLiZeQV66RNysgti5pQ6rXv0l8rDKO7JUoBSnNRCtzINGyfxAyjh4SC9Hh9C3paQLlI/JBmgtRbFvgzzyRVt/EiKyKFQT1ZuPvDzKjHFuXIGmbE7U",
            "SlgCdGx2VMn4FRNyZ4qaBrx8UQyRHU+CEhYcwCIlDfLMa3lZveOnCFBVytrLgXMK54dtrRbqTv1AGolvJyEtTDKaKIONmvA7kfS5Wok/Z/XfKf03KmCfTr8SKcUgJCzA",
            "6ysqMt+rLbS0pUHtluGKyCsYqXvbSdNrcg3DFvGdXLknbmxU9+fFJNkQVqFu4BD363vYzrcrOns0CgCmp+N29/h5Ev3A1GOrusvv8pWCIMCdWOgZ0zpTgaP+kZXLulVJ",
            "Zw5h1iUM6TeEXQ43oTx+EkcuRlDQ5DnZ9SxxcP9KhqFOg5uBao2p+yj3x+btPz07VzVJdoEKKsIIU2daM2fUi4zsA/WSHJTUHikmJIvuODXmzBWaExS2v6dE4Gy4yJjO"
        };

        private static readonly string[] SiliconFlowBlobs =
        {
            "DjrCnDLjHXbePvCZHOxWYVQioe3AWst9E1qde4SuOpRtQi4EMZNyPbUGYI0Mw7O7tf4i90WW15EryKLASrQFymf0LqWlOxIY80hIQ6Rx1fLL1/P5oulRZKCalRm1ip/O/ptQenjFH24keOTrzakgsQ==",
            "6K/EjUu3Xabu0PEQVwzsbRe+aX5WRGvBhY6iYzIihaxxzO/2dhtmYHspZ4FXw/vNyF7+nugIzJbywMLKs5Ppr+InWsOUdg4SKa7f1eheQPUlQwo5Smej+rrlY9svzaC/tpY/jDH2/7pkaRv082QLHQ==",
            "7cwDpG+c1YDgQkrDYZngjnNWhpJkP55spbceCMPtdhv6SC2KDbQpG9kqXdXMs0ve6sl6K3IRLMTzuzrkSERZLJA7WWY7USgkyG9sR/uX1Z2xpSJV0+9r4iC8I1JQ1R+g5DpQonEHHwtGPNvW55z+Fw==",
            "MXpJfpvLO3jW6j6aBkQcljYyeQ3BBuKWWmKPkbuAk2PUYO6ycWr8fhfldCLGXYClbBkRMG9gOoa7PHdMEvBLPyFomOjmN+M/7WprlssD0IPrbytUKSPnqBmgxNF+fTcVT72mbf8EydMXOBTfvvw+sg==",
            "pMu9+PRUFyyFIpItq+CKE8uvZk3ZXvVZBMpYqnkbFRHGBrDklxyvOQVJlz2hFBiufS+xPDK5VHIyiHhJ+s5wgJ5bw7G/o5FHXkWCIVkMRTa5mJgTIhggrr+pvjdr8wRCVeZxpjhahqTZes+8MkfUtg=="
        };

        // 主密钥分片（与 KeyPad 异或还原 32 字节 AES 密钥；仅用于提高静态 Strings/二进制扫描难度）
        private static readonly string[] KeyParts =
        {
            "lEaryV6WJMY=", "06OC2ZXocvg=", "uyQyc+PHmiM=", "PGL12rP1H6I="
        };
        private static readonly byte[] KeyPad =
        {
            0x5A, 0xA5, 0x3C, 0xC3, 0x69, 0x96, 0x1E, 0xE1,
            0x7B, 0x84, 0x2D, 0xD2, 0x4F, 0xB0, 0x88, 0x77,
            0x13, 0xEC, 0x41, 0xBE, 0x0F, 0xF0, 0x92, 0x6D,
            0x37, 0xC8, 0x56, 0xA9, 0x2A, 0xD5, 0x63, 0x9C
        };

        private static readonly Lazy<string[]> DeeplKeys = new Lazy<string[]>(() => DecryptAll(DeeplFreeBlobs));
        private static readonly Lazy<string[]> SfKeys = new Lazy<string[]>(() => DecryptAll(SiliconFlowBlobs));
        private static int _deeplSeq = -1;
        private static int _sttSeq = -1;
        private static readonly ConcurrentDictionary<string, DateTime> Cooling = new ConcurrentDictionary<string, DateTime>();
        private static string _lastDeepLMode = "";
        private static string _lastSttMode = "";
        private static readonly object LogLock = new object();

        private static void LogMode(bool stt, string signature, string msg)
        {
            lock (LogLock)
            {
                if (stt) { if (_lastSttMode == signature) return; _lastSttMode = signature; }
                else { if (_lastDeepLMode == signature) return; _lastDeepLMode = signature; }
            }
            DebugLog.Add("TRANS", msg);
        }

        private static int DevIndex(string[] arr, string key)
        {
            try
            {
                if (arr == null || key == null) return 0;
                for (int i = 0; i < arr.Length; i++)
                    if (string.Equals(arr[i], key, StringComparison.Ordinal)) return i + 1;
            }
            catch { }
            return 0;
        }

        private static byte[] BuildMasterKey()
        {
            byte[] key = new byte[32];
            for (int i = 0; i < 4; i++)
            {
                byte[] part = Convert.FromBase64String(KeyParts[i]);
                for (int j = 0; j < 8 && j < part.Length; j++)
                {
                    int idx = i * 8 + j;
                    key[idx] = (byte)(part[j] ^ KeyPad[idx]);
                }
            }
            return key;
        }

        private static string[] DecryptAll(string[] blobs)
        {
            try
            {
                byte[] key = BuildMasterKey();
                byte[] macKey;
                using (var sha = SHA256.Create())
                    macKey = sha.ComputeHash(Encoding.UTF8.GetBytes(Convert.ToBase64String(key) + "|dtnc-v1"));
                var list = new List<string>();
                foreach (string b64 in blobs)
                {
                    try
                    {
                        byte[] all = Convert.FromBase64String(b64);
                        if (all.Length < 48 + 16) continue;
                        byte[] iv = new byte[16];
                        byte[] mac = new byte[32];
                        byte[] ct = new byte[all.Length - 48];
                        Buffer.BlockCopy(all, 0, iv, 0, 16);
                        Buffer.BlockCopy(all, 16, mac, 0, 32);
                        Buffer.BlockCopy(all, 48, ct, 0, ct.Length);
                        byte[] macInput = new byte[iv.Length + ct.Length];
                        Buffer.BlockCopy(iv, 0, macInput, 0, iv.Length);
                        Buffer.BlockCopy(ct, 0, macInput, iv.Length, ct.Length);
                        byte[] calc;
                        using (var hmac = new HMACSHA256(macKey)) calc = hmac.ComputeHash(macInput);
                        bool macOk = true;
                        for (int i = 0; i < mac.Length; i++) if (mac[i] != calc[i]) { macOk = false; break; }
                        if (!macOk) continue;
                        string plain;
                        using (var aes = Aes.Create())
                        {
                            aes.KeySize = 256;
                            aes.Mode = CipherMode.CBC;
                            aes.Padding = PaddingMode.PKCS7;
                            aes.Key = key;
                            aes.IV = iv;
                            using (var dec = aes.CreateDecryptor())
                            {
                                byte[] data = dec.TransformFinalBlock(ct, 0, ct.Length);
                                plain = Encoding.UTF8.GetString(data);
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(plain)) list.Add(plain.Trim());
                    }
                    catch { }
                }
                return list.ToArray();
            }
            catch { return new string[0]; }
        }

        /// <summary>统一 DeepL 用户 Key（兼容旧版 Free/Pro 字段）。</summary>
        public static string GetUserDeepLKey(TranslateConfig cfg)
        {
            if (cfg == null) return "";
            string k = (cfg.DeepLApiKey ?? "").Trim();
            if (!string.IsNullOrEmpty(k)) return k;
            // 兼容尚未迁移的旧配置
            k = (cfg.DeepLProApiKey ?? "").Trim();
            if (!string.IsNullOrEmpty(k)) return k;
            return (cfg.DeepLFreeApiKey ?? "").Trim();
        }

        /// <summary>DeepL Key 自动识别：以 :fx 结尾为 Free，否则为 Pro。</summary>
        public static bool IsDeepLFreeKey(string key)
        {
            return !string.IsNullOrWhiteSpace(key) && key.Trim().EndsWith(":fx", StringComparison.OrdinalIgnoreCase);
        }

        public static bool HasOwnDeepLKey(TranslateConfig cfg)
        {
            return !string.IsNullOrWhiteSpace(GetUserDeepLKey(cfg));
        }

        public static bool HasOwnSttKey(SttConfig stt)
        {
            return stt != null && !string.IsNullOrWhiteSpace(stt.ApiKey);
        }

        public static bool HasAnyOwnKey(TranslateConfig cfg, SttConfig stt)
        {
            return HasOwnDeepLKey(cfg) || HasOwnSttKey(stt);
        }

        private static bool IsCooling(string key)
        {
            DateTime until;
            if (Cooling.TryGetValue(key, out until))
            {
                if (DateTime.UtcNow < until) return true;
                DateTime ignored;
                Cooling.TryRemove(key, out ignored);
            }
            return false;
        }

        public static void MarkSuccess(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            DateTime ignored;
            Cooling.TryRemove(key, out ignored);
        }

        public static void MarkFailure(string key, int statusCode)
        {
            if (string.IsNullOrEmpty(key)) return;
            int di = DevIndex(DeeplKeys.Value, key);
            int si = di > 0 ? 0 : DevIndex(SfKeys.Value, key);
            // 用户自己的 Key 不自动屏蔽/不计入冷却，只记录有限日志
            if (di <= 0 && si <= 0)
            {
                // 用户 Key：不加入冷却，用户可自行检查/更换
                return;
            }
            int sec = 10;
            string reason;
            if (statusCode == 429) { sec = 20; reason = "限流 HTTP 429"; }
            else if (statusCode == 401 || statusCode == 403) { sec = 300; reason = "认证失败 HTTP " + statusCode; }
            else if (statusCode == 456) { sec = 300; reason = "DeepL 额度耗尽 HTTP 456"; }
            else if (statusCode >= 500) { sec = 10; reason = "服务端错误 HTTP " + statusCode; }
            else { sec = 10; reason = "网络/连接失败"; }

            DateTime existing;
            bool already = Cooling.TryGetValue(key, out existing) && DateTime.UtcNow < existing;
            Cooling[key] = DateTime.UtcNow.AddSeconds(sec);
            if (!already)
            {
                string svc = di > 0 ? ("开发者 DeepL Free Key #" + di) : ("开发者硅基流动 STT Key #" + si);
                string action = sec >= 300 ? ("已自动屏蔽 " + sec + " 秒（期间不再使用，之后自动恢复尝试）") : ("已临时冷却 " + sec + " 秒");
                DebugLog.Add("TRANS", "开发者 API：" + svc + " 失效（" + reason + "），" + action + "，自动切换下一个可用 Key");
            }
        }

        private static List<string> Rotate(string[] source, ref int seq)
        {
            var list = new List<string>();
            if (source == null || source.Length == 0) return list;
            int start = (int)((uint)Interlocked.Increment(ref seq) % (uint)source.Length);
            for (int i = 0; i < source.Length; i++)
            {
                string k = source[(start + i) % source.Length];
                if (!string.IsNullOrWhiteSpace(k) && !IsCooling(k)) list.Add(k);
            }
            return list;
        }

        /// <summary>DeepL Free 可用 Key 列表：赞助开关打开时只用开发者赞助 Key（忽略但不清除用户自己的 Key）；关闭时使用用户自己的 Key。</summary>
        public static List<string> GetDeepLFreeKeys(TranslateConfig cfg)
        {
            var list = new List<string>();
            if (cfg == null) return list;
            if (cfg.UseDeveloperSponsoredKeys)
            {
                var dev = Rotate(DeeplKeys.Value, ref _deeplSeq);
                if (dev.Count > 0)
                {
                    int idx = DevIndex(DeeplKeys.Value, dev[0]);
                    LogMode(false, "deepl-dev", "开发者 API：翻译启用开发者赞助 DeepL Free Key #" + idx + "（共 " + DeeplKeys.Value.Length + " 个自动轮换；公益性质，不保证可用性）");
                    return dev;
                }
                LogMode(false, "deepl-cool", "开发者 API：开发者 DeepL Free Key 当前全部冷却/失效，自动回退 Google/Bing");
                return list;
            }
            string userKey = GetUserDeepLKey(cfg);
            if (!string.IsNullOrWhiteSpace(userKey))
            {
                list.Add(userKey);
                string kind = IsDeepLFreeKey(userKey) ? "DeepL Free（:fx）" : "DeepL Pro";
                LogMode(false, "deepl-user", "开发者 API：翻译启用用户自己配置的 DeepL Key（自动识别为 " + kind + "）");
                return list;
            }
            LogMode(false, "deepl-none", "开发者 API：未启用赞助 Key 且未配置 DeepL Key，使用 Google/Bing");
            return list;
        }

        public static bool IsSponsoredSttEligible(SttConfig stt, TranslateConfig trans, string baseUrl, string model)
        {
            if (stt == null || trans == null || !trans.UseDeveloperSponsoredKeys) return false;
            string b = (baseUrl ?? "").Trim();
            if (b.Length > 0 && b.IndexOf(SiliconFlowHost, StringComparison.OrdinalIgnoreCase) < 0) return false;
            string m = string.IsNullOrWhiteSpace(model) ? DefaultSttModel : model.Trim();
            return string.Equals(m, DefaultSttModel, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>STT Key 列表：赞助开关打开时只用开发者赞助 Key（忽略但不清除用户自己的 Key，且仅限默认 SiliconFlow + SenseVoiceSmall）；关闭时使用用户自己的 STT Key。</summary>
        public static List<string> GetSttKeys(SttConfig stt, TranslateConfig trans, string baseUrl, string model, out bool sponsored)
        {
            sponsored = false;
            var list = new List<string>();
            if (trans != null && trans.UseDeveloperSponsoredKeys)
            {
                if (!IsSponsoredSttEligible(stt, trans, baseUrl, model))
                {
                    LogMode(true, "stt-ineligible", "开发者 API：STT 赞助 Key 仅支持默认 SiliconFlow + FunAudioLLM/SenseVoiceSmall；当前模型/地址不匹配，已跳过赞助 Key（不使用用户 Key）");
                    return list;
                }
                var dev = Rotate(SfKeys.Value, ref _sttSeq);
                if (dev.Count > 0)
                {
                    int idx = DevIndex(SfKeys.Value, dev[0]);
                    sponsored = true;
                    LogMode(true, "stt-dev", "开发者 API：STT 启用开发者赞助硅基流动 Key #" + idx + "（共 " + SfKeys.Value.Length + " 个自动轮换，仅默认免费模型 SenseVoiceSmall，不用于 LLM；公益性质，不保证可用性）");
                    return dev;
                }
                LogMode(true, "stt-cool", "开发者 API：开发者硅基流动 STT Key 当前全部冷却/失效，回退本地 Whisper（若可用）");
                return list;
            }
            if (stt != null && !string.IsNullOrWhiteSpace(stt.ApiKey))
            {
                list.Add(stt.ApiKey.Trim());
                LogMode(true, "stt-user", "开发者 API：STT 启用用户自己配置的 Key");
                return list;
            }
            LogMode(true, "stt-none", "开发者 API：未启用赞助 Key 且未配置 STT Key，将使用本地 Whisper（若可用）");
            return list;
        }

        public static bool HasSponsoredStt(SttConfig stt, TranslateConfig trans, string baseUrl, string model)
        {
            if (trans == null || !trans.UseDeveloperSponsoredKeys) return false;
            if (!IsSponsoredSttEligible(stt, trans, baseUrl, model)) return false;
            return SfKeys.Value != null && SfKeys.Value.Length > 0;
        }
    }
}
