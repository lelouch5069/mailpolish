using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MailPolishDesktop
{
    public class EmailParts
    {
        public string Mine;
        public string Quoted;
        public int MineEndOffset;
    }

    public class SentenceItem
    {
        public string Text;
        public int Start;
        public int End;
    }

    public class DiffOp
    {
        public string Op;   // "eq", "del", "ins"
        public string Text;
    }

    public static class TextUtil
    {
        private static readonly Regex[] ReplyPatterns = new Regex[]
        {
            new Regex(@"^[ \t]*-{2,}[ \t]*Original Message[ \t]*-{2,}", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^[ \t]*-{2,}[ \t]*Forwarded message[ \t]*-{2,}", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^[ \t]*Begin forwarded message:", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^[ \t]*\*?From:\*?[ \t].*\r?\n(?:[ \t]*\r?\n)?[ \t]*\*?(?:Sent|Date):\*?[ \t]", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^[ \t]*发件人[:：].*\r?\n(?:[ \t]*\r?\n)?[ \t]*(?:发送时间|日期|时间)[:：]", RegexOptions.Multiline),
            new Regex(@"^[ \t]*On [^\r\n]{3,200}wrote:[ \t]*$", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^[ \t]*在 [^\r\n]{3,200}写道[:：][ \t]*$", RegexOptions.Multiline)
        };

        private static readonly Regex SignoffRegex = new Regex(
            @"^\s*(?:(?:best|kind|warm|warmest|with\s+best)\s+(?:regards|wishes)|regards|best|thanks|thank\s+you|thanks\s+again|many\s+thanks|cheers|sincerely|respectfully|yours\s+(?:truly|sincerely))\s*[,.!]?\s*$",
            RegexOptions.IgnoreCase);

        private static readonly Regex WordTokenRegex = new Regex(
            @"[A-Za-z0-9\u00C0-\u024F]+(?:['’\-][A-Za-z0-9\u00C0-\u024F]+)*|\s+|[^\sA-Za-z0-9\u00C0-\u024F]");

        private static readonly Regex NumberRegex = new Regex(@"\d+(?:[.,:/-]\d+)*");
        private static readonly Regex LatinWordRegex = new Regex(@"[A-Za-z][A-Za-z'’-]*");
        private static readonly Regex CjkRegex = new Regex(@"[\u3400-\u9FFF\uF900-\uFAFF]");
        private static readonly Regex AbbrEndRegex = new Regex(
            @"(?:^|[\s(])(?:mr|mrs|ms|dr|prof|sr|jr|st|no|nos|inc|ltd|co|corp|vs|approx|dept|est|jan|feb|mar|apr|jun|jul|aug|sep|sept|oct|nov|dec|e\.g|i\.e|u\.s|a\.m|p\.m|fig|ref|qty|pcs)\.$",
            RegexOptions.IgnoreCase);

        public static string ToLF(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\v", "\n").Replace("\u0007", "");
        }

        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            bool lastSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\u200B' || ch == '\u200C' || ch == '\u200D' || ch == '\uFEFF' || ch == '\u00AD') continue;
                if (char.IsWhiteSpace(ch) || ch == '\u00A0' || ch == '\u3000')
                {
                    if (!lastSpace) { sb.Append(' '); lastSpace = true; }
                    continue;
                }
                if (ch == '‘' || ch == '’' || ch == '‚' || ch == '′') ch = '\'';
                else if (ch == '“' || ch == '”' || ch == '„' || ch == '″') ch = '"';
                sb.Append(ch);
                lastSpace = false;
            }
            if (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length -= 1;
            return sb.ToString();
        }

        public static EmailParts SplitEmail(string rawText)
        {
            string s = ToLF(rawText);
            int cut = -1;
            for (int i = 0; i < ReplyPatterns.Length; i++)
            {
                var m = ReplyPatterns[i].Match(s);
                if (m.Success && (cut == -1 || m.Index < cut)) cut = m.Index;
            }
            if (cut == -1) return new EmailParts { Mine = s, Quoted = "", MineEndOffset = s.Length };
            string mine = s.Substring(0, cut);
            mine = Regex.Replace(mine, @"(?:\n)[ \t]*_{8,}[ \t]*(?:\n)?[\s]*$", "\n");
            return new EmailParts { Mine = mine, Quoted = s.Substring(cut), MineEndOffset = mine.Length };
        }

        private static readonly Regex DividerLineRegex = new Regex(@"^\s*(?:(?:[_\uFF3F\-\u2013\u2014\u2015\u2500\u2501\u2550\u203E=~*][ \t]*){3,}|\uFFFC)\s*$");

        public static int FindSignatureStart(string text)
        {
            string s = ToLF(text);
            var starts = new List<int> { 0 };
            for (int i = 0; i < s.Length; i++) if (s[i] == '\n') starts.Add(i + 1);
            int nonEmpty = 0;
            for (int k = starts.Count - 1; k >= 0; k--)
            {
                int lineStart = starts[k];
                int lineEnd = (k + 1 < starts.Count) ? starts[k + 1] - 1 : s.Length;
                string line = s.Substring(lineStart, lineEnd - lineStart);
                if (string.IsNullOrWhiteSpace(line)) continue;
                nonEmpty++;
                if (nonEmpty > 15) break;
                if (Regex.IsMatch(line, @"^\s*--\s*$")) return IncludeLeadingDivider(s, starts, k);
                if (SignoffRegex.IsMatch(line))
                {
                    string next = null;
                    for (int j = k + 1; j < starts.Count; j++)
                    {
                        int ns = starts[j];
                        int ne = (j + 1 < starts.Count) ? starts[j + 1] - 1 : s.Length;
                        string nl = s.Substring(ns, ne - ns).Trim();
                        if (!string.IsNullOrEmpty(nl)) { next = nl; break; }
                    }
                    if (next != null && LooksLikeSentence(next)) return -1;
                    return IncludeLeadingDivider(s, starts, k);
                }
            }
            return -1;
        }

        /// <summary>
        /// 若签名结束语（如 Best Regards）正上方紧邻空行与横线分割线（____ / ---- / ────），
        /// 把分割线一并归入签名区域，防止整封替换时把签名上的分割线删掉。
        /// </summary>
        private static int IncludeLeadingDivider(string s, List<int> starts, int sigLineIdx)
        {
            int cutIdx = sigLineIdx;
            for (int p = sigLineIdx - 1; p >= 0; p--)
            {
                int ls = starts[p];
                int le = (p + 1 < starts.Count) ? starts[p + 1] - 1 : s.Length;
                string line = s.Substring(ls, le - ls);
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (DividerLineRegex.IsMatch(line))
                {
                    cutIdx = p;
                    continue;
                }
                break;
            }
            return starts[cutIdx];
        }

        public static string StripSignature(string mine)
        {
            string s = ToLF(mine);
            int sig = FindSignatureStart(s);
            string body = sig >= 0 ? s.Substring(0, sig) : s;
            // 再兜底去掉正文末尾任何独立分割线或不可见对象占位符（如 HTML <hr> 对应的 \uFFFC）
            body = Regex.Replace(body, @"(?:\n[ \t]*(?:(?:[_\uFF3F\-\u2013\u2014\u2015\u2500\u2501\u2550\u203E=~*][ \t]*){3,}|\uFFFC)[ \t]*)+[\s]*$", "");
            return body.TrimEnd();
        }

        private static bool LooksLikeSentence(string line)
        {
            int words = LatinWordRegex.Matches(line).Count;
            return (words >= 4 && Regex.IsMatch(line, @"[.!?][""'”’)]*$")) ||
                   (words >= 6 && Regex.IsMatch(line, @"[.!?]\s+[A-Z]"));
        }

        public static bool IsTableLike(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf('\t') >= 0 || Regex.IsMatch(text, @"\S[ \u00A0]{3,}\S");
        }

        public static bool IsCheckableEnglish(string sentence)
        {
            if (string.IsNullOrWhiteSpace(sentence) || IsTableLike(sentence)) return false;
            int latin = 0;
            for (int i = 0; i < sentence.Length; i++)
            {
                char c = sentence[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) latin++;
            }
            int cjk = CjkRegex.Matches(sentence).Count;
            int words = LatinWordRegex.Matches(sentence).Count;
            if (latin < 8 || words < 3) return false;
            if (cjk > latin / 3) return false;
            return true;
        }

        public static bool LooksComplete(string sentence)
        {
            if (string.IsNullOrWhiteSpace(sentence)) return false;
            return Regex.IsMatch(sentence.Trim(), @"[.!?。！？:;…\)][""'”’)\]]*$");
        }

        public static List<SentenceItem> SegmentSentences(string text)
        {
            string s = ToLF(text);
            var raw = new List<SentenceItem>();
            int lineStart = 0;
            while (lineStart < s.Length)
            {
                int nl = s.IndexOf('\n', lineStart);
                int lineEnd = nl < 0 ? s.Length : nl;
                string line = s.Substring(lineStart, lineEnd - lineStart);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    var matches = Regex.Matches(line, @"[^.!?]*(?:[.!?]+[""')\]\u201D\u2019]*[ \t]*|$)");
                    var lineParts = new List<SentenceItem>();
                    foreach (Match m in matches)
                    {
                        if (m.Length == 0) continue;
                        int st = lineStart + m.Index;
                        int en = st + m.Length;
                        if (lineParts.Count > 0)
                        {
                            var prev = lineParts[lineParts.Count - 1];
                            string prevTrim = s.Substring(prev.Start, prev.End - prev.Start).TrimEnd();
                            if (AbbrEndRegex.IsMatch(prevTrim))
                            {
                                prev.End = en;
                                continue;
                            }
                        }
                        lineParts.Add(new SentenceItem { Start = st, End = en });
                    }
                    foreach (var p in lineParts)
                    {
                        string piece = s.Substring(p.Start, p.End - p.Start);
                        int lead = 0;
                        while (lead < piece.Length && char.IsWhiteSpace(piece[lead])) lead++;
                        string trimmed = piece.Trim();
                        if (string.IsNullOrEmpty(trimmed)) continue;
                        int realStart = p.Start + lead;
                        // 去掉行首项目符号
                        var lm = Regex.Match(trimmed, @"^(?:[\u2022\u00B7\u25AA\u25CF\-\u2013\u2014*]|\d{1,2}[.)])\s+");
                        if (lm.Success)
                        {
                            realStart += lm.Length;
                            trimmed = trimmed.Substring(lm.Length).Trim();
                            if (string.IsNullOrEmpty(trimmed)) continue;
                        }
                        raw.Add(new SentenceItem { Text = trimmed, Start = realStart, End = realStart + trimmed.Length });
                    }
                }
                if (nl < 0) break;
                lineStart = nl + 1;
            }
            return raw;
        }

        public static List<string> ParseTerms(string terms)
        {
            if (string.IsNullOrWhiteSpace(terms)) return new List<string>();
            return Regex.Split(terms, @"[,，;；\r\n]+")
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Take(200)
                .ToList();
        }

        public static List<string> InvariantWarnings(string original, string revised, List<string> terms)
        {
            var warnings = new List<string>();
            if (string.IsNullOrWhiteSpace(revised)) return warnings;
            var aNums = NumberRegex.Matches(original ?? "").Cast<Match>().Select(m => m.Value.Replace(",", "")).OrderBy(x => x).ToList();
            var bNums = NumberRegex.Matches(revised ?? "").Cast<Match>().Select(m => m.Value.Replace(",", "")).OrderBy(x => x).ToList();
            if (string.Join("|", aNums) != string.Join("|", bNums))
                warnings.Add("数字或日期有变化，请核对");
            string lo = (original ?? "").ToLowerInvariant();
            string lr = (revised ?? "").ToLowerInvariant();
            if (terms != null)
            {
                foreach (var term in terms)
                {
                    string t = term.Trim().ToLowerInvariant();
                    if (t.Length < 2) continue;
                    if (lo.Contains(t) && !lr.Contains(t))
                        warnings.Add("术语“" + term.Trim() + "”被改动，请核对");
                }
            }
            return warnings;
        }

        public static List<DiffOp> WordDiff(string a, string b)
        {
            var x = WordTokenRegex.Matches(a ?? "").Cast<Match>().Select(mt => mt.Value).ToList();
            var y = WordTokenRegex.Matches(b ?? "").Cast<Match>().Select(mt => mt.Value).ToList();
            int n = x.Count, m = y.Count;
            if ((long)n * m > 200000)
            {
                return new List<DiffOp>
                {
                    new DiffOp { Op = "del", Text = a ?? "" },
                    new DiffOp { Op = "ins", Text = b ?? "" }
                };
            }
            var dp = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    dp[i, j] = x[i] == y[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }
            var ops = new List<DiffOp>();
            Action<string, string> push = (op, txt) =>
            {
                if (ops.Count > 0 && ops[ops.Count - 1].Op == op) ops[ops.Count - 1].Text += txt;
                else ops.Add(new DiffOp { Op = op, Text = txt });
            };
            int ii = 0, jj = 0;
            while (ii < n && jj < m)
            {
                if (x[ii] == y[jj]) { push("eq", x[ii]); ii++; jj++; }
                else if (dp[ii + 1, jj] >= dp[ii, jj + 1]) { push("del", x[ii]); ii++; }
                else { push("ins", y[jj]); jj++; }
            }
            while (ii < n) { push("del", x[ii]); ii++; }
            while (jj < m) { push("ins", y[jj]); jj++; }
            return ops;
        }
    }
}
