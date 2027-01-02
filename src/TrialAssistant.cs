using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Protocol;
using Server.Game;
using UnityEngine;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 法庭辩论阶段 AI 助手：
    /// - 辩论阶段（Discuss）一键汇总所有玩家发言，先给结论（建议投谁 + 置信评分），再给分析；
    /// - 托管开关打开后，在投票阶段（VotePhase）若本地玩家有投票权，结合其他玩家已有带票（防分票）与 AI 结论加权自动投票；
    /// - AI 置信度很高且不会造成平票时，允许不跟随其他玩家而投 AI 推荐对象。
    /// </summary>
    internal static class TrialAssistant
    {
        private sealed class Line
        {
            public string Name;
            public string Text;
            public bool Dead;
        }

        private static readonly List<Line> Messages = new List<Line>();
        private static bool _wasTrial;
        private static ETrialState? _lastState;
        private static bool _analyzing;
        private static bool _showWindow;
        private static string _rawResult = "";
        private static string _conclusion = "";
        private static string _analysis = "";
        private static int _confidence;
        private static string _aiTargetName = "";
        private static int _aiTargetId = -1;
        private static string _discussionTargetName = "";
        private static int _discussionTargetId = -1;
        private static int _discussionSupport;
        private static Vector2 _scroll;
        private static Rect _window = new Rect(60f, 120f, 600f, 520f);
        private static int _requestSeq;
        private static float _lastStartAt;

        private static bool _autoStartedForVote;
        private static bool _autoVoted;
        private static float _votePhaseStartAt;
        private static GUIStyle _titleStyle;
        private static GUIStyle _sectionStyle;
        private static GUIStyle _bodyStyle;

        public static bool IsDiscuss()
        {
            try
            {
                if (Managers.Game == null || Managers.Game.State != EGameState.Trial) return false;
                var st = GetTrialState();
                return st.HasValue && st.Value == ETrialState.Discuss;
            }
            catch { return false; }
        }

        private static bool IsVotePhase()
        {
            try
            {
                if (Managers.Game == null || Managers.Game.State != EGameState.Trial) return false;
                var st = GetTrialState();
                return st.HasValue && st.Value == ETrialState.VotePhase;
            }
            catch { return false; }
        }

        private static UI_TrialEvent GetTrialUI()
        {
            try
            {
                var scene = Managers.UI != null ? Managers.UI.SceneUI as UI_GameScene : null;
                return scene != null ? scene.TrialUI : null;
            }
            catch { return null; }
        }

        private static ETrialState? GetTrialState()
        {
            try
            {
                var t = GetTrialUI();
                return t != null ? (ETrialState?)t.State : null;
            }
            catch { return null; }
        }

        public static void OnChat(int pid, string name, string message, bool isDead)
        {
            try
            {
                if (Managers.Game == null || Managers.Game.State != EGameState.Trial) return;
                if (string.IsNullOrWhiteSpace(message)) return;
                string n = string.IsNullOrWhiteSpace(name) ? ("P" + pid) : name.Trim();
                string m = message.Trim();
                if (m.Length > 1000) m = m.Substring(0, 1000);
                Messages.Add(new Line { Name = n, Text = m, Dead = isDead });
                if (Messages.Count > 240) Messages.RemoveRange(0, Messages.Count - 240);
            }
            catch { }
        }

        public static void Tick()
        {
            try
            {
                bool inTrial = Managers.Game != null && Managers.Game.State == EGameState.Trial;
                if (!inTrial)
                {
                    if (_wasTrial) ClearAll();
                    _wasTrial = false;
                    _lastState = null;
                    return;
                }
                var st = GetTrialState();
                if (st.HasValue)
                {
                    if (st.Value == ETrialState.Discuss && _lastState != ETrialState.Discuss)
                    {
                        // 新一轮辩论
                        Messages.Clear();
                        ResetAnalysis();
                        _showWindow = false;
                        _autoStartedForVote = false;
                        _autoVoted = false;
                    }
                    if (st.Value == ETrialState.VotePhase && _lastState != ETrialState.VotePhase)
                    {
                        _votePhaseStartAt = Time.realtimeSinceStartup;
                        _autoVoted = false;
                        _autoStartedForVote = false;
                        var cfg = Translation.Cfg;
                        if (cfg != null && cfg.TrialAutoVote && _aiTargetId <= 0 && _discussionTargetId <= 0 && _analysis.Length == 0 && !_analyzing && Messages.Count > 0)
                        {
                            _autoStartedForVote = true;
                            StartAnalysis();
                        }
                    }
                    if (st.Value == ETrialState.VotePhase)
                    {
                        TryAutoVote();
                    }
                    _lastState = st;
                }
                _wasTrial = true;
            }
            catch { }
        }

        private static void ClearAll()
        {
            Messages.Clear();
            ResetAnalysis();
            _showWindow = false;
            _autoStartedForVote = false;
            _autoVoted = false;
        }

        private static void ResetAnalysis()
        {
            _rawResult = "";
            _conclusion = "";
            _analysis = "";
            _confidence = 0;
            _aiTargetName = "";
            _aiTargetId = -1;
            _discussionTargetName = "";
            _discussionTargetId = -1;
            _discussionSupport = 0;
            _analyzing = false;
            _requestSeq++;
        }

        public static void Draw()
        {
            try
            {
                if (!IsDiscuss()) return;
                EnsureStyles();
                bool zh = Translation.UiIsChinese();

                string btn = _analyzing ? (zh ? "AI 分析中..." : "AI analyzing...") : (zh ? "AI 汇总分析 / 投票建议" : "AI Debate Analysis");
                if (GUI.Button(new Rect(18f, 84f, 240f, 42f), btn) && !_analyzing)
                {
                    StartAnalysis();
                }
                if (!_showWindow) return;

                _window = GUI.Window(0x44544131, _window, id =>
                {
                    GUILayout.BeginVertical();
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(zh ? "法庭辩论 AI 分析（仅供参考）" : "Trial Debate AI Analysis (reference only)", _titleStyle, GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("×", GUILayout.Width(28f))) _showWindow = false;
                    GUILayout.EndHorizontal();

                    if (_analyzing)
                    {
                        GUILayout.Label(zh ? "AI 正在分析辩论发言，请稍候..." : "Analyzing debate messages...", _bodyStyle, GUILayout.ExpandWidth(true));
                    }
                    else
                    {
                        // 先展示结论 + 置信评分
                        if (!string.IsNullOrWhiteSpace(_conclusion))
                        {
                            GUILayout.BeginVertical(GUI.skin.box);
                            GUILayout.Label(zh ? "【结论】" : "[Conclusion]", _sectionStyle, GUILayout.ExpandWidth(true));
                            GUILayout.Label(_conclusion, _bodyStyle, GUILayout.ExpandWidth(true));
                            if (_confidence > 0)
                            {
                                GUILayout.Space(2f);
                                GUILayout.Label((zh ? "置信度：" : "Confidence: ") + _confidence + " / 100", _bodyStyle, GUILayout.ExpandWidth(true));
                                Rect bar = GUILayoutUtility.GetRect(10f, 12f, GUILayout.ExpandWidth(true));
                                GUI.Box(bar, GUIContent.none);
                                Color old = GUI.color;
                                GUI.color = _confidence >= 85 ? new Color(0.25f, 0.85f, 0.35f) : (_confidence >= 60 ? new Color(0.95f, 0.75f, 0.2f) : new Color(0.85f, 0.35f, 0.3f));
                                GUI.Box(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(_confidence / 100f), bar.height), GUIContent.none);
                                GUI.color = old;
                            }
                            GUILayout.EndVertical();
                            GUILayout.Space(4f);
                        }
                        // 再展示分析
                        GUILayout.Label(zh ? "【分析】" : "[Analysis]", _sectionStyle, GUILayout.ExpandWidth(true));
                        _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
                        GUILayout.Label(string.IsNullOrWhiteSpace(_analysis) ? _rawResult : _analysis, _bodyStyle, GUILayout.ExpandWidth(true));
                        GUILayout.EndScrollView();
                    }
                    GUILayout.EndVertical();
                    GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
                }, zh ? "AI 辩论分析" : "AI Debate Analysis");
                _window.x = Mathf.Clamp(_window.x, 0f, Mathf.Max(0f, Screen.width - 160f));
                _window.y = Mathf.Clamp(_window.y, 0f, Mathf.Max(0f, Screen.height - 80f));
            }
            catch { }
        }

        private static void EnsureStyles()
        {
            try
            {
                if (_titleStyle == null)
                {
                    _titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, wordWrap = true, richText = true };
                }
                if (_sectionStyle == null)
                {
                    _sectionStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, wordWrap = true, richText = true };
                }
                if (_bodyStyle == null)
                {
                    _bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = true };
                }
            }
            catch { }
        }

        private static string BuildTranscript()
        {
            var sb = new StringBuilder();
            int start = 0;
            int total = 0;
            for (int i = Messages.Count - 1; i >= 0; i--)
            {
                int len = Messages[i].Name.Length + Messages[i].Text.Length + 8;
                if (total + len > 12000) { start = i + 1; break; }
                total += len;
                start = i;
            }
            for (int i = start; i < Messages.Count; i++)
            {
                var l = Messages[i];
                sb.Append(l.Dead ? "[死者] " : "").Append(l.Name).Append(": ").AppendLine(l.Text);
            }
            return sb.ToString();
        }

        private static List<int> GetAliveIds(UI_TrialEvent t)
        {
            var ids = new List<int>();
            try
            {
                if (t != null)
                {
                    foreach (int pid in t.AliveParticipantIds)
                        if (!ids.Contains(pid)) ids.Add(pid);
                }
            }
            catch { }
            return ids;
        }

        private static string GetPlayerName(int pid)
        {
            try
            {
                var p = Managers.Player != null ? Managers.Player.GetPlayerCache(pid) : null;
                if (p != null && !string.IsNullOrWhiteSpace(p.DisplayName)) return p.DisplayName;
            }
            catch { }
            return "P" + pid;
        }

        private static string BuildParticipants(out string nameMap)
        {
            var names = new List<string>();
            var map = new StringBuilder();
            try
            {
                var t = GetTrialUI();
                foreach (int pid in GetAliveIds(t))
                {
                    string nm = GetPlayerName(pid);
                    names.Add(nm);
                    if (map.Length > 0) map.Append("; ");
                    map.Append(nm).Append("=").Append(pid);
                }
                if (names.Count == 0)
                {
                    foreach (var l in Messages)
                        if (!names.Contains(l.Name)) names.Add(l.Name);
                }
            }
            catch { }
            nameMap = map.ToString();
            return string.Join(", ", names.ToArray());
        }

        private static void StartAnalysis()
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                if (_analyzing || now - _lastStartAt < 1f) return;
                _lastStartAt = now;
                _showWindow = true;
                bool zh = Translation.UiIsChinese();
                if (Messages.Count == 0)
                {
                    _conclusion = "";
                    _analysis = zh ? "当前辩论阶段还没有记录到玩家发言，请等待玩家讨论后再试。" : "No player messages recorded in this discussion phase yet.";
                    _confidence = 0;
                    return;
                }
                string transcript = BuildTranscript();
                if (string.IsNullOrWhiteSpace(transcript))
                {
                    _analysis = zh ? "当前没有可用发言记录。" : "No usable messages.";
                    return;
                }
                string participantMap;
                string participants = BuildParticipants(out participantMap);
                string myName = "";
                try { if (Managers.Player != null && Managers.Player.MyPlayer != null) myName = Managers.Player.MyPlayer.DisplayName ?? ""; } catch { }
                string langName = zh ? "Simplified Chinese（简体中文）" : "English";
                string sys = "You are an objective debate analyst and voting advisor for the trial/discussion phase of the social deduction game Deadly Trick. "
                    + "You receive alive trial participants and a chronological chat transcript (some messages may be machine-translated; infer intended meaning carefully). "
                    + "Do not invent facts not supported by the transcript. Identify each player's claims/alibi/defense/accusations, contradictions, evasions, credibility, and who to vote for. "
                    + "Output ONLY in " + langName + " with this exact structure:\n"
                    + "【结论】\n建议投票给：<一个存活玩家名>\n置信度：<0-100整数>/100\n"
                    + "【分析】\n1. 发言摘要（逐玩家）\n2. 关键矛盾与疑点\n3. 可信度排序\n4. 辩论共识（玩家在讨论中明确提议投票/归票给谁、有哪些人支持或反对；只依据聊天文本，不读取投票结果）\n5. 建议投票理由（结合辩论共识与AI推理，说明为何选该玩家及证据不足之处）\n6. 风险提示（仅供AI建议）\n"
                    + "At the very end output one machine-readable line exactly like: [[VOTE]]{\"name\":\"<AI建议玩家名>\",\"confidence\":<0-100整数>,\"discussionTarget\":\"<聊天中大家倾向投出的玩家名或空>\",\"discussionSupport\":<0-100整数>}[[/VOTE]]\n"
                    + "The names must exactly match alive participant names. Be concise (under 800 words).";
                string glossary = Glossary.PromptBlock();
                if (!string.IsNullOrEmpty(glossary)) sys += "\n\nGame glossary:\n" + glossary;
                string user = "Alive participants: " + (string.IsNullOrEmpty(participants) ? "(unknown)" : participants)
                    + "\nParticipant name to id map (internal): " + participantMap
                    + "\nMy player name: " + (string.IsNullOrEmpty(myName) ? "(unknown)" : myName)
                    + "\nDiscussion transcript (chronological):\n" + transcript;
                int seq = ++_requestSeq;
                _analyzing = true;
                _showWindow = true;
                _rawResult = "";
                _conclusion = "";
                _analysis = "";
                _confidence = 0;
                _aiTargetName = "";
                _aiTargetId = -1;
                _discussionTargetName = "";
                _discussionTargetId = -1;
                _discussionSupport = 0;
                Translation.AnalyzeTrialDebateAsync(sys, user, res =>
                {
                    try
                    {
                        if (seq != _requestSeq) return;
                        _analyzing = false;
                        if (string.IsNullOrWhiteSpace(res))
                        {
                            _analysis = zh
                                ? "分析失败：未取得 LLM 返回。请检查 F9 的 LLM 端点/Key/模型配置或本地 llama 模型是否可用。"
                                : "Analysis failed: no LLM response. Check F9 LLM endpoint/key/model or local llama model.";
                            return;
                        }
                        ParseResult(res, zh);
                        _showWindow = true;
                    }
                    catch { _analyzing = false; }
                });
            }
            catch (Exception e)
            {
                _analyzing = false;
                _analysis = "分析启动失败: " + e.Message;
            }
        }

        private static void ParseResult(string res, bool zh)
        {
            try
            {
                _rawResult = (res ?? "").Trim();
                string body = _rawResult;
                // 解析隐藏机器标记
                var vm = Regex.Match(body, @"\[\[VOTE\]\]([\s\S]*?)\[\[/VOTE\]\]");
                if (vm.Success)
                {
                    body = Regex.Replace(body, @"\[\[VOTE\]\][\s\S]*?\[\[/VOTE\]\]", "").Trim();
                    try
                    {
                        var jo = JObject.Parse(vm.Groups[1].Value.Trim());
                        if (jo["name"] != null) _aiTargetName = jo["name"].ToString().Trim();
                        if (jo["confidence"] != null)
                        {
                            int c;
                            int.TryParse(jo["confidence"].ToString(), out c);
                            _confidence = Mathf.Clamp(c, 0, 100);
                        }
                        if (jo["discussionTarget"] != null) _discussionTargetName = jo["discussionTarget"].ToString().Trim();
                        if (jo["discussionSupport"] != null)
                        {
                            int v;
                            int.TryParse(jo["discussionSupport"].ToString(), out v);
                            _discussionSupport = Mathf.Clamp(v, 0, 100);
                        }
                    }
                    catch { }
                }
                // 解析【结论】/【分析】
                string conclusionBlock = "";
                string analysisBlock = body;
                var cm = Regex.Match(body, @"(?:【结论】|\[Conclusion\])([\s\S]*?)(?=(?:【分析】|\[Analysis\]))");
                if (cm.Success)
                {
                    conclusionBlock = cm.Groups[1].Value.Trim();
                    var am = Regex.Match(body, @"(?:【分析】|\[Analysis\])([\s\S]*)$");
                    if (am.Success) analysisBlock = am.Groups[1].Value.Trim();
                }
                else
                {
                    // 兼容模型未按格式输出：首行作为结论
                    var lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length > 0)
                    {
                        conclusionBlock = lines[0].Trim();
                        analysisBlock = body.Substring(Math.Min(body.Length, lines[0].Length)).Trim();
                    }
                }
                // 从结论中提取建议目标/置信度（若 JSON 没给出）
                if (string.IsNullOrEmpty(_aiTargetName))
                {
                    var nm = Regex.Match(conclusionBlock, @"(?:建议投票给|投给|vote\s*for|recommend(?:ed)?\s*to\s*vote\s*for|建议投票对象)\s*[:：]?\s*([^\r\n（(]+)");
                    if (nm.Success) _aiTargetName = nm.Groups[1].Value.Trim().Trim('。', '.', ' ', '　');
                }
                if (_confidence <= 0)
                {
                    var cf = Regex.Match(conclusionBlock, @"(?:置信度|confidence)\s*[:：]?\s*(\d{1,3})", RegexOptions.IgnoreCase);
                    if (cf.Success) { int c; int.TryParse(cf.Groups[1].Value, out c); _confidence = Mathf.Clamp(c, 0, 100); }
                }
                // 若结论块缺少建议对象，尝试从全文找
                if (string.IsNullOrEmpty(_aiTargetName))
                {
                    var nm2 = Regex.Match(body, @"(?:建议投票给|建议投给|vote\s*for)\s*[:：]?\s*([^\r\n（(]+)", RegexOptions.IgnoreCase);
                    if (nm2.Success) _aiTargetName = nm2.Groups[1].Value.Trim().Trim('。', '.', ' ', '　');
                }
                // 映射到存活玩家 id
                _aiTargetId = ResolvePlayerId(_aiTargetName);
                _discussionTargetId = ResolvePlayerId(_discussionTargetName);
                // 清理结论中的重复空行，组装美观显示
                conclusionBlock = Regex.Replace(conclusionBlock, @"\n{2,}", "\n").Trim();
                if (string.IsNullOrWhiteSpace(conclusionBlock))
                {
                    conclusionBlock = string.IsNullOrEmpty(_aiTargetName)
                        ? (zh ? "未解析到明确结论，请查看下方分析。" : "No clear conclusion parsed; see analysis.")
                        : (zh ? "建议投票给：" + _aiTargetName : "Recommended vote: " + _aiTargetName);
                    if (_confidence > 0) conclusionBlock += "\n" + (zh ? "置信度：" : "Confidence: ") + _confidence + "/100";
                }
                else if (_confidence > 0 && conclusionBlock.IndexOf("置信度", StringComparison.Ordinal) < 0 && conclusionBlock.IndexOf("confidence", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    conclusionBlock += "\n" + (zh ? "置信度：" : "Confidence: ") + _confidence + "/100";
                }
                _conclusion = conclusionBlock;
                _analysis = string.IsNullOrWhiteSpace(analysisBlock) ? body : analysisBlock;
                // 如果结论里没有显式目标但 parsed json 有，补全显示
                if (!string.IsNullOrEmpty(_aiTargetName) && _conclusion.IndexOf(_aiTargetName, StringComparison.Ordinal) < 0)
                    _conclusion = (zh ? "建议投票给：" : "Recommended vote: ") + _aiTargetName + "\n" + _conclusion;
                DebugLog.Add("TRANS", "TrialAssistant 分析完成：AI推荐=" + _aiTargetName + " id=" + _aiTargetId + " 置信度=" + _confidence
                    + "；讨论共识目标=" + _discussionTargetName + " id=" + _discussionTargetId + " 支持度=" + _discussionSupport);
            }
            catch { _analysis = _rawResult; }
        }

        private static int ResolvePlayerId(string name)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name)) return -1;
                string target = name.Trim().Trim('。', '.', ' ', '　', '「', '」', '『', '』');
                var t = GetTrialUI();
                var ids = GetAliveIds(t);
                foreach (int id in ids)
                {
                    string nm = GetPlayerName(id);
                    if (string.Equals(nm, target, StringComparison.OrdinalIgnoreCase)) return id;
                }
                foreach (int id in ids)
                {
                    string nm = GetPlayerName(id);
                    if (!string.IsNullOrEmpty(nm) && (target.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)) return id;
                }
            }
            catch { }
            return -1;
        }

        private static bool CanLocalVote(UI_TrialEvent t)
        {
            try
            {
                if (t == null) return false;
                var m = typeof(UI_TrialEvent).GetMethod("CanLocalPlayerVote", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (m == null) return false;
                object r = m.Invoke(t, null);
                return r is bool && (bool)r;
            }
            catch { return false; }
        }

        private static void TryAutoVote()
        {
            try
            {
                var cfg = Translation.Cfg;
                if (cfg == null || !cfg.TrialAutoVote) return;
                if (_autoVoted || _analyzing) return;
                var t = GetTrialUI();
                if (t == null || !IsVotePhase()) return;
                if (!CanLocalVote(t)) return;
                // 如果已手动投票则不再自动操作
                var hasVotedF = typeof(UI_TrialEvent).GetField("_hasVoted", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (hasVotedF != null && hasVotedF.GetValue(t) is bool && (bool)hasVotedF.GetValue(t)) return;

                float elapsed = Time.realtimeSinceStartup - _votePhaseStartAt;
                bool analyzed = _aiTargetId > 0 || _discussionTargetId > 0 || !string.IsNullOrEmpty(_analysis);
                if (!analyzed)
                {
                    // 辩论阶段没有提前分析：在投票阶段自动触发分析；分析完成前不投票
                    if (!_autoStartedForVote && Messages.Count > 0)
                    {
                        _autoStartedForVote = true;
                        StartAnalysis();
                    }
                    return;
                }
                if (elapsed < 1.2f) return; // 进入投票界面后稍等 UI 稳定

                var aliveIds = GetAliveIds(t);
                var discCounts = ExtractDiscussionVotes(aliveIds);
                int target = ChooseVoteTarget(discCounts, aliveIds);
                if (target <= 0) return;
                if (aliveIds.Count > 0 && !aliveIds.Contains(target)) return;

                // 只依据辩论聊天内容（讨论共识 + AI 分析）投票，不读取/不利用任何未公开的投票结果数据
                var selF = typeof(UI_TrialEvent).GetField("_selectedVotePlayerId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var submit = typeof(UI_TrialEvent).GetMethod("OnClickVoteSubmitButton", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (selF == null || submit == null) return;
                selF.SetValue(t, target);
                submit.Invoke(t, new object[] { null });
                _autoVoted = true;
                int tc; discCounts.TryGetValue(target, out tc);
                DebugLog.Add("TRANS", "托管自动投票（仅依据辩论内容：讨论共识+AI分析，不读取投票结果）：目标=" + GetPlayerName(target) + "(pid=" + target + ")"
                    + " AI推荐=" + _aiTargetName + " 置信度=" + _confidence
                    + " 讨论目标=" + _discussionTargetName + " 明确提议数=" + tc
                    + " AI极高置信=" + (_confidence >= 90));
            }
            catch (Exception e) { Plugin.LogOnce("trial.autovote", e); }
        }

        /// <summary>从辩论聊天文本中提取玩家明确提议投/归票给谁（不读取任何投票结果）。</summary>
        private static Dictionary<int, int> ExtractDiscussionVotes(List<int> aliveIds)
        {
            var counts = new Dictionary<int, int>();
            try
            {
                if (aliveIds == null || aliveIds.Count == 0) return counts;
                foreach (var line in Messages)
                {
                    if (line == null || string.IsNullOrWhiteSpace(line.Text)) continue;
                    string txt = line.Text;
                    // 否定句不计入：不投/别投/不要投/don't vote/not vote
                    if (txt.IndexOf("不投", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("别投", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("不要投", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("不要票", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("don't vote", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("do not vote", StringComparison.OrdinalIgnoreCase) >= 0
                        || txt.IndexOf("not vote", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    bool voteWord = Regex.IsMatch(txt, @"投|票|归票|放逐|处决|vote|eliminate|execution|\bsus\b|suspect", RegexOptions.IgnoreCase);
                    if (!voteWord) continue;
                    foreach (int id in aliveIds)
                    {
                        string nm = GetPlayerName(id);
                        if (string.IsNullOrWhiteSpace(nm)) continue;
                        if (txt.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int c;
                            counts.TryGetValue(id, out c);
                            counts[id] = c + 1;
                        }
                    }
                }
            }
            catch { }
            return counts;
        }

        private static int ChooseVoteTarget(Dictionary<int, int> discCounts, List<int> aliveIds)
        {
            try
            {
                int aiId = _aiTargetId;
                if (aiId > 0 && aliveIds.Count > 0 && !aliveIds.Contains(aiId)) aiId = -1;
                int llmDiscId = _discussionTargetId;
                if (llmDiscId > 0 && aliveIds.Count > 0 && !aliveIds.Contains(llmDiscId)) llmDiscId = -1;
                if (discCounts == null) discCounts = new Dictionary<int, int>();

                // AI 置信度极高（>=90）时可以投 AI 推理的那个人，但仅使用辩论聊天内容作为依据
                if (aiId > 0 && _confidence >= 90)
                {
                    DebugLog.Add("TRANS", "托管决策：AI 置信度极高(" + _confidence + ") → 投 AI 推荐 " + GetPlayerName(aiId));
                    return aiId;
                }

                var cands = new HashSet<int>();
                if (aiId > 0) cands.Add(aiId);
                if (llmDiscId > 0) cands.Add(llmDiscId);
                foreach (var kv in discCounts) if (kv.Key > 0) cands.Add(kv.Key);
                if (cands.Count == 0) return -1;

                int bestId = -1, bestScore = int.MinValue, bestDisc = -1;
                foreach (int id in cands)
                {
                    int dc;
                    discCounts.TryGetValue(id, out dc);
                    int score = dc * 50; // 每个玩家在讨论中明确提议投该人：50 分
                    if (id == llmDiscId) score += 25 + Mathf.Clamp(_discussionSupport, 0, 100) / 2; // LLM 归纳的讨论共识加权
                    if (id == aiId) score += _confidence; // AI 结论置信度加权
                    if (score > bestScore || (score == bestScore && dc > bestDisc) || (score == bestScore && dc == bestDisc && id == aiId))
                    {
                        bestScore = score; bestDisc = dc; bestId = id;
                    }
                }
                if (bestId > 0)
                {
                    int bc; discCounts.TryGetValue(bestId, out bc);
                    DebugLog.Add("TRANS", "托管决策加权：目标=" + GetPlayerName(bestId) + " 分数=" + bestScore + "（讨论明确提议=" + bc + "，AI=" + _aiTargetName + "/" + _confidence + "，讨论归纳=" + _discussionTargetName + "/" + _discussionSupport + "）");
                }
                return bestId;
            }
            catch { return -1; }
        }
    }
}
