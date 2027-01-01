using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DummyClient;
using HarmonyLib;
using Protocol;

using Server.Game;
using GamePlayer = Server.Game.Player;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 断线重连接管：
    /// 对局中掉线被转成 dummy（掉线玩家）的原角色，只要 SteamId 一致（且账号 id 匹配），
    /// 新会话进入时直接接管原角色并补发完整对局状态。
    /// </summary>
    internal static class ReconnectManager
    {
        /// <summary>兼容性自检与补丁挂接成功后才为 true；否则整个重连模块被屏蔽。</summary>
        public static volatile bool Enabled = false;
        public static readonly HashSet<int> PendingFadeIn = new HashSet<int>();
        private static float _lastLogAt;

        private static void Log(string msg)
        {
            float now = Time.realtimeSinceStartup;
            if (now - _lastLogAt < 0.05f) return;
            _lastLogAt = now;
            Plugin.Log?.LogInfo("[DT-TR] " + msg);
            DebugLog.Add("RECONNECT", msg);
        }

        // ───────────── 断线重连接管 ─────────────

        public static bool TryTakeover(GameRoom room, HostPeerSession session, C_ENTER_GAME pkt)
        {
            try
            {
                if (!Enabled) return false;
                if (room == null || session == null || pkt == null) return false;
                var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                if (cfg == null || !cfg.ReconnectTakeoverEnabled) return false;
                var st = room.State;
                if (st == EGameState.Lobby || st == EGameState.PickCharacter || st == EGameState.NoneState || st == EGameState.TotalResult) return false;
                if (session.Player != null && !session.Player.IsDummy) return false;
                if (session.SteamId == Steamworks.CSteamID.Nil) return false;

                // 找同 SteamId 的 dummy，即“明确掉线”的角色
                GamePlayer target = null;
                foreach (var p in room.Players)
                {
                    if (p == null || p.PublicInfo == null || p.Session == null) continue;
                    if (!p.IsDummy) continue;
                    if (p.Session.SteamId == session.SteamId) { target = p; break; }
                }
                if (target == null) return false;

                // id 一致性校验：C_ENTER_GAME.PlayerId 即该玩家 AccountID
                string acct = target.AccountID ?? "";
                if (!string.IsNullOrEmpty(acct) && !string.IsNullOrEmpty(pkt.PlayerId) && !string.Equals(acct, pkt.PlayerId, StringComparison.Ordinal))
                {
                    Log("重连校验失败：账号 id 不一致，忽略 takeover acct=" + acct + " pkt=" + pkt.PlayerId);
                    return false;
                }

                return DoTakeover(room, session, pkt, target);
            }
            catch (Exception e)
            {
                Plugin.LogOnce("reconnect.takeover", e);
                return false;
            }
        }

        private static bool DoTakeover(GameRoom room, HostPeerSession session, C_ENTER_GAME pkt, GamePlayer target)
        {
            // 清理原生占位集合（_pendingDisconnects / _linkDeadGracePeers）
            RemoveFromSteamSet(room, "_pendingDisconnects", session.SteamId);
            RemoveFromSteamSet(room, "_linkDeadGracePeers", session.SteamId);

            // 新会话接管原 GamePlayer
            var old = target.Session;
            try { if (old != null && old != session) old.Player = null; } catch { }
            target.DetachSession(session);
            session.Player = target;
            session.PlayerID = target.AccountID;
            try
            {
                var p2p = Managers.Network != null ? Managers.Network.P2P : null;
                if (p2p != null) p2p.Register(session.SteamId, session);
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.p2p", e); }

            // 确保有最新的 S_INIT_MAP
            try
            {
                AreaManager.Instance.CreateInitMapPacket();
                var map = AreaManager.Instance.InitMapPacket;
                if (map != null) session.Send(map);
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.map", e); }

            // 先发给重连者 S_ENTER_GAME（非旁观者），让客户端先创建 MyPlayer。
            // 0.2.6b 新增 S_PLAYER_ROSTER：若在 S_ENTER_GAME 之前调用 RevertDummy -> MarkRosterDirty 广播 roster，
            // 客户端 ApplyRoster 会在 MyPlayer 尚未创建时把本人也放进 _cache，随后 Spawn 时 _cache.Add 重复键抛异常，
            // 导致 MyPlayer/输入/UI 全部异常（无法按空格开平板、显示错乱）。因此必须先 Spawn 再 RevertDummy/广播。
            try
            {
                session.Send(new S_ENTER_GAME
                {
                    Success = true,
                    PublicInfo = target.PublicInfo,
                    Name = target.Name,
                    AccountId = target.AccountID,
                    Speed = 560f,
                    IsSpectator = false,
                    GameState = room.State
                });
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.enter", e); }

            // 补齐其他玩家信息 / 主机 / Ready / 记分板
            try
            {
                foreach (var other in room.Players)
                {
                    if (other == null || other == target || other.PublicInfo == null) continue;
                    session.Send(new S_ADD_PLAYER
                    {
                        PlayerId = other.PublicInfo.PlayerId,
                        Name = other.Name,
                        AccountId = other.AccountID,
                        CharacterId = other.PublicInfo.CharacterId
                    });
                    try { session.Send(new S_READY { PlayerId = other.PublicInfo.PlayerId, IsReady = other.Ready }); } catch { }
                }
                session.Send(new S_SET_HOST { HostId = room.Host != null && room.Host.PublicInfo != null ? room.Host.PublicInfo.PlayerId : 0 });
                try
                {
                    var sbField = typeof(GameRoom).GetField("_score_board_pkt", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    var sb = sbField != null ? sbField.GetValue(room) as Google.Protobuf.IMessage : null;
                    if (sb != null) session.Send(sb);
                }
                catch { }
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.roster", e); }

            // 客户端 MyPlayer 已存在：再恢复 IsDummy=false（广播 S_PLAYER_DUMMY_CHANGED(false)、MarkRosterDirty、TrialManager.OnPlayerRevived）
            try { if (target.IsDummy) target.RevertDummy(); } catch (Exception e) { Plugin.LogOnce("reconnect.revert", e); }

            // 重发原生私有/身体状态：颜色、速度、控制器、可攻击/可用道具/技能、CamNumber、冷却、黑方通知、
            // 共享角色 S_SPAWN、区域信息/追踪/侦探箭头/幽灵跟随等（0.2.6b 客户端依赖这些恢复显示和输入状态）
            try
            {
                bool resent = false;
                var body = typeof(GameRoom).GetMethod("SoloLabResendBodyState", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (body != null && body.GetParameters().Length == 2)
                {
                    body.Invoke(room, new object[] { session, target });
                    resent = true;
                }
                if (!resent)
                {
                    var owner = typeof(GamePlayer).GetMethod("SoloLabResendOwnerState", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (owner != null && owner.GetParameters().Length == 0) owner.Invoke(target, null);
                }
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.body", e); }

            // 复用原生的旁观者 bootstrap（当前地图/时间/任务/尸体/法庭/照片缓存等）
            try
            {
                var m = typeof(GameRoom).GetMethod("SendSpectatorBootstrap", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (m != null) m.Invoke(room, new object[] { target });
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.bootstrap", e); }

            // 触发客户端进入对局状态：先 S_CHANGE_GAME_STATE，客户端加载完回 C_COMPLETE_PACKET 后补发 S_FADE_IN
            int pid = target.PublicInfo.PlayerId;
            try
            {
                PendingFadeIn.Add(pid);
                session.Send(new S_CHANGE_GAME_STATE { State = room.State });
                room.PushAfter(25000, delegate
                {
                    try
                    {
                        if (PendingFadeIn.Remove(pid))
                        {
                            var cur = room.Players.FirstOrDefault(x => x != null && x.PublicInfo != null && x.PublicInfo.PlayerId == pid);
                            if (cur != null && cur.Session != null) cur.Session.Send(new S_FADE_IN());
                        }
                    }
                    catch { }
                });
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.state", e); }

            Log("断线重连接管成功：" + target.Name + " (pid=" + pid + " steam=" + session.SteamId + " state=" + room.State + ")");
            return true;
        }

        private static void RemoveFromSteamSet(GameRoom room, string fieldName, Steamworks.CSteamID steamId)
        {
            try
            {
                var f = typeof(GameRoom).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var set = f != null ? f.GetValue(room) : null;
                if (set == null) return;
                var m = set.GetType().GetMethod("Remove");
                if (m != null) m.Invoke(set, new object[] { steamId });
            }
            catch { }
        }

        // ───────────── 客户端加载完成后补发 S_FADE_IN ─────────────

        public static void OnCompletePacket(object session)
        {
            try
            {
                if (PendingFadeIn.Count == 0) return;
                var hs = session as HostPeerSession;
                var p = hs != null ? hs.Player : null;
                if (p == null || p.PublicInfo == null) return;
                int pid = p.PublicInfo.PlayerId;
                if (!PendingFadeIn.Remove(pid)) return;
                try { p.Session?.Send(new S_FADE_IN()); } catch { }
                Log("重连者加载完成，已发送 S_FADE_IN pid=" + pid);
            }
            catch (Exception e) { Plugin.LogOnce("reconnect.fadein", e); }
        }
    }

    /// <summary>断线重连兼容性自检：逐项验证重连逻辑用到的类型/字段/方法在当前离线游戏版本中是否仍然存在。</summary>
    internal static class ReconnectCompat
    {
        public static bool Check(out string reason)
        {
            reason = "";
            try
            {
                var gr = typeof(GameRoom);
                var enter = gr.GetMethod("HandleEnterPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(HostPeerSession), typeof(C_ENTER_GAME) }, null);
                if (enter == null) { reason = "缺少 GameRoom.HandleEnterPlayer"; return false; }
                bool hasBootstrap = false;
                foreach (var m in gr.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (m.Name == "SendSpectatorBootstrap" && m.GetParameters().Length == 1) { hasBootstrap = true; break; }
                if (!hasBootstrap) { reason = "缺少 GameRoom.SendSpectatorBootstrap"; return false; }
                if (gr.GetField("_pendingDisconnects", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null) { reason = "缺少 GameRoom._pendingDisconnects"; return false; }
                if (gr.GetField("_linkDeadGracePeers", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null) { reason = "缺少 GameRoom._linkDeadGracePeers"; return false; }
                if (!HasMethod(gr, "PushAfter", 2)) { reason = "缺少 GameRoom.PushAfter"; return false; }
                var pl = typeof(GameRoom).Assembly.GetType("Server.Game.Player") ?? typeof(Server.Game.Player);
                if (pl.GetProperty("IsDummy", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null) { reason = "缺少 Player.IsDummy"; return false; }
                if (pl.GetMethod("RevertDummy", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) == null) { reason = "缺少 Player.RevertDummy"; return false; }
                if (pl.GetMethod("DetachSession", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null) { reason = "缺少 Player.DetachSession"; return false; }
                if (pl.GetProperty("PublicInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null
                    || pl.GetProperty("Session", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null
                    || pl.GetProperty("AccountID", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null
                    || pl.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null)
                { reason = "缺少 Player 必要属性"; return false; }
                var hs = typeof(HostPeerSession);
                if (hs.GetProperty("Player", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null
                    || hs.GetProperty("PlayerID", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null
                    || hs.GetProperty("SteamId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) == null)
                { reason = "缺少 HostPeerSession 必要属性"; return false; }
                if (!HasMethod(hs, "Send", 1)) { reason = "缺少 HostPeerSession.Send"; return false; }
                if (typeof(S_ENTER_GAME).GetProperty("Success") == null || typeof(S_ENTER_GAME).GetProperty("GameState") == null || typeof(S_ENTER_GAME).GetProperty("PublicInfo") == null)
                { reason = "S_ENTER_GAME 字段不兼容"; return false; }
                if (typeof(S_ADD_PLAYER).GetProperty("PlayerId") == null || typeof(S_ADD_PLAYER).GetProperty("AccountId") == null || typeof(S_ADD_PLAYER).GetProperty("CharacterId") == null)
                { reason = "S_ADD_PLAYER 字段不兼容"; return false; }
                if (typeof(S_SET_HOST).GetProperty("HostId") == null) { reason = "S_SET_HOST 字段不兼容"; return false; }
                if (typeof(S_CHANGE_GAME_STATE).GetProperty("State") == null) { reason = "S_CHANGE_GAME_STATE 字段不兼容"; return false; }
                Type hph = null;
                foreach (var tt in typeof(GameRoom).Assembly.GetTypes())
                {
                    if (tt.Name == "HostPacketHandler") { hph = tt; break; }
                }
                if (hph == null || hph.GetMethod("Handle_C_COMPLETE_PACKET", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) == null)
                { reason = "缺少 HostPacketHandler.Handle_C_COMPLETE_PACKET"; return false; }
                var am = typeof(AreaManager);
                if (am.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) == null && am.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) == null)
                { reason = "缺少 AreaManager.Instance"; return false; }
                if (!HasMethod(am, "CreateInitMapPacket", 0)) { reason = "缺少 AreaManager.CreateInitMapPacket"; return false; }
                if (am.GetProperty("InitMapPacket", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) == null && am.GetField("InitMapPacket", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) == null)
                { reason = "缺少 AreaManager.InitMapPacket"; return false; }
                return true;
            }
            catch (Exception e) { reason = e.GetType().Name + " " + e.Message; return false; }
        }

        private static bool HasMethod(Type t, string name, int paramCount)
        {
            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (m.Name == name && m.GetParameters().Length == paramCount) return true;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class Patch_HandleEnterPlayer
    {
        private static MethodBase TargetMethod()
        {
            try { return typeof(GameRoom).GetMethod("HandleEnterPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(HostPeerSession), typeof(C_ENTER_GAME) }, null); }
            catch { return null; }
        }

        private static bool Prefix(GameRoom __instance, HostPeerSession session, C_ENTER_GAME pkt)
        {
            try
            {
                if (__instance == null || session == null || pkt == null) return true;
                if (!Gate.HostActive()) return true;
                if (ReconnectManager.TryTakeover(__instance, session, pkt)) return false;
            }
            catch (Exception e) { Plugin.LogOnce("patch.enter.prefix", e); }
            return true;
        }
    }

    [HarmonyPatch]
    internal static class Patch_CompletePacket
    {
        private static MethodBase TargetMethod()
        {
            try
            {
                var t = Type.GetType("Server.Game.HostPacketHandler, Assembly-CSharp") ?? Type.GetType("HostPacketHandler, Assembly-CSharp");
                if (t == null)
                {
                    foreach (var tt in typeof(GameRoom).Assembly.GetTypes())
                    {
                        if (tt.Name == "HostPacketHandler") { t = tt; break; }
                    }
                }
                if (t != null)
                    return t.GetMethod("Handle_C_COMPLETE_PACKET", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            }
            catch { }
            return null;
        }

        private static void Postfix(IPacketSink session, Packet packet)
        {
            try { ReconnectManager.OnCompletePacket(session); } catch { }
        }
    }
}
