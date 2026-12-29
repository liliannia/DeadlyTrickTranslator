using System;
using System.Collections.Generic;
using System.Text;

namespace DeadlyTrickTranslator
{
    /// <summary>
    /// 游戏名词词典（aliases.json）：
    /// - 非 LLM 引擎：出站翻译前把游戏名词替换为词典英文（保证机器翻译准确表达），入站译文里再把英文/别名还原为标准中文名；
    /// - LLM 引擎：把词典注入系统提示词，要求按词典准确翻译。
    /// </summary>
    internal static class Glossary
    {
        // 常见词义的英文名不做自动还原，避免把普通英文单词误替换成角色/阵营名
        private static readonly HashSet<string> AmbiguousEnglish = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "white", "black", "mastermind", "ghost", "shadow"
        };

        public static List<GlossaryTerm> Terms()
        {
            try
            {
                var lex = Plugin.Store != null ? Plugin.Store.Lexicon : null;
                if (lex == null) return new List<GlossaryTerm>();
                return lex.ResolveTerms();
            }
            catch { return new List<GlossaryTerm>(); }
        }

        /// <summary>源文本 → 把游戏名词（标准名/别名）替换为词典英文。</summary>
        public static string ToEnglish(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var terms = Terms();
            if (terms.Count == 0) return text;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var t in terms)
            {
                if (t == null || string.IsNullOrWhiteSpace(t.English)) continue;
                if (!string.IsNullOrWhiteSpace(t.Name) && !string.Equals(t.Name, t.English, StringComparison.OrdinalIgnoreCase))
                    AddKey(map, t.Name, t.English);
                if (t.Aliases != null)
                    foreach (var a in t.Aliases)
                        if (!string.IsNullOrWhiteSpace(a) && !string.Equals(a, t.English, StringComparison.OrdinalIgnoreCase))
                            AddKey(map, a, t.English);
            }
            return ReplaceByMap(text, map);
        }

        /// <summary>译文/原文 → 把词典英文/别名还原为标准中文名（用于目标语言为中文时自动校准）。</summary>
        public static string ToStandard(string text, bool includeAmbiguous = false)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var terms = Terms();
            if (terms.Count == 0) return text;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var caseSensitive = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in terms)
            {
                if (t == null || string.IsNullOrWhiteSpace(t.Name)) continue;
                if (!string.IsNullOrWhiteSpace(t.English))
                {
                    if (AmbiguousEnglish.Contains(t.English))
                    {
                        // White/Black/Mastermind 等常见词：仅在校准模式下按原大小写精确匹配，避免误替换普通英文单词
                        if (includeAmbiguous)
                        {
                            AddKey(map, t.English, t.Name);
                            caseSensitive.Add(t.English);
                        }
                    }
                    else AddKey(map, t.English, t.Name);
                }
                if (t.Aliases != null)
                    foreach (var a in t.Aliases)
                        if (!string.IsNullOrWhiteSpace(a) && !string.Equals(a, t.Name, StringComparison.OrdinalIgnoreCase))
                            AddKey(map, a, t.Name);
            }
            return ReplaceByMap(text, map, caseSensitive);
        }

        /// <summary>给 LLM 的词典提示词块。</summary>
        public static string PromptBlock()
        {
            var terms = Terms();
            if (terms.Count == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine("游戏专有名词词典（中文标准名=英文名；原文出现别名时也按同一词条处理，必须严格按此对应翻译，不得自创译名）：");
            foreach (var t in terms)
            {
                if (t == null || string.IsNullOrWhiteSpace(t.Name)) continue;
                sb.Append("- ").Append(t.Name);
                if (!string.IsNullOrWhiteSpace(t.English)) sb.Append("=").Append(t.English);
                if (t.Aliases != null && t.Aliases.Count > 0)
                    sb.Append("（别名：").Append(string.Join("、", t.Aliases)).Append("）");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>供面板显示/编辑：每行 标准名=英文=别名1=别名2…</summary>
        public static string ToText()
        {
            var sb = new StringBuilder();
            foreach (var t in Terms())
            {
                if (t == null || string.IsNullOrWhiteSpace(t.Name)) continue;
                var parts = new List<string> { t.Name, t.English ?? "" };
                if (t.Aliases != null) parts.AddRange(t.Aliases);
                sb.AppendLine(string.Join("=", parts));
            }
            return sb.ToString();
        }

        /// <summary>解析面板文本为词典（写入 Lexicon.Terms 并清空旧 Groups）。</summary>
        public static AliasFile ParseText(string text)
        {
            var terms = new List<GlossaryTerm>();
            if (!string.IsNullOrEmpty(text))
            {
                foreach (var raw in text.Split('\n'))
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("#") || line.StartsWith("//")) continue;
                    var parts = line.Split(new[] { '=' }, StringSplitOptions.None);
                    var clean = new List<string>();
                    foreach (var p in parts)
                    {
                        string s = (p ?? "").Trim();
                        if (s.Length > 0) clean.Add(s);
                    }
                    if (clean.Count == 0) continue;
                    var term = new GlossaryTerm { Name = clean[0] };
                    int start = 1;
                    if (clean.Count > 1 && IsAsciiWord(clean[1]))
                    {
                        term.English = clean[1];
                        start = 2;
                    }
                    for (int i = start; i < clean.Count; i++)
                    {
                        if (!string.Equals(clean[i], term.Name, StringComparison.OrdinalIgnoreCase))
                            term.Aliases.Add(clean[i]);
                    }
                    if (string.IsNullOrEmpty(term.English)) term.English = term.Name;
                    terms.Add(term);
                }
            }
            return new AliasFile { Terms = terms, Groups = new List<List<string>>() };
        }

        private static bool IsAsciiWord(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool letter = false;
            foreach (char ch in s)
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')) { letter = true; continue; }
                if (ch == ' ' || ch == '-' || ch == '\'' || ch == '.') continue;
                return false;
            }
            return letter;
        }

        private static void AddKey(Dictionary<string, string> map, string key, string val)
        {
            key = key.Trim();
            if (key.Length == 0) return;
            if (!map.ContainsKey(key)) map[key] = val;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9');
        }

        private static bool IsCjk(char ch)
        {
            return (ch >= 0x4E00 && ch <= 0x9FFF) || (ch >= 0x3400 && ch <= 0x4DBF);
        }

        /// <summary>
        /// 按“最长优先”一次性扫描替换，不重复处理已替换内容。
        /// 规则：ASCII 词需要词边界；中文别名长度 ≥2 直接匹配，单字中文仅当整个文本就是该词时替换（避免“白色”被替换成“White色”）。
        /// </summary>
        private static string ReplaceByMap(string text, Dictionary<string, string> map, HashSet<string> caseSensitive = null)
        {
            if (map.Count == 0) return text;
            var keys = new List<string>(map.Keys);
            keys.Sort((a, b) => b.Length.CompareTo(a.Length));
            var sb = new StringBuilder(text.Length + 16);
            int i = 0;
            string trimmed = text.Trim();
            while (i < text.Length)
            {
                string hitKey = null;
                foreach (var k in keys)
                {
                    if (i + k.Length > text.Length) continue;
                    var cmp = caseSensitive != null && caseSensitive.Contains(k) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                    if (string.Compare(text, i, k, 0, k.Length, cmp) != 0) continue;
                    // 词边界判断
                    bool asciiKey = IsAsciiLetter(k[0]);
                    if (asciiKey)
                    {
                        if (i > 0 && IsAsciiLetter(text[i - 1])) continue;
                        int end = i + k.Length;
                        if (end < text.Length && IsAsciiLetter(text[end])) continue;
                    }
                    else if (IsCjk(k[0]) && k.Length == 1)
                    {
                        // 单字中文：仅在整段文本恰好等于该词，或前后都不是中文时才替换
                        bool prevCjk = i > 0 && IsCjk(text[i - 1]);
                        int end = i + k.Length;
                        bool nextCjk = end < text.Length && IsCjk(text[end]);
                        if (prevCjk || nextCjk)
                        {
                            if (!string.Equals(trimmed, k, StringComparison.Ordinal)) continue;
                        }
                    }
                    hitKey = k;
                    break;
                }
                if (hitKey != null)
                {
                    sb.Append(map[hitKey]);
                    i += hitKey.Length;
                }
                else
                {
                    sb.Append(text[i]);
                    i++;
                }
            }
            return sb.ToString();
        }
    }
}
