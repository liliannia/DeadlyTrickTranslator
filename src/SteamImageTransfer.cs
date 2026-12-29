using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Server.Game;
using Steamworks;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// Steam P2P 图片传输（Legacy SteamNetworking，独立通道 42，开启 Steam 中继 AllowP2PPacketRelay）：
    /// 无需公网 IP/端口映射即可跨 NAT 传输图片；作为图片加载第一优先通道，失败再回退发送方局域网 HTTP 服务。
    /// </summary>
    internal static class SteamImageTransfer
    {
        private const int Channel = 42;
        private const int ChunkSize = 16384;
        private const int MsgSendReliable = 8; // k_nSteamNetworkingSend_Reliable
        private static readonly byte[] Magic = { (byte)'D', (byte)'T', (byte)'I', (byte)'1' };
        private static readonly byte[] CtrlMagic = { (byte)'D', (byte)'T', (byte)'I', (byte)'2' };
        private static readonly Dictionary<uint, List<string>> HashAddrs = new Dictionary<uint, List<string>>();
        private static readonly Dictionary<uint, int> HashPorts = new Dictionary<uint, int>();
        private static readonly List<string> HostAddrs = new List<string>();
        private static int HostPort;
        private static float _nextHostAnnounce;
        private static readonly Dictionary<string, byte[]> Store = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<uint, Dictionary<int, byte[]>> Incoming = new Dictionary<uint, Dictionary<int, byte[]>>();
        private static readonly Dictionary<uint, int> IncomingChunks = new Dictionary<uint, int>();
        private static readonly Dictionary<uint, int> IncomingTotal = new Dictionary<uint, int>();
        private struct OutPkt { public CSteamID To; public byte[] Data; public float CreatedAt; }
        private static readonly List<OutPkt> OutQueue = new List<OutPkt>();
        private static readonly HashSet<ulong> SessionActiveLogged = new HashSet<ulong>();
        private static readonly byte[] PingPkt = { (byte)'D', (byte)'T', (byte)'I', (byte)'P', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        private static float _nextAccept;
        private static float _nextStateLog;
        private static bool _relayStarted;

        public static void Init()
        {
            try
            {
                if (!_relayStarted) { SteamNetworking.AllowP2PPacketRelay(true); _relayStarted = true; }
            }
            catch { }
        }

        /// <summary>HTTP 回退候选 URL 顺序：主机公网/DDNS → 发送者公网/DDNS → 虚拟局域网/局域网。</summary>
        public static List<string> GetHttpCandidates(string hash8)
        {
            var list = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(hash8) || hash8.Length < 8) return list;
                string h = hash8.Substring(0, 8);
                if (HostAddrs != null && HostAddrs.Count > 0 && HostPort > 0)
                {
                    for (int i = 0; i < HostAddrs.Count; i++)
                    {
                        string a = HostAddrs[i];
                        if (string.IsNullOrWhiteSpace(a)) continue;
                        string u = "http://" + a + ":" + HostPort + "/img/" + h + ".jpg";
                        if (!list.Contains(u)) list.Add(u);
                    }
                }
                uint hid = Convert.ToUInt32(h, 16);
                List<string> saddr;
                if (HashAddrs.TryGetValue(hid, out saddr))
                {
                    int port = HashPorts.ContainsKey(hid) ? HashPorts[hid] : 18765;
                    for (int i = 0; i < saddr.Count; i++)
                    {
                        string a = saddr[i];
                        if (string.IsNullOrWhiteSpace(a)) continue;
                        string u = "http://" + a + ":" + port + "/img/" + h + ".jpg";
                        if (!list.Contains(u)) list.Add(u);
                    }
                }
            }
            catch { }
            return list;
        }

        private static EResult SendMessageToUser(CSteamID to, byte[] data, int len)
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                var ident = new SteamNetworkingIdentity();
                ident.Clear();
                ident.SetSteamID(to);
                p = Marshal.AllocHGlobal(len);
                Marshal.Copy(data, 0, p, len);
                return SteamNetworkingMessages.SendMessageToUser(ref ident, p, (uint)len, MsgSendReliable, Channel);
            }
            finally
            {
                if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
            }
        }

        public static bool TryGetImage(string hash8, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hash8)) return false;
            return Store.TryGetValue(hash8, out bytes) && bytes != null;
        }

        public static void SendImageToRoom(byte[] jpg, string hash8)
        {
            try
            {
                if (jpg == null || jpg.Length == 0 || string.IsNullOrEmpty(hash8)) return;
                Store[hash8] = jpg;
                CSteamID myId = CSteamID.Nil;
                try { myId = SteamUser.GetSteamID(); } catch { }
                var room = GameRoom.Instance;
                if (room == null || room.Players == null) return;
                uint msgId = Convert.ToUInt32(hash8, 16);
                int totalChunks = (jpg.Length + ChunkSize - 1) / ChunkSize;
                string addrList = string.Join(";", ImageOverlayManager.GetCandidateAddresses().ToArray());
                int imgPort = Plugin.Store != null ? Plugin.Store.Config.ChatImagePort : 18765;
                byte[] addrBytes = Encoding.UTF8.GetBytes(addrList ?? "");
                // 控制包 kind=1：hash + 端口 + 发送者候选地址（公网/DDNS、局域网、虚拟局域网）
                byte[] ctrl = new byte[4 + 1 + 4 + 2 + addrBytes.Length];
                Buffer.BlockCopy(CtrlMagic, 0, ctrl, 0, 4);
                ctrl[4] = 1;
                ctrl[5] = (byte)(msgId >> 24); ctrl[6] = (byte)(msgId >> 16); ctrl[7] = (byte)(msgId >> 8); ctrl[8] = (byte)msgId;
                ctrl[9] = (byte)(imgPort >> 8); ctrl[10] = (byte)imgPort;
                Buffer.BlockCopy(addrBytes, 0, ctrl, 11, addrBytes.Length);
                // 本地也记录一份，便于本机回退排查
                HashAddrs[msgId] = ImageOverlayManager.GetCandidateAddresses();
                HashPorts[msgId] = imgPort;
                int targets = 0;
                float now = Time.realtimeSinceStartup;
                foreach (var p in room.Players)
                {
                    if (p == null || p.Session == null) continue;
                    CSteamID sid;
                    try { sid = p.Session.SteamId; } catch { continue; }
                    if (sid == CSteamID.Nil || sid == myId) continue;
                    try { SteamNetworking.AcceptP2PSessionWithUser(sid); } catch { }
                    targets++;
                    OutQueue.Add(new OutPkt { To = sid, Data = ctrl, CreatedAt = now });
                    for (int i = 0; i < totalChunks; i++)
                    {
                        int off = i * ChunkSize;
                        int len = Math.Min(ChunkSize, jpg.Length - off);
                        byte[] pkt = new byte[16 + len];
                        Buffer.BlockCopy(Magic, 0, pkt, 0, 4);
                        pkt[4] = (byte)(msgId >> 24); pkt[5] = (byte)(msgId >> 16); pkt[6] = (byte)(msgId >> 8); pkt[7] = (byte)msgId;
                        pkt[8] = (byte)(totalChunks >> 8); pkt[9] = (byte)totalChunks;
                        pkt[10] = (byte)(i >> 8); pkt[11] = (byte)i;
                        pkt[12] = (byte)(jpg.Length >> 24); pkt[13] = (byte)(jpg.Length >> 16); pkt[14] = (byte)(jpg.Length >> 8); pkt[15] = (byte)jpg.Length;
                        Buffer.BlockCopy(jpg, off, pkt, 16, len);
                        OutQueue.Add(new OutPkt { To = sid, Data = pkt, CreatedAt = now });
                    }
                }
                DebugLog.Add("IMG", "Steam P2P 图片已入队：hash=" + hash8 + " 分块=" + totalChunks + " 大小=" + jpg.Length + " 目标=" + targets);
            }
            catch (Exception e) { Plugin.LogOnce("steamimg.send", e); }
        }

        public static void Tick()
        {
            try
            {
                var room = GameRoom.Instance;
                // 定期接受房间内玩家的 P2P 会话；有排队数据但会话未建立时每秒发一个小探测包触发握手
                if (room != null && room.Players != null && Time.realtimeSinceStartup >= _nextAccept)
                {
                    _nextAccept = Time.realtimeSinceStartup + 1f;
                    foreach (var p in room.Players)
                    {
                        if (p == null || p.Session == null) continue;
                        try
                        {
                            var sid = p.Session.SteamId;
                            if (sid == CSteamID.Nil) continue;
                            SteamNetworking.AcceptP2PSessionWithUser(sid);
                            try
                            {
                                var ident = new SteamNetworkingIdentity();
                                ident.Clear();
                                ident.SetSteamID(sid);
                                SteamNetworkingMessages.AcceptSessionWithUser(ref ident);
                            }
                            catch { }
                            bool pending = false;
                            if (OutQueue.Count > 0)
                            {
                                // 只检查队列头即可：同一玩家的数据通常连续成块
                                foreach (var q in OutQueue) { if (q.To == sid) { pending = true; break; } }
                            }
                            if (pending)
                            {
                                P2PSessionState_t ps;
                                bool active = false;
                                try { if (SteamNetworking.GetP2PSessionState(sid, out ps)) active = ps.m_bConnectionActive != 0; } catch { }
                                if (!active)
                                {
                                    try { SteamNetworking.SendP2PPacket(sid, PingPkt, 16u, EP2PSend.k_EP2PSendReliable, Channel); } catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }
                // 主机定期广播自己的图片 HTTP 地址（公网/DDNS / 局域网 / 虚拟局域网），作为回退第一优先
                if (room != null && room.Players != null && Time.realtimeSinceStartup >= _nextHostAnnounce && Gate.HostActive())
                {
                    _nextHostAnnounce = Time.realtimeSinceStartup + 5f;
                    try
                    {
                        var cfg = Plugin.Store != null ? Plugin.Store.Config : null;
                        if (cfg != null && cfg.ChatImageEnabled)
                        {
                            ImageOverlayManager.EnsureHostRelayPublic();
                            var addrs = ImageOverlayManager.GetCandidateAddresses();
                            HostAddrs.Clear(); HostAddrs.AddRange(addrs);
                            HostPort = cfg.ChatImagePort;
                            string addrList = string.Join(";", addrs.ToArray());
                            byte[] ab = Encoding.UTF8.GetBytes(addrList ?? "");
                            byte[] ctrl = new byte[4 + 1 + 2 + ab.Length];
                            Buffer.BlockCopy(CtrlMagic, 0, ctrl, 0, 4);
                            ctrl[4] = 2;
                            ctrl[5] = (byte)(HostPort >> 8); ctrl[6] = (byte)HostPort;
                            Buffer.BlockCopy(ab, 0, ctrl, 7, ab.Length);
                            CSteamID myId = CSteamID.Nil; try { myId = SteamUser.GetSteamID(); } catch { }
                            foreach (var p in room.Players)
                            {
                                if (p == null || p.Session == null) continue;
                                CSteamID sid; try { sid = p.Session.SteamId; } catch { continue; }
                                if (sid == CSteamID.Nil || sid == myId) continue;
                                OutQueue.Add(new OutPkt { To = sid, Data = ctrl, CreatedAt = Time.realtimeSinceStartup });
                            }
                        }
                    }
                    catch { }
                }
                // 发送队列：只有会话 active 才发送；发送失败保留在队首重试；每帧最多 4 包
                // 发送队列：优先走 SteamNetworkingMessages（自动 NAT 穿透/Steam 中继）；
                // 若旧版 legacy P2P 会话恰好 active，也同步发一份兼容旧版接收端。
                int sent = 0;
                float nowSend = Time.realtimeSinceStartup;
                var blockedPeers = new HashSet<ulong>();
                for (int qi = 0; qi < OutQueue.Count && sent < 6; )
                {
                    var pkt = OutQueue[qi];
                    if (nowSend - pkt.CreatedAt > 30f) { OutQueue.RemoveAt(qi); continue; }
                    if (blockedPeers.Contains(pkt.To.m_SteamID)) { qi++; continue; }
                    EResult ret = EResult.k_EResultFail;
                    try { ret = SendMessageToUser(pkt.To, pkt.Data, pkt.Data.Length); }
                    catch (Exception se) { Plugin.LogOnce("steamimg.msg_send", se); ret = EResult.k_EResultFail; }
                    if (ret != EResult.k_EResultOK)
                    {
                        blockedPeers.Add(pkt.To.m_SteamID);
                        if (nowSend >= _nextStateLog)
                        {
                            _nextStateLog = nowSend + 5f;
                            DebugLog.Add("IMG", "SteamNetworkingMessages 发送失败，保留重试：目标=" + pkt.To.m_SteamID + " result=" + ret + " len=" + pkt.Data.Length + " 队列=" + OutQueue.Count);
                        }
                        qi++;
                        continue;
                    }
                    if (SessionActiveLogged.Add(pkt.To.m_SteamID))
                        DebugLog.Add("IMG", "SteamNetworkingMessages 发送已开始：目标=" + pkt.To.m_SteamID + " 首包=" + pkt.Data.Length + "B");
                    // 兼容旧版：legacy 会话 active 时也发送
                    try
                    {
                        P2PSessionState_t ls;
                        if (SteamNetworking.GetP2PSessionState(pkt.To, out ls) && ls.m_bConnectionActive != 0)
                            SteamNetworking.SendP2PPacket(pkt.To, pkt.Data, (uint)pkt.Data.Length, EP2PSend.k_EP2PSendReliable, Channel);
                    }
                    catch { }
                    OutQueue.RemoveAt(qi);
                    sent++;
                }
                // 接收：SteamNetworkingMessages（主通道，含 Steam 中继）
                try
                {
                    var msgPtrs = new IntPtr[64];
                    int got;
                    while ((got = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, msgPtrs, msgPtrs.Length)) > 0)
                    {
                        for (int mi = 0; mi < got; mi++)
                        {
                            IntPtr mp = msgPtrs[mi];
                            if (mp == IntPtr.Zero) continue;
                            try
                            {
                                var msg = SteamNetworkingMessage_t.FromIntPtr(mp);
                                int len = msg.m_cbSize;
                                if (len >= 16 && len <= 20000 && msg.m_pData != IntPtr.Zero)
                                {
                                    byte[] mbuf = new byte[len];
                                    Marshal.Copy(msg.m_pData, mbuf, 0, len);
                                    CSteamID r = CSteamID.Nil;
                                    try { r = msg.m_identityPeer.GetSteamID(); } catch { }
                                    ProcessPacket(mbuf, len, r);
                                }
                            }
                            catch { }
                            finally
                            {
                                try { SteamNetworkingMessage_t.FromIntPtr(mp).Release(); } catch { }
                            }
                        }
                    }
                }
                catch (Exception me) { Plugin.LogOnce("steamimg.msg_recv", me); }

                // 接收：兼容旧版 legacy P2P
                uint size;
                while (SteamNetworking.IsP2PPacketAvailable(out size, Channel))
                {
                    byte[] buf = new byte[Math.Max(32u, size)];
                    uint read;
                    CSteamID remote;
                    if (!SteamNetworking.ReadP2PPacket(buf, (uint)buf.Length, out read, out remote, Channel)) break;
                    ProcessPacket(buf, (int)read, remote);
                }
            }
            catch (Exception e) { Plugin.LogOnce("steamimg.tick", e); }
        }

        private static void ProcessPacket(byte[] buf, int read, CSteamID remote)
        {
            if (buf == null || read < 16 || read > buf.Length) return;
            // 控制包 DTI2
            if (buf[0] == CtrlMagic[0] && buf[1] == CtrlMagic[1] && buf[2] == CtrlMagic[2] && buf[3] == CtrlMagic[3])
            {
                try
                {
                    int kind = buf[4];
                    if (kind == 1 && read >= 11)
                    {
                        uint hid = ((uint)buf[5] << 24) | ((uint)buf[6] << 16) | ((uint)buf[7] << 8) | buf[8];
                        int hp = (buf[9] << 8) | buf[10];
                        string s = Encoding.UTF8.GetString(buf, 11, (int)read - 11);
                        var l = new List<string>();
                        foreach (var a in s.Split(';')) if (!string.IsNullOrWhiteSpace(a)) l.Add(a.Trim());
                        HashAddrs[hid] = l;
                        HashPorts[hid] = hp > 0 ? hp : 18765;
                        DebugLog.Add("IMG", "收到发送者图片地址: hash=" + hid.ToString("x8") + " 地址=" + string.Join(",", l.ToArray()));
                    }
                    else if (kind == 2 && read >= 7)
                    {
                        int hp = (buf[5] << 8) | buf[6];
                        string s = Encoding.UTF8.GetString(buf, 7, (int)read - 7);
                        var l = new List<string>();
                        foreach (var a in s.Split(';')) if (!string.IsNullOrWhiteSpace(a)) l.Add(a.Trim());
                        HostAddrs.Clear(); HostAddrs.AddRange(l);
                        HostPort = hp > 0 ? hp : 18765;
                        DebugLog.Add("IMG", "收到主机图片地址: 地址=" + string.Join(",", l.ToArray()) + " 端口=" + HostPort);
                    }
                }
                catch { }
                return;
            }
            if (buf[0] != Magic[0] || buf[1] != Magic[1] || buf[2] != Magic[2] || buf[3] != Magic[3]) return;
            uint msgId = ((uint)buf[4] << 24) | ((uint)buf[5] << 16) | ((uint)buf[6] << 8) | buf[7];
            int totalChunks = (buf[8] << 8) | buf[9];
            int idx = (buf[10] << 8) | buf[11];
            int totalLen = (buf[12] << 24) | (buf[13] << 16) | (buf[14] << 8) | buf[15];
            if (totalChunks <= 0 || totalChunks > 4096 || idx < 0 || idx >= totalChunks || totalLen <= 0 || totalLen > 4 * 1024 * 1024) return;
            int dataLen = read - 16;
            if (dataLen <= 0) return;
            Dictionary<int, byte[]> chunks;
            if (!Incoming.TryGetValue(msgId, out chunks))
            {
                chunks = new Dictionary<int, byte[]>();
                Incoming[msgId] = chunks;
                DebugLog.Add("IMG", "Steam 收到图片分块：hash=" + msgId.ToString("x8") + " 总块=" + totalChunks + " 大小=" + totalLen + " 来自=" + remote.m_SteamID);
            }
            if (!chunks.ContainsKey(idx))
            {
                byte[] part = new byte[dataLen];
                Buffer.BlockCopy(buf, 16, part, 0, dataLen);
                chunks[idx] = part;
            }
            IncomingChunks[msgId] = totalChunks;
            IncomingTotal[msgId] = totalLen;
            if (chunks.Count >= totalChunks)
            {
                byte[] full = new byte[totalLen];
                int pos = 0;
                bool ok = true;
                for (int ci = 0; ci < totalChunks; ci++)
                {
                    byte[] part;
                    if (!chunks.TryGetValue(ci, out part)) { ok = false; break; }
                    if (pos + part.Length > full.Length) { ok = false; break; }
                    Buffer.BlockCopy(part, 0, full, pos, part.Length);
                    pos += part.Length;
                }
                Incoming.Remove(msgId);
                if (ok && pos == totalLen)
                {
                    string hash8 = msgId.ToString("x8");
                    Store[hash8] = full;
                    DebugLog.Add("IMG", "Steam P2P 图片接收完成：" + hash8 + " " + full.Length + "B");
                    ImageOverlayManager.OnSteamImageReady(hash8, full);
                }
            }
        }
    }
}
