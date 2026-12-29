using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 接入系统已安装的权威杀毒软件进行无感知检测：
    /// - 通过 Windows AMSI（Antimalware Scan Interface）让系统当前注册的杀毒引擎扫描内存内容，
    ///   Windows 会使用已安装并注册的安全软件（卡巴斯基 / 360 / 火绒 / Windows Defender 等）；
    /// - 检测本机安装了哪些杀毒软件，默认按查杀能力优先级只选用一个：
    ///   卡巴斯基 > 360 > 火绒 > Windows Defender > 系统 AMSI。
    /// </summary>
    internal static class AvScanner
    {
        [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
        private static extern int AmsiInitialize(string appName, out IntPtr amsiContext);
        [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
        private static extern int AmsiScanBuffer(IntPtr amsiContext, byte[] buffer, uint length, string contentName, IntPtr amsiSession, out uint result);
        [DllImport("amsi.dll")]
        private static extern void AmsiUninitialize(IntPtr amsiContext);

        private static readonly object Gate = new object();
        private static IntPtr _ctx;
        private static bool _ctxFailed;
        public static volatile string ActiveName = "本地安全检测";
        public static volatile bool AmsiReady;

        public static void Init()
        {
            try
            {
                ActiveName = DetectBestAv();
                lock (Gate)
                {
                    if (_ctx == IntPtr.Zero && !_ctxFailed)
                    {
                        try
                        {
                            IntPtr ctx;
                            int hr = AmsiInitialize("DeadlyTrickTranslator", out ctx);
                            if (hr == 0 && ctx != IntPtr.Zero) { _ctx = ctx; AmsiReady = true; }
                            else _ctxFailed = true;
                        }
                        catch { _ctxFailed = true; }
                    }
                }
                DebugLog.Add("SEC", "安全检测引擎：" + ActiveName + (AmsiReady ? "（AMSI 就绪）" : "（AMSI 不可用，使用本地规则/情报库）"));
            }
            catch { }
        }

        public static void Refresh()
        {
            ActiveName = DetectBestAv();
            DebugLog.Add("SEC", "重新检测安全软件：" + ActiveName);
        }

        private static bool DirExists(string root, string sub)
        {
            try { return !string.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, sub)); } catch { return false; }
        }

        /// <summary>按查杀能力优先级选择一个已安装杀毒软件：卡巴斯基 > 360 > 火绒 > Windows Defender。</summary>
        public static string DetectBestAv()
        {
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (DirExists(pf, "Kaspersky Lab") || DirExists(pf86, "Kaspersky Lab")) return "卡巴斯基";
                if (DirExists(pf, "360") || DirExists(pf86, "360") || DirExists(pf86, "360Safe") || DirExists(pf, "360Safe")) return "360";
                if (DirExists(pf, "Huorong") || DirExists(pf86, "Huorong")) return "火绒";
                if (!string.IsNullOrEmpty(pf) && File.Exists(Path.Combine(pf, "Windows Defender", "MpCmdRun.exe"))) return "Windows Defender";
                if (DirExists(pf, "Windows Defender") || DirExists(pf86, "Windows Defender")) return "Windows Defender";
                if (AmsiAvailable()) return "系统杀毒引擎";
            }
            catch { }
            return "本地安全检测";
        }

        private static bool AmsiAvailable()
        {
            try
            {
                IntPtr ctx;
                if (AmsiInitialize("DeadlyTrickTranslatorProbe", out ctx) == 0 && ctx != IntPtr.Zero) { AmsiUninitialize(ctx); return true; }
            }
            catch { }
            return false;
        }

        /// <summary>使用系统 AMSI 杀毒引擎无感知扫描字节内容；命中返回 true。</summary>
        public static bool ScanBytes(byte[] data, string contentName, out string detail)
        {
            detail = "";
            try
            {
                if (data == null || data.Length == 0) return false;
                IntPtr ctx = IntPtr.Zero;
                lock (Gate)
                {
                    if (_ctx == IntPtr.Zero && !_ctxFailed)
                    {
                        try
                        {
                            IntPtr c;
                            if (AmsiInitialize("DeadlyTrickTranslator", out c) == 0 && c != IntPtr.Zero) { _ctx = c; AmsiReady = true; }
                            else _ctxFailed = true;
                        }
                        catch { _ctxFailed = true; }
                    }
                    ctx = _ctx;
                }
                if (ctx == IntPtr.Zero) return false;
                int len = Math.Min(data.Length, 1024 * 1024);
                byte[] buf = data;
                if (len != data.Length)
                {
                    buf = new byte[len];
                    Array.Copy(data, buf, len);
                }
                uint result;
                int hr = AmsiScanBuffer(ctx, buf, (uint)len, contentName ?? "content.bin", IntPtr.Zero, out result);
                if (hr != 0) return false;
                // AMSI_RESULT_DETECTED = 0x8000; 0x4000-0x4FFF = blocked by admin policy
                bool detected = result == 0x8000u || (result >= 0x4000u && result <= 0x4fffu);
                if (detected)
                {
                    detail = "AMSI 检出恶意/风险内容（结果码 0x" + result.ToString("X") + "）";
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
