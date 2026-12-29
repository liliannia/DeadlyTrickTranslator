using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DeadlyTrickTranslatorInstaller
{
    internal static class Program
    {
        private static bool _zh;

        private static void Msg(string zh, string en)
        {
            Console.WriteLine(_zh ? zh : en);
        }

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            CultureInfo ci = CultureInfo.CurrentUICulture;
            _zh = ci.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string scriptDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string payload = Path.Combine(scriptDir, "payload");

            Msg("Deadly Trick Translator 安装程序 v1.0.3-alpha", "Deadly Trick Translator Installer v1.0.3-alpha");
            Msg("仅部署 BepInEx 环境与翻译模组文件，不修改游戏原始文件。", "Deploys BepInEx and the translator mod only; game files are not modified.");

            if (!Directory.Exists(payload))
            {
                Msg("错误：找不到 payload 文件夹。请把本程序放在完整安装包目录内运行。",
                    "Error: payload folder not found. Put this installer inside the full package folder.");
                Pause();
                return 1;
            }

            string gameDir = args.Length > 0 ? args[0].Trim('"') : FindGameDir();
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                Msg("未能自动识别 Deadly Trick 安装路径，请手动输入游戏目录（包含 DeadlyTrick.exe）：",
                    "Could not detect Deadly Trick automatically. Please enter the game folder (containing DeadlyTrick.exe):");
                gameDir = (Console.ReadLine() ?? "").Trim().Trim('"');
            }
            if (string.IsNullOrWhiteSpace(gameDir) || !File.Exists(Path.Combine(gameDir, "DeadlyTrick.exe")))
            {
                Msg("错误：无效的游戏目录（未找到 DeadlyTrick.exe）。", "Error: invalid game folder (DeadlyTrick.exe not found).");
                Pause();
                return 1;
            }
            gameDir = Path.GetFullPath(gameDir);
            Msg("游戏目录：" + gameDir, "Game folder: " + gameDir);

            if (IsGameRunning())
            {
                Msg("错误：检测到游戏正在运行，请先退出游戏再安装。", "Error: DeadlyTrick is running. Please exit the game first.");
                Pause();
                return 1;
            }

            if (!CanWrite(gameDir))
            {
                if (!IsAdmin())
                {
                    Msg("当前权限无法写入游戏目录，正在请求以管理员身份重新运行……", "No write permission. Re-launching as administrator...");
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = Assembly.GetExecutingAssembly().Location;
                        psi.Arguments = "\"" + gameDir + "\"";
                        psi.UseShellExecute = true;
                        psi.Verb = "runas";
                        Process.Start(psi);
                        return 0;
                    }
                    catch (Exception e)
                    {
                        Msg("提权失败：" + e.Message, "Elevation failed: " + e.Message);
                        Pause();
                        return 1;
                    }
                }
                Msg("错误：即使以管理员身份也无法写入游戏目录。", "Error: cannot write to the game folder even as administrator.");
                Pause();
                return 1;
            }

            HandleExistingInstallation(gameDir, payload);

            // 1) BepInEx core
            string coreSrc = Path.Combine(payload, "BepInEx\\core");
            if (!Directory.Exists(coreSrc))
            {
                Msg("payload 缺少 BepInEx 核心，正在尝试下载（国内优先镜像站，失败回退原站）……",
                    "BepInEx core missing from payload; trying to download (mirror first then original for Chinese locale)...");
                if (!DownloadBepInEx(payload))
                {
                    Msg("错误：下载 BepInEx 失败，请检查网络后重试或使用完整安装包。",
                        "Error: failed to download BepInEx. Check your network or use the full package.");
                    Pause();
                    return 1;
                }
            }
            Msg("部署 BepInEx 框架……", "Deploying BepInEx framework...");
            CopyTreeIfMissing(coreSrc, Path.Combine(gameDir, "BepInEx\\core"));
            string[] rootFiles = new string[] { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" };
            foreach (string f in rootFiles)
            {
                string src = Path.Combine(payload, f);
                string dst = Path.Combine(gameDir, f);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, true);
                    Msg("新增 " + f, "Added " + f);
                }
            }

            // 2) Plugin DLL（始终覆盖更新）
            Msg("部署翻译模组……", "Deploying translator mod...");
            CopyTreeOverwrite(Path.Combine(payload, "plugins\\DeadlyTrickTranslator"),
                Path.Combine(gameDir, "BepInEx\\plugins\\DeadlyTrickTranslator"));

            // 3) 配置（不覆盖已有）
            Msg("写入默认配置与词典（已有配置不会被覆盖）……", "Writing default config and glossary (existing config is preserved)...");
            CopyTreeIfMissing(Path.Combine(payload, "config\\DeadlyTrickTranslator"),
                Path.Combine(gameDir, "BepInEx\\config\\DeadlyTrickTranslator"));

            // 4) 校验
            string dll = Path.Combine(gameDir, "BepInEx\\plugins\\DeadlyTrickTranslator\\DeadlyTrickTranslator.dll");
            string proxy = Path.Combine(gameDir, "winhttp.dll");
            if (File.Exists(dll) && File.Exists(proxy))
            {
                Msg("安装完成。", "Installation complete.");
                Msg("配置目录：" + Path.Combine(gameDir, "BepInEx\\config\\DeadlyTrickTranslator"),
                    "Config folder: " + Path.Combine(gameDir, "BepInEx\\config\\DeadlyTrickTranslator"));
                Msg("下一步：从 Steam 启动游戏，按 F9 打开控制面板，F8 为翻译开关。",
                    "Next: launch the game from Steam, press F9 for the control panel and F8 to toggle translation.");
                if (File.Exists(Path.Combine(gameDir, "BepInEx\\plugins\\DeadlyTrickAI\\DeadlyTrickAI.dll")))
                    Msg("提示：检测到旧版 DeadlyTrickAI，请卸载它或关闭其翻译模块以避免重复翻译。",
                        "Note: old DeadlyTrickAI detected. Remove it or disable its translation to avoid duplicate translation.");
            }
            else
            {
                Msg("错误：安装校验失败，请重试。", "Error: installation verification failed. Please retry.");
                Pause();
                return 1;
            }
            Pause();
            return 0;
        }

        private static void Pause()
        {
            try
            {
                Msg("按任意键退出……", "Press any key to exit...");
                Console.ReadKey(true);
            }
            catch { }
        }

        private static bool IsGameRunning()
        {
            try { return Process.GetProcessesByName("DeadlyTrick").Length > 0; } catch { return false; }
        }

        private static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".dttr_probe_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "probe");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        // ───────────────────────── 旧版/同版本自动更新与冲突处理 ─────────────────────────

        private static string ReadVersion(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                return (File.ReadAllText(path) ?? "").Trim();
            }
            catch { return ""; }
        }

        private static void HandleExistingInstallation(string gameDir, string payload)
        {
            string newVer = ReadVersion(Path.Combine(payload, "plugins\\DeadlyTrickTranslator\\version.txt"));
            string instDir = Path.Combine(gameDir, "BepInEx\\plugins\\DeadlyTrickTranslator");
            string instVer = ReadVersion(Path.Combine(instDir, "version.txt"));
            string instDll = Path.Combine(instDir, "DeadlyTrickTranslator.dll");
            if (!string.IsNullOrEmpty(newVer))
            {
                if (!string.IsNullOrEmpty(instVer))
                {
                    if (string.Equals(instVer, newVer, StringComparison.OrdinalIgnoreCase))
                        Msg("检测到相同版本 " + instVer + "，将执行覆盖更新（防止文件冲突，配置保留）。",
                            "Same version " + instVer + " detected; performing overwrite update to prevent conflicts (config preserved).");
                    else
                        Msg("检测到已安装版本 " + instVer + "，将自动更新到 " + newVer + "（配置保留）。",
                            "Installed version " + instVer + " detected; updating to " + newVer + " (config preserved).");
                }
                else if (File.Exists(instDll))
                {
                    Msg("检测到旧版本插件文件，将自动覆盖更新到 " + newVer + "。",
                        "Existing plugin files detected; updating to " + newVer + ".");
                }
            }

            // 旧版 DeadlyTrickAI 与本模组同时启用会重复翻译：自动移出插件目录（保留备份），防止冲突
            string oldPlug = Path.Combine(gameDir, "BepInEx\\plugins\\DeadlyTrickAI");
            string oldCfg = Path.Combine(gameDir, "BepInEx\\config\\DeadlyTrickAI");
            if (Directory.Exists(oldPlug) || Directory.Exists(oldCfg))
            {
                try
                {
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    string backupRoot = Path.Combine(gameDir, "BepInEx\\_disabled_mods", "DeadlyTrickAI_" + stamp);
                    Directory.CreateDirectory(backupRoot);
                    if (Directory.Exists(oldPlug))
                    {
                        Directory.Move(oldPlug, Path.Combine(backupRoot, "plugin"));
                        Msg("已禁用旧版 DeadlyTrickAI 插件并备份到 " + backupRoot + "，避免冲突。",
                            "Disabled legacy DeadlyTrickAI plugin (backed up to " + backupRoot + ") to avoid conflicts.");
                    }
                    if (Directory.Exists(oldCfg))
                    {
                        Directory.Move(oldCfg, Path.Combine(backupRoot, "config"));
                        Msg("已移出旧版 DeadlyTrickAI 配置到备份目录。", "Moved legacy DeadlyTrickAI config to backup folder.");
                    }
                }
                catch (Exception e)
                {
                    Msg("处理旧版 DeadlyTrickAI 失败：" + e.Message, "Failed to disable legacy DeadlyTrickAI: " + e.Message);
                }
            }
        }

        // ───────────────────────── Steam 路径智能识别 ─────────────────────────

        private static string FindGameDir()
        {
            var libraries = new List<string>();
            string steamPath = ReadSteamPath();
            if (!string.IsNullOrEmpty(steamPath) && Directory.Exists(steamPath))
            {
                AddUnique(libraries, steamPath);
                ParseLibraryVdf(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"), libraries);
                ParseLibraryVdf(Path.Combine(steamPath, "config", "libraryfolders.vdf"), libraries);
            }
            foreach (string lib in new List<string>(libraries))
            {
                string hit = CheckLibrary(lib);
                if (!string.IsNullOrEmpty(hit)) return hit;
            }
            string un = SearchUninstallRegistry();
            if (!string.IsNullOrEmpty(un)) return un;
            string[] defaults = new string[]
            {
                @"C:\Program Files (x86)\Steam\steamapps\common\Deadly Trick",
                @"C:\Program Files\Steam\steamapps\common\Deadly Trick",
                @"D:\SteamLibrary\steamapps\common\Deadly Trick",
                @"E:\SteamLibrary\steamapps\common\Deadly Trick",
                @"D:\Steam\steamapps\common\Deadly Trick"
            };
            foreach (string d in defaults)
            {
                if (File.Exists(Path.Combine(d, "DeadlyTrick.exe"))) return d;
            }
            return "";
        }

        private static string ReadSteamPath()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (k != null)
                    {
                        string p = k.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(p)) return p.Replace('/', '\\');
                    }
                }
            }
            catch { }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"))
                {
                    if (k != null)
                    {
                        string p = k.GetValue("InstallPath") as string;
                        if (!string.IsNullOrEmpty(p)) return p.Replace('/', '\\');
                    }
                }
            }
            catch { }
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam"))
                {
                    if (k != null)
                    {
                        string p = k.GetValue("InstallPath") as string;
                        if (!string.IsNullOrEmpty(p)) return p.Replace('/', '\\');
                    }
                }
            }
            catch { }
            return "";
        }

        private static void ParseLibraryVdf(string vdfPath, List<string> libraries)
        {
            try
            {
                if (!File.Exists(vdfPath)) return;
                string text = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                    AddUnique(libraries, m.Groups[1].Value.Replace("\\\\", "\\"));
                foreach (Match m in Regex.Matches(text, "\"\\d+\"\\s+\"([A-Za-z]:[^\"]+)\""))
                    AddUnique(libraries, m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch { }
        }

        private static string CheckLibrary(string lib)
        {
            try
            {
                if (string.IsNullOrEmpty(lib)) return "";
                string direct = Path.Combine(lib, "steamapps", "common", "Deadly Trick");
                if (File.Exists(Path.Combine(direct, "DeadlyTrick.exe"))) return direct;
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) return "";
                foreach (string acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    try
                    {
                        string t = File.ReadAllText(acf);
                        if (t.IndexOf("Deadly Trick", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        Match m = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"");
                        if (m.Success)
                        {
                            string d = Path.Combine(apps, "common", m.Groups[1].Value);
                            if (File.Exists(Path.Combine(d, "DeadlyTrick.exe"))) return d;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        private static string SearchUninstallRegistry()
        {
            string[] roots = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string rp in roots)
                {
                    try
                    {
                        using (RegistryKey rk = root.OpenSubKey(rp))
                        {
                            if (rk == null) continue;
                            foreach (string name in rk.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey sk = rk.OpenSubKey(name))
                                    {
                                        if (sk == null) continue;
                                        string dn = sk.GetValue("DisplayName") as string;
                                        if (string.IsNullOrEmpty(dn) || dn.IndexOf("Deadly Trick", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                        string loc = sk.GetValue("InstallLocation") as string;
                                        if (!string.IsNullOrEmpty(loc) && File.Exists(Path.Combine(loc, "DeadlyTrick.exe"))) return loc;
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return "";
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            string norm = value.Trim().Trim('"');
            foreach (string x in list)
                if (string.Equals(x, norm, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(norm);
        }

        // ───────────────────────── 文件复制 ─────────────────────────

        private static void CopyTreeIfMissing(string srcDir, string dstDir)
        {
            if (!Directory.Exists(srcDir)) return;
            if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            foreach (string src in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = src.Substring(srcDir.Length).TrimStart('\\');
                string dst = Path.Combine(dstDir, rel);
                string parent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
                if (!File.Exists(dst))
                {
                    File.Copy(src, dst, false);
                    Msg("新增 " + rel, "Added " + rel);
                }
            }
        }

        private static void CopyTreeOverwrite(string srcDir, string dstDir)
        {
            if (!Directory.Exists(srcDir)) return;
            if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            foreach (string src in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = src.Substring(srcDir.Length).TrimStart('\\');
                string dst = Path.Combine(dstDir, rel);
                string parent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
                try
                {
                    File.Copy(src, dst, true);
                    Msg("更新 " + rel, "Updated " + rel);
                }
                catch (Exception e)
                {
                    Msg("无法更新 " + rel + "：" + e.Message, "Failed to update " + rel + ": " + e.Message);
                }
            }
        }

        // ───────────────────────── BepInEx 下载（镜像优先，原站回退） ─────────────────────────

        private static bool DownloadBepInEx(string payloadDir)
        {
            string original = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.2/BepInEx_win_x64_5.4.23.2.zip";
            string mirror = "https://gh-proxy.com/" + original;
            string[] urls = _zh ? new string[] { mirror, original } : new string[] { original };
            string temp = Path.Combine(Path.GetTempPath(), "dttr_bepinex_" + Guid.NewGuid().ToString("N") + ".zip");
            string tempDir = temp + "_x";
            try
            {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
                bool ok = false;
                foreach (string url in urls)
                {
                    try
                    {
                        Msg("下载 BepInEx: " + url, "Downloading BepInEx: " + url);
                        using (WebClient wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "DeadlyTrickTranslatorInstaller/1.0");
                            wc.DownloadFile(url, temp);
                        }
                        if (File.Exists(temp) && new FileInfo(temp).Length > 100000) { ok = true; break; }
                    }
                    catch (Exception e) { Msg("下载失败：" + e.Message, "Download failed: " + e.Message); }
                }
                if (!ok) return false;
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                ZipFile.ExtractToDirectory(temp, tempDir);
                string core = Path.Combine(tempDir, "BepInEx", "core");
                if (Directory.Exists(core))
                {
                    CopyTreeIfMissing(core, Path.Combine(payloadDir, "BepInEx", "core"));
                    foreach (string f in new string[] { "winhttp.dll", "doorstop_config.ini" })
                    {
                        string src = Path.Combine(tempDir, f);
                        string dst = Path.Combine(payloadDir, f);
                        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst, true);
                    }
                    return Directory.Exists(Path.Combine(payloadDir, "BepInEx", "core"));
                }
                return false;
            }
            catch { return false; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
