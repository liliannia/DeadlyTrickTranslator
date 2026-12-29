using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Server.Game;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 管理员：主机在 F9「屏蔽词」页配置管理员名单（每行一个玩家名，按添加顺序为继承顺位），也可直接从当前房间玩家中点选添加。
    /// 管理员可在 UI 直接踢人/开始游戏，或在普通聊天输入 !kick 玩家名 / !start，由主机端校验后执行。
    /// 聊天 !help / ！help（感叹号中英文均可）查看指令。
    /// </summary>
    internal static class AdminManager
    {
        public const string HelpText = "指令: !help 帮助 | !admins 管理员列表 | !img on/off 图片开关(主机) | !kick 玩家名(管理员) | !start 开始游戏(管理员)";

        public static List<string> GetAdmins()
        {
            var list = new List<string>();
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null) return list;
                foreach (var part in Regex.Split(cfg.AdminPlayers ?? "", "[\r\n,，]+"))
                {
                    string s = (part ?? "").Trim();
                    if (s.Length > 0 && !list.Contains(s)) list.Add(s);
                }
            }
            catch { }
            return list;
        }

        public static bool IsAdminName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            return GetAdmins().Any(a => string.Equals(a, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public static void SaveAdmins(List<string> list)
        {
            try
            {
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null) return;
                cfg.AdminPlayers = string.Join("\n", list.ToArray());
                Plugin.Store.SaveConfig();
            }
            catch { }
        }

        public static void AddAdmin(string name)
        {
            try
            {
                name = (name ?? "").Trim();
                if (name.Length == 0) return;
                var list = GetAdmins();
                if (list.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) return;
                list.Add(name);
                SaveAdmins(list);
                DebugLog.Add("ADMIN", "已添加管理员: " + name);
            }
            catch { }
        }

        public static void RemoveAdmin(string name)
        {
            try
            {
                var list = GetAdmins();
                if (list.RemoveAll(x => string.Equals(x, name ?? "", StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    SaveAdmins(list);
                    DebugLog.Add("ADMIN", "已移除管理员: " + name);
                }
            }
            catch { }
        }

        public static void MoveAdmin(int index, int dir)
        {
            try
            {
                var list = GetAdmins();
                int ni = index + dir;
                if (index < 0 || index >= list.Count || ni < 0 || ni >= list.Count) return;
                string tmp = list[index]; list[index] = list[ni]; list[ni] = tmp;
                SaveAdmins(list);
            }
            catch { }
        }

        public sealed class RoomPlayer
        {
            public int Pid;
            public string Name;
            public bool IsHost;
            public bool IsAdmin;
        }

        public static List<RoomPlayer> GetRoomPlayers()
        {
            var result = new List<RoomPlayer>();
            try
            {
                var room = GameRoom.Instance;
                if (room == null || room.Players == null) return result;
                foreach (var p in room.Players)
                {
                    if (p == null) continue;
                    var rp = new RoomPlayer();
                    rp.Name = p.Name ?? "";
                    rp.Pid = p.PublicInfo != null ? p.PublicInfo.PlayerId : 0;
                    try { rp.IsHost = room.Host == p; } catch { }
                    rp.IsAdmin = IsAdminName(rp.Name);
                    result.Add(rp);
                }
            }
            catch { }
            return result;
        }

        public static string LocalPlayerName()
        {
            try
            {
                var room = GameRoom.Instance;
                if (room == null || room.Players == null) return "";
                int my = 0;
                try { my = Managers.Player != null ? Managers.Player.MyPlayerID : 0; } catch { }
                var p = room.Players.FirstOrDefault(x => x != null && x.PublicInfo != null && x.PublicInfo.PlayerId == my);
                return p != null ? (p.Name ?? "") : "";
            }
            catch { return ""; }
        }

        public static bool IsLocalAdmin()
        {
            try { return Gate.HostActive() || IsAdminName(LocalPlayerName()); } catch { return false; }
        }

        /// <summary>本机执行开始游戏（主机端直接调用；管理员客户端发送 !start 指令由主机校验执行）。</summary>
        public static bool RequestStartGame(out string msg)
        {
            msg = "";
            try
            {
                if (Gate.HostActive())
                {
                    bool ok = HostStartGame();
                    msg = ok ? "已开始游戏" : "开始游戏失败";
                    return ok;
                }
                if (!IsLocalAdmin()) { msg = "仅主机或管理员可开始游戏"; return false; }
                string name = LocalPlayerName();
                SendRawChat("!start");
                msg = "已向主机发送开始游戏请求";
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("admin.start", e); msg = "开始游戏失败"; return false; }
        }

        /// <summary>本机踢出房间玩家（主机直接执行；管理员客户端发送 !kick 指令由主机校验执行）。</summary>
        public static bool RequestKick(string targetName, int targetPid, out string msg)
        {
            msg = "";
            try
            {
                if (Gate.HostActive())
                {
                    bool ok = HostKick(targetName, targetPid);
                    msg = ok ? ("已踢出 " + targetName) : ("踢出失败: " + targetName);
                    return ok;
                }
                if (!IsLocalAdmin()) { msg = "仅主机或管理员可踢人"; return false; }
                SendRawChat("!kick " + targetName);
                msg = "已向主机发送踢出请求: " + targetName;
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("admin.kick", e); msg = "踢出失败"; return false; }
        }

        private static void SendRawChat(string text)
        {
            try
            {
                Translation.SendingChunk = true;
                Refl.Call(Managers.Voice, "SendChatPacket", Protocol.EChatType.NormalChat, text, 0);
            }
            finally { Translation.SendingChunk = false; }
        }

        private static bool HostStartGame()
        {
            try
            {
                var room = GameRoom.Instance;
                if (room == null) return false;
                var m = room.GetType().GetMethod("HandleStart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (m == null) return false;
                var ps = m.GetParameters();
                if (ps.Length == 0) m.Invoke(room, null);
                else m.Invoke(room, new object[] { room.Host != null ? (object)room.Host : null });
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("admin.hoststart", e); return false; }
        }

        private static bool HostKick(string targetName, int targetPid)
        {
            try
            {
                var room = GameRoom.Instance;
                if (room == null) return false;
                int pid = targetPid;
                if (pid <= 0)
                {
                    var target = room.Players.FirstOrDefault(p => p != null && string.Equals(p.Name, targetName, StringComparison.OrdinalIgnoreCase));
                    if (target == null || target.PublicInfo == null) return false;
                    pid = target.PublicInfo.PlayerId;
                }
                var player = room.Host;
                var m = room.GetType().GetMethod("KickPlayer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (m == null) return false;
                var ps = m.GetParameters();
                if (ps.Length == 2) m.Invoke(room, new object[] { player, pid });
                else if (ps.Length == 1) m.Invoke(room, new object[] { pid });
                else return false;
                return true;
            }
            catch (Exception e) { Plugin.LogOnce("admin.hostkick", e); return false; }
        }

        private static string NormalizeCommand(string text)
        {
            string t = (text ?? "").Trim();
            // 中文/英文感叹号都兼容
            if (t.StartsWith("！")) t = "!" + t.Substring(1);
            return t;
        }

        /// <summary>主机端处理聊天指令；返回 true 表示命令已处理（原消息不再广播，reply 作为提示广播）。</summary>
        public static bool TryProcessHostCommand(object session, string text, out string reply)
        {
            reply = "";
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return false;
                string t = NormalizeCommand(text);
                if (!t.StartsWith("!")) return false;
                var hs = session as HostPeerSession;
                var sender = hs != null ? hs.Player : null;
                string senderName = sender != null ? (sender.Name ?? "") : "";
                bool senderIsHost = false;
                try { senderIsHost = sender != null && GameRoom.Instance != null && GameRoom.Instance.Host == sender; } catch { }
                bool isAdmin = senderIsHost || IsAdminName(senderName);
                string lower = t.ToLowerInvariant();

                if (lower == "!help" || lower == "!帮助")
                {
                    reply = HelpText;
                    return true;
                }
                if (lower == "!admins")
                {
                    var admins = GetAdmins();
                    reply = "管理员(" + admins.Count + "): " + (admins.Count > 0 ? string.Join(" > ", admins.ToArray()) : "无");
                    if (reply.Length > 100) reply = reply.Substring(0, 100);
                    return true;
                }
                if (lower.StartsWith("!img"))
                {
                    if (!senderIsHost) { reply = "仅主机可设置图片发送开关"; return true; }
                    string arg = t.Substring(4).Trim().ToLowerInvariant();
                    var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                    if (cfg == null) return false;
                    if (arg == "on" || arg == "开" || arg == "1") { cfg.ChatImageEnabled = true; Plugin.Store.SaveConfig(); reply = "主机已开启图片发送功能"; return true; }
                    if (arg == "off" || arg == "关" || arg == "0") { cfg.ChatImageEnabled = false; Plugin.Store.SaveConfig(); reply = "主机已关闭图片发送功能"; return true; }
                    reply = "用法: !img on/off";
                    return true;
                }
                if (lower == "!start")
                {
                    if (!isAdmin) { reply = "你不是主机设置的管理员，无法执行该命令"; return true; }
                    bool ok = HostStartGame();
                    DebugLog.Add("ADMIN", "管理员 " + senderName + " 请求开始游戏 -> " + (ok ? "已执行" : "失败"));
                    reply = "管理员 " + senderName + " 已请求开始游戏";
                    return true;
                }
                if (lower.StartsWith("!kick"))
                {
                    if (!isAdmin) { reply = "你不是主机设置的管理员，无法执行该命令"; return true; }
                    string targetName = t.Substring(5).Trim();
                    if (targetName.Length == 0) { reply = "用法: !kick 玩家名"; return true; }
                    var room = GameRoom.Instance;
                    if (room == null) return false;
                    var target = room.Players.FirstOrDefault(p => p != null && string.Equals(p.Name, targetName, StringComparison.OrdinalIgnoreCase));
                    if (target == null) { reply = "找不到玩家: " + targetName; return true; }
                    int pid = target.PublicInfo != null ? target.PublicInfo.PlayerId : 0;
                    bool ok2 = HostKick(targetName, pid);
                    DebugLog.Add("ADMIN", "管理员 " + senderName + " 踢出 " + targetName + " (pid=" + pid + ") -> " + (ok2 ? "已执行" : "失败"));
                    reply = "管理员 " + senderName + " 已踢出 " + targetName;
                    return true;
                }
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogOnce("admin.cmd", e);
                return false;
            }
        }
    }
}
