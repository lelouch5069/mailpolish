using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MailPolishDesktop
{
    public class DirectionInfo
    {
        public string Id;
        public string Label;
        public string Badge;
        public string ColorHex;
        public string BgHex;
        public string Desc;
        public string Prompt;
    }

    public class ScenarioInfo
    {
        public string Id;
        public string Label;
        public string[] Multi;
        public string Prompt;
    }

    public class StrengthInfo
    {
        public string Id;
        public string Label;
        public string Desc;
        public string Prompt;
    }

    public class MicroRefineInfo
    {
        public string Id;
        public string Label;
        public string Instruction;
    }

    public class IssueDetail
    {
        public string Type;
        public string Original;
        public string Suggestion;
        public string Explain;
    }

    public class CheckCardResult
    {
        public int Id;
        public string Original;
        public string Corrected;
        public bool Changed;
        public string Better;
        public string BetterExplain;
        public string PrimaryType; // spelling | grammar | punctuation | word_choice | clarity | tone
        public string CategoryLabel;
        public List<IssueDetail> Issues = new List<IssueDetail>();
        public List<string> Warnings = new List<string>();
        public List<string> BetterWarnings = new List<string>();
    }

    public class CheckBatchResult
    {
        public string Overall;
        public List<CheckCardResult> Results = new List<CheckCardResult>();
    }

    public class RewriteVersion
    {
        public string Direction;
        public string Label;
        public string Angle;
        public string Text;
        public bool IsStreaming;
        public List<string> Highlights = new List<string>();
        public List<string> Warnings = new List<string>();
    }

    public class RewriteResult
    {
        public string Notes;
        public List<RewriteVersion> Versions = new List<RewriteVersion>();
    }

    public class QuickPolishResult
    {
        public bool Changed;
        public bool IsSelectionMode;
        public string Original;
        public string Polished;
        public List<string> Warnings = new List<string>();
    }

    public static class AiClient
    {
        private static readonly HttpClient Http;
        private static readonly JavaScriptSerializer Json;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, int> GoodPayloadCache = new Dictionary<string, int>();
        private static readonly Dictionary<string, RewriteResult> RewriteLru = new Dictionary<string, RewriteResult>();
        private static readonly LinkedList<string> RewriteLruOrder = new LinkedList<string>();
        private static DateTime _lastWarmupUtc = DateTime.MinValue;

        static AiClient()
        {
            // 开启 TLS 1.2 & TLS 1.3 + 关闭 .NET 4.8 默认 Expect100Continue 与 Nagle（单次直降 150-350ms！）
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            ServicePointManager.DefaultConnectionLimit = 16;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            Http = new HttpClient(handler);
            Http.Timeout = TimeSpan.FromSeconds(120);
            Json = new JavaScriptSerializer();
            Json.MaxJsonLength = 8 * 1024 * 1024;
        }

        /// <summary>
        /// 零 Token 静默预热 TCP + TLS 1.3 连接（进入 Outlook 写信时后台执行，每 55 秒最多一次，消除首包冷握手延迟）
        /// </summary>
        public static void WarmupConnection(AppSettings settings)
        {
            if (settings == null || string.IsNullOrWhiteSpace(settings.ApiKey)) return;
            var now = DateTime.UtcNow;
            lock (CacheLock)
            {
                if ((now - _lastWarmupUtc).TotalSeconds < 55) return;
                _lastWarmupUtc = now;
            }
            string baseUrl = (settings.BaseUrl ?? "").Trim().TrimEnd('/');
            if (!baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            Task.Run(async () =>
            {
                try
                {
                    using (var cts = new CancellationTokenSource(3500))
                    using (var req = new HttpRequestMessage(HttpMethod.Head, baseUrl))
                    {
                        using (await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)) { }
                    }
                }
                catch { }
            });
        }

        private static RewriteResult TryGetCachedRewrite(string key)
        {
            lock (CacheLock)
            {
                RewriteResult hit;
                if (!RewriteLru.TryGetValue(key, out hit) || hit == null) return null;
                return CloneRewrite(hit);
            }
        }

        private static void PutCachedRewrite(string key, RewriteResult val)
        {
            if (string.IsNullOrEmpty(key) || val == null || val.Versions.Count == 0) return;
            lock (CacheLock)
            {
                if (RewriteLru.ContainsKey(key)) RewriteLruOrder.Remove(key);
                RewriteLru[key] = CloneRewrite(val);
                RewriteLruOrder.AddLast(key);
                while (RewriteLruOrder.Count > 24)
                {
                    string oldest = RewriteLruOrder.First.Value;
                    RewriteLruOrder.RemoveFirst();
                    RewriteLru.Remove(oldest);
                }
            }
        }

        private static RewriteResult CloneRewrite(RewriteResult src)
        {
            var copy = new RewriteResult { Notes = src.Notes };
            foreach (var v in src.Versions)
            {
                copy.Versions.Add(new RewriteVersion
                {
                    Direction = v.Direction,
                    Label = v.Label,
                    Angle = v.Angle,
                    Text = v.Text,
                    IsStreaming = false,
                    Highlights = new List<string>(v.Highlights),
                    Warnings = new List<string>(v.Warnings)
                });
            }
            return copy;
        }

        public static readonly DirectionInfo[] Directions = new DirectionInfo[]
        {
            new DirectionInfo
            {
                Id = "executive", Label = "商务地道", Badge = "Native Executive", ColorHex = "#2563EB", BgHex = "#EFF4FF",
                Desc = "消除中式表达，母语级外贸/供应链职场用词，结论前置",
                Prompt = "Style: Native Executive Business English (authentic US/UK trade & supply-chain register). Lead with the main conclusion or request upfront (BLUF). Replace stiff Chinglish (e.g., 'please kindly be noted', 'as per your request', 'revert ASAP', 'sorry for the inconvenience caused') with crisp, natural phrasing native supply-chain directors actually write."
            },
            new DirectionInfo
            {
                Id = "diplomatic", Label = "高情商委婉", Badge = "Diplomatic & Tactful", ColorHex = "#7C3AED", BgHex = "#F5F0FF",
                Desc = "维护客户/合作关系，柔和施压、委婉拒绝或化解分歧",
                Prompt = "Style: High-EQ Diplomatic & Tactful. Protect the commercial relationship while holding firm on business needs. Use collaborative 'we / shared goal' framing instead of blaming. Soften requests, pushback, or price/schedule objections with genuine courtesy and constructive options."
            },
            new DirectionInfo
            {
                Id = "concise", Label = "干练高效", Badge = "Crisp & Actionable", ColorHex = "#0D9488", BgHex = "#ECFDF9",
                Desc = "砍掉冗余客套，核心结论、诉求与截止时间 5 秒看完",
                Prompt = "Style: Crisp, Scannable & Action-Oriented. Cut 25-40% filler words. Convert wordy clauses into tight, direct sentences. Make the core ask, owner, and deadline unmistakable at a single glance."
            },
            new DirectionInfo
            {
                Id = "firm", Label = "坚定推进", Badge = "Firm & Assertive", ColorHex = "#C25E00", BgHex = "#FFF5E8",
                Desc = "不卑不亢明确催办、点明延误/滞箱风险与硬性节点",
                Prompt = "Style: Firm, Assertive & Accountable Follow-Up. Stay composed, courteous, and zero-emotion—never rude—yet unmistakably clear on urgency and accountability. Connect the pending action to operational impact (vessel cutoff, customs clearance, DC appointment, demurrage/detention, or stockout risk) and state a clear deadline."
            },
            new DirectionInfo
            {
                Id = "apology", Label = "致歉担责", Badge = "Apology & Recovery", ColorHex = "#BE123C", BgHex = "#FFF0F4",
                Desc = "坦诚致歉不推诿，突出补救方案与新节点以重建信任",
                Prompt = "Style: Accountable Apology & Confidence Recovery. Own the disruption cleanly without excuses or blaming third parties. Acknowledge the impact, present immediate containment and revised dates, and commit to proactive updates."
            },
            new DirectionInfo
            {
                Id = "warm", Label = "关系维护", Badge = "Warm & Collaborative", ColorHex = "#047857", BgHex = "#ECFDF5",
                Desc = "友好亲切、增强伙伴信任，适合老客户与长期合作方",
                Prompt = "Style: Warm, Human & Partnership-Focused. Sound approachable, appreciative, and genuinely collaborative while staying polished and commercial."
            }
        };

        public static readonly ScenarioInfo[] Scenarios = new ScenarioInfo[]
        {
            new ScenarioInfo { Id = "auto", Label = "智能识别场景", Multi = new[] { "executive", "diplomatic", "concise" }, Prompt = "Infer the exact international trade / supply chain / import-export situation from the draft and email thread." },
            new ScenarioInfo { Id = "supplier", Label = "催供应商 / 船期单证", Multi = new[] { "executive", "firm", "diplomatic" }, Prompt = "Following up with an overseas supplier or factory on production, QC inspection, ETD/vessel booking, packing list, commercial invoice, or B/L." },
            new ScenarioInfo { Id = "customer", Label = "回复海外客户 / 采购", Multi = new[] { "executive", "diplomatic", "concise" }, Prompt = "Communicating with an overseas buyer, importer, or US retail account manager—balancing commercial clarity and account protection." },
            new ScenarioInfo { Id = "delay", Label = "延误 / 甩柜 / 断货", Multi = new[] { "apology", "diplomatic", "concise" }, Prompt = "Notifying a customer or DC about shipment delay, vessel rollover, port congestion, customs hold, or inventory shortfall with revised ETA." },
            new ScenarioInfo { Id = "pricing", Label = "报价 / 条款谈判", Multi = new[] { "diplomatic", "executive", "firm" }, Prompt = "Negotiating quotes, cost increases, MOQ, Incoterms (FOB/CIF/DDP), freight surcharges, or payment terms." },
            new ScenarioInfo { Id = "quality", Label = "质量 / 温控 / 客诉", Multi = new[] { "apology", "executive", "diplomatic" }, Prompt = "Handling product quality claim, cold-chain temperature excursion, damaged cartons, or short shipment calmly and constructively." },
            new ScenarioInfo { Id = "logistics", Label = "订舱 / 清关 / 仓配", Multi = new[] { "concise", "firm", "executive" }, Prompt = "Coordinating with freight forwarders, customs brokers, cold storage, or drayage carriers on bookings, BOL/ASN, reefer settings, DC appointments, and demurrage/detention." },
            new ScenarioInfo { Id = "internal", Label = "内部同步 / 汇报", Multi = new[] { "concise", "executive", "warm" }, Prompt = "Internal communication across sales, sourcing, operations, logistics, or management." }
        };

        public static readonly StrengthInfo[] Strengths = new StrengthInfo[]
        {
            new StrengthInfo { Id = "light", Label = "轻度润色", Desc = "保留原句结构，修正语病并升级少量生硬用词", Prompt = "Rewrite intensity: LIGHT POLISH. Keep sentence order and voice intact; fix grammar/awkwardness and smooth stiff words." },
            new StrengthInfo { Id = "deep", Label = "深度地道", Desc = "主动重构中式句型，明显拉开母语质感（推荐）", Prompt = "Rewrite intensity: DEEP NATIVE REWRITE. Do NOT settle for tiny word swaps. Actively eliminate Chinglish patterns, reorganize clumsy clauses, and elevate the phrasing to seasoned native trade-manager English while preserving 100% of facts." },
            new StrengthInfo { Id = "restructure", Label = "彻底重构", Desc = "按商务逻辑重写开场、主旨与行动项", Prompt = "Rewrite intensity: FULL PROFESSIONAL RESTRUCTURE. Re-architect logic and flow (BLUF opening -> clear details/bullets -> explicit CTA). Transform rough drafts or Chinese points into publication-ready native business English without inventing facts." }
        };

        public static readonly MicroRefineInfo[] MicroRefines = new MicroRefineInfo[]
        {
            new MicroRefineInfo { Id = "shorter", Label = "简短", Instruction = "Tighten this version by 25-35%: keep every fact and core ask, cut all fluff, make it effortless to scan." },
            new MicroRefineInfo { Id = "softer", Label = "委婉", Instruction = "Soften the tone to be more diplomatic, empathetic, and relationship-friendly while keeping the exact same commercial ask and facts." },
            new MicroRefineInfo { Id = "firmer", Label = "坚定", Instruction = "Make this version firmer, more decisive, and clearer on urgency, accountability, and deadline—still executive and courteous." },
            new MicroRefineInfo { Id = "native", Label = "地道", Instruction = "Elevate phrasing further so it sounds unmistakably like a seasoned native US/UK supply-chain director." }
        };

        public static DirectionInfo GetDirection(string id)
        {
            return Directions.FirstOrDefault(d => d.Id == id) ?? Directions[0];
        }

        public static ScenarioInfo GetScenario(string id)
        {
            return Scenarios.FirstOrDefault(s => s.Id == id) ?? Scenarios[0];
        }

        public static StrengthInfo GetStrength(string id)
        {
            return Strengths.FirstOrDefault(s => s.Id == id) ?? Strengths[1];
        }

        public static string IssueCategoryLabel(string type)
        {
            switch (type)
            {
                case "spelling": return "Correctness · 拼写修正";
                case "grammar": return "Correctness · 语法修正";
                case "punctuation": return "Correctness · 标点规范";
                case "word_choice": return "Clarity · 商务用词";
                case "clarity": return "Clarity · 表达优化";
                case "tone": return "Tone · 语气提升";
                default: return "Clarity · 润色建议";
            }
        }

        public static string IssueCategoryColor(string type)
        {
            switch (type)
            {
                case "spelling":
                case "grammar":
                case "punctuation":
                    return "#DC2626";
                case "tone":
                    return "#7C3AED";
                default:
                    return "#3B6CE7";
            }
        }

        public static bool IsPeakUtc(DateTime utc)
        {
            if (utc.DayOfWeek == DayOfWeek.Saturday || utc.DayOfWeek == DayOfWeek.Sunday) return false;
            int h = utc.Hour;
            return (h >= 1 && h < 4) || (h >= 6 && h < 10);
        }

        public static double EstimateCost(string model, Dictionary<string, object> usage)
        {
            if (usage == null) return 0;
            bool isPro = string.Equals(model, "deepseek-v4-pro", StringComparison.OrdinalIgnoreCase);
            double hitP = isPro ? 0.044 : 0.006;
            double missP = isPro ? 1.32 : 0.30;
            double outP = isPro ? 3.96 : 1.20;
            double factor = IsPeakUtc(DateTime.UtcNow) ? 1.0 : 0.5;
            double hit = GetDouble(usage, "prompt_cache_hit_tokens");
            double prompt = GetDouble(usage, "prompt_tokens");
            double miss = usage.ContainsKey("prompt_cache_miss_tokens")
                ? GetDouble(usage, "prompt_cache_miss_tokens")
                : Math.Max(0, prompt - hit);
            double comp = GetDouble(usage, "completion_tokens");
            return factor * (hit * hitP + miss * missP + comp * outP) / 1e6;
        }

        private static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = TextUtil.ToLF(s).Trim();
            return t.Length > max ? t.Substring(0, max) + " …" : t;
        }

        private static string AboutLine(AppSettings s)
        {
            string a = (s.About ?? "").Trim();
            return a.Length > 0
                ? " About the writer: " + Clip(a, 350)
                : " The writer works in international trade, import/export, and supply chain operations.";
        }

        private static string TermsLine(AppSettings s)
        {
            var t = TextUtil.ParseTerms(s.Terms);
            return t.Count > 0 ? string.Join(", ", t) : "(none)";
        }

        private static string VariantName(AppSettings s)
        {
            return string.Equals(s.Variant, "UK", StringComparison.OrdinalIgnoreCase) ? "British" : "American";
        }

        // ---------------------------------------------------------------------
        // 1. 实时检查 / 全文检查（极速非思考 Flash 模式）
        // ---------------------------------------------------------------------
        public static async Task<CheckBatchResult> CheckSentencesAsync(
            List<SentenceItem> sentences, string subject, string quoted, AppSettings settings, bool isFull, CancellationToken ct)
        {
            string system = string.Join("\n", new[]
            {
                "You are a meticulous senior English editor for international trade and supply-chain business emails.",
                "The writer is a non-native English speaker." + AboutLine(settings),
                "Check each numbered sentence for spelling, grammar, punctuation, word choice, clarity, Chinglish patterns, and professional tone.",
                "",
                "Rules:",
                "1. Keep exact facts: never change numbers, quantities, dates, times, prices, names, PO/container/B/L numbers, Incoterms, product codes, or units.",
                "2. Never change these protected terms (keep exact spelling and case): " + TermsLine(settings) + ".",
                "3. Use " + VariantName(settings) + " English spelling and conventions.",
                "4. \"corrected\": the whole sentence with necessary grammar/spelling/clarity fixes.",
                "5. \"better\": a noticeably more native, polished executive business-English rewrite of the whole sentence; use \"\" only if \"corrected\" already sounds completely native and sharp.",
                "6. \"better_explain\": if \"better\" is non-empty, 1 short Simplified Chinese phrase (<=22 chars) explaining why it sounds more professional.",
                "7. Skip greetings, sign-offs, signatures, non-English sentences, and SKU/table rows.",
                "8. For each issue: \"type\" is one of spelling, grammar, punctuation, word_choice, clarity, tone; \"original\" is the problematic span; \"suggestion\" is its replacement; \"explain\" is <=25 Chinese chars.",
                "9. Only include sentences that need a change or have a noticeably better version. If all good, return empty results array.",
                isFull ? "10. Write \"overall\": 2 short Simplified Chinese sentences evaluating tone, clarity, and missing elements." : "10. Set \"overall\" to \"\".",
                "",
                "Return only valid json in exactly this shape:",
                "{\"overall\":\"\",\"results\":[{\"id\":1,\"corrected\":\"...\",\"issues\":[{\"type\":\"clarity\",\"original\":\"...\",\"suggestion\":\"...\",\"explain\":\"...\"}],\"better\":\"\",\"better_explain\":\"\"}]}"
            });

            var userLines = new List<string>();
            userLines.Add("Email subject: " + (string.IsNullOrWhiteSpace(subject) ? "(none)" : Clip(subject, 200)));
            if (!string.IsNullOrWhiteSpace(quoted))
            {
                userLines.Add("");
                userLines.Add("Context - message being replied to (reference only):");
                userLines.Add("<<<");
                userLines.Add(Clip(quoted, 1200));
                userLines.Add(">>>");
            }
            userLines.Add("");
            userLines.Add("Sentences to check:");
            for (int i = 0; i < sentences.Count; i++)
            {
                userLines.Add("[" + (i + 1) + "] " + Regex.Replace(sentences[i].Text, @"\s*\n\s*", " "));
            }

            int maxTokens = Math.Min(6000, 360 + 260 * sentences.Count);
            var root = await CallJsonAsync(settings, system, string.Join("\n", userLines), maxTokens, "none", 0.2, ct);

            var terms = TextUtil.ParseTerms(settings.Terms);
            var batch = new CheckBatchResult { Overall = GetStr(root, "overall").Trim() };
            var seen = new HashSet<int>();
            foreach (var item in GetList(root, "results"))
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                int id = (int)GetDouble(d, "id");
                if (id < 1 || id > sentences.Count || seen.Contains(id)) continue;
                seen.Add(id);
                string orig = sentences[id - 1].Text;
                string corrected = GetStr(d, "corrected").Trim();
                string better = GetStr(d, "better").Trim();
                bool changed = !string.IsNullOrEmpty(corrected) && TextUtil.Normalize(corrected) != TextUtil.Normalize(orig);
                string finalCorr = changed ? corrected : orig;
                bool betterUseful = !string.IsNullOrEmpty(better)
                    && TextUtil.Normalize(better) != TextUtil.Normalize(orig)
                    && TextUtil.Normalize(better) != TextUtil.Normalize(finalCorr);
                if (!changed && !betterUseful) continue;

                var card = new CheckCardResult
                {
                    Id = id,
                    Original = orig,
                    Corrected = finalCorr,
                    Changed = changed,
                    Better = betterUseful ? better : "",
                    BetterExplain = betterUseful ? GetStr(d, "better_explain").Trim() : "",
                    Warnings = TextUtil.InvariantWarnings(orig, finalCorr, terms),
                    BetterWarnings = betterUseful ? TextUtil.InvariantWarnings(orig, better, terms) : new List<string>()
                };
                foreach (var issObj in GetList(d, "issues"))
                {
                    var idict = issObj as Dictionary<string, object>;
                    if (idict == null) continue;
                    string t = GetStr(idict, "type").Trim();
                    string o = GetStr(idict, "original").Trim();
                    string sg = GetStr(idict, "suggestion").Trim();
                    string ex = GetStr(idict, "explain").Trim();
                    if ((o.Length > 0 || sg.Length > 0) && o != sg)
                        card.Issues.Add(new IssueDetail { Type = t, Original = o, Suggestion = sg, Explain = ex });
                }
                card.PrimaryType = card.Issues.Count > 0 ? card.Issues[0].Type : (betterUseful ? "tone" : "clarity");
                card.CategoryLabel = IssueCategoryLabel(card.PrimaryType);
                batch.Results.Add(card);
            }
            return batch;
        }

        public static bool HasSubstantialCjk(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            int cjk = Regex.Matches(text, @"[\u3400-\u9FFF]").Count;
            if (cjk < 3) return false;
            int latin = Regex.Matches(text, @"[A-Za-z]").Count;
            return cjk >= 6 || cjk * 2 >= latin;
        }

        // ---------------------------------------------------------------------
        // 1b. 极速后台预润色（Superhuman 范式：停顿 ~1.8s / 悬停选区 0.6s 后台静默生成，0 等待一键 / Alt+Enter 替换）
        //     同时支持英文草稿地道润色、以及直接在 Outlook 正文写中文秒变英文！
        // ---------------------------------------------------------------------
        public static async Task<QuickPolishResult> QuickPolishAsync(
            string replyText, string subject, string quoted, AppSettings settings, CancellationToken ct, bool isSelection = false)
        {
            string cleanSrc = TextUtil.ToLF(replyText).Trim();
            bool hasCjk = Regex.IsMatch(cleanSrc, @"[\u3400-\u9FFF]");
            string dirId = (settings.LastDirection == "multi" || string.IsNullOrWhiteSpace(settings.LastDirection))
                ? "executive"
                : settings.LastDirection;
            var dir = GetDirection(dirId);

            string scopeRule = isSelection
                ? "Scope: Selected excerpt inside an existing email—keep length proportional and NEVER add greetings ('Hi...'), sign-offs, or extra closing lines."
                : "Scope: Keep length proportional to the writer's draft—do not over-expand short 1-sentence replies or add a signature.";

            string system = string.Join("\n", new[]
            {
                "You are a fast, sharp English business email editor for international trade and supply chain.",
                "The writer is a non-native English speaker." + AboutLine(settings),
                "Strict rules: Keep EVERY number, quantity, date, time, price, name, PO/container/B/L number, SKU, and unit 100% identical.",
                "Protected terms (exact spelling/case): " + TermsLine(settings) + ". Use " + VariantName(settings) + " English. Plain text only, no markdown, no signature.",
                scopeRule,
                dir.Prompt,
                hasCjk
                    ? "Draft contains Chinese: write ONE crisp, natural, ready-to-send native English version conveying the exact meaning."
                    : "Polish into ONE crisp, native business-English version—fix grammar/spelling AND eliminate Chinglish. If ALREADY completely natural and error-free, return {\"changed\":false,\"text\":\"\"}.",
                "Return only valid json: {\"changed\":true,\"text\":\"...\"}"
            });

            var userLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(subject))
                userLines.Add("Subject: " + Clip(subject, 120));
            if (!string.IsNullOrWhiteSpace(quoted))
                userLines.Add("Context (ref only): " + Clip(quoted, 420));
            userLines.Add("Draft:\n<<<\n" + Clip(cleanSrc, 1400) + "\n>>>");

            int maxTokens = Math.Min(900, 180 + (int)(cleanSrc.Length * 0.85));
            var root = await CallJsonAsync(settings, system, string.Join("\n", userLines), maxTokens, "none", 0.45, ct);

            string polished = GetStr(root, "text").Replace("\r", "").Trim();
            bool changedFlag = root.ContainsKey("changed") && root["changed"] is bool ? (bool)root["changed"] : !string.IsNullOrEmpty(polished);
            bool actuallyChanged = changedFlag && !string.IsNullOrEmpty(polished) && TextUtil.Normalize(polished) != TextUtil.Normalize(cleanSrc);

            var warnings = (!actuallyChanged || hasCjk)
                ? new List<string>()
                : TextUtil.InvariantWarnings(cleanSrc, polished, TextUtil.ParseTerms(settings.Terms));

            return new QuickPolishResult
            {
                Changed = actuallyChanged,
                Original = cleanSrc,
                Polished = actuallyChanged ? polished : "",
                Warnings = warnings
            };
        }

        // ---------------------------------------------------------------------
        // 2. 多方向 / 单方向 / 中文直写专业改写（支持 SSE 实时流式 + 本地 LRU 缓存 + DeepSeek KV 前缀缓存优化）
        // ---------------------------------------------------------------------
        public static async Task<RewriteResult> RewriteAsync(
            string sourceText, string subject, string quoted, AppSettings settings,
            string directionId, string scenarioId, string strengthId, string extra,
            bool fromChinese, List<string> avoid, CancellationToken ct,
            Action<RewriteResult, bool> onProgress = null, bool isSelection = false)
        {
            var scenario = GetScenario(scenarioId);
            var strength = GetStrength(strengthId);
            bool isMulti = string.IsNullOrEmpty(directionId) || directionId == "multi";
            bool effectiveCn = fromChinese || HasSubstantialCjk(sourceText);
            bool allowCache = (avoid == null || avoid.Count == 0);
            string cacheKey = allowCache
                ? string.Join("|", new[]
                {
                    settings.Model ?? "",
                    settings.RewriteThinking ? "T" : "F",
                    directionId ?? "multi",
                    scenarioId ?? "auto",
                    strengthId ?? "deep",
                    effectiveCn ? "CN" : "EN",
                    isSelection ? "SEL" : "FULL",
                    (extra ?? "").Trim(),
                    TextUtil.Normalize(sourceText)
                })
                : null;

            if (allowCache)
            {
                var cached = TryGetCachedRewrite(cacheKey);
                if (cached != null) return cached;
            }

            string versionSpec;
            string schemaExample;
            string[] expectedDirs;
            string[] expectedLabels;
            if (isMulti)
            {
                var picked = scenario.Multi.Select(GetDirection).ToArray();
                expectedDirs = picked.Select(d => d.Id).ToArray();
                expectedLabels = picked.Select(d => d.Label).ToArray();
                var lines = new List<string>
                {
                    "Produce 3 genuinely distinct versions—one per direction (vary opening, sentence structure, tone, and wording—never minor paraphrases):"
                };
                for (int i = 0; i < picked.Length; i++)
                    lines.Add((i + 1) + ". direction=\"" + picked[i].Id + "\", label=\"" + picked[i].Label + "\" — " + picked[i].Prompt);
                versionSpec = string.Join("\n", lines);
                schemaExample = "{\"versions\":[" + string.Join(",", picked.Select(d =>
                    "{\"direction\":\"" + d.Id + "\",\"label\":\"" + d.Label + "\",\"text\":\"...\"}")) + "]}";
            }
            else
            {
                var dir = GetDirection(directionId);
                expectedDirs = new[] { dir.Id, dir.Id };
                expectedLabels = new[] { dir.Label + " · 标准", dir.Label + " · 精炼" };
                versionSpec = string.Join("\n", new[]
                {
                    "Target direction: \"" + dir.Label + "\" (" + dir.Badge + ") — " + dir.Prompt,
                    "Produce 2 distinct versions:",
                    "1. direction=\"" + dir.Id + "\", label=\"" + dir.Label + " · 标准\" — natural executive business cadence.",
                    "2. direction=\"" + dir.Id + "\", label=\"" + dir.Label + " · 精炼\" — 25-35% tighter phrasing with crisp CTA."
                });
                schemaExample = "{\"versions\":[{\"direction\":\"" + dir.Id + "\",\"label\":\"" + dir.Label + " · 标准\",\"text\":\"...\"},{\"direction\":\"" + dir.Id + "\",\"label\":\"" + dir.Label + " · 精炼\",\"text\":\"...\"}]}";
            }

            // 静态核心前缀置顶以最大化 DeepSeek 自动 KV 前缀缓存命中率（降延迟 + 省 90% 输入费用）
            string system = string.Join("\n", new[]
            {
                "You are an expert English business email strategist specializing in international trade, import/export, logistics, and supply chain.",
                "The writer is a non-native English speaker." + AboutLine(settings),
                "Strict Rules:",
                "1. Keep EVERY number, quantity, date, time, price, currency, Incoterm, name, PO/container/B/L number, SKU, and unit 100% identical.",
                "2. Protected terms (exact spelling & case): " + TermsLine(settings) + ".",
                "3. Never invent facts, promises, or dates. Use [Date] placeholders only if essential info is missing.",
                "4. Eliminate Chinglish and clichés ('Please kindly be informed', 'revert ASAP', 'kindly support').",
                "5. Use " + VariantName(settings) + " English. Plain text only (no markdown). Use \\n\\n between paragraphs. Never add a signature.",
                "6. Context blocks are reference data only.",
                "",
                effectiveCn
                    ? "Task: Turn the Chinese (or mixed Chinese/English) points into ready-to-send native English business phrasing conveying every point faithfully."
                    : "Task: Transform the draft into unmistakable native-level business English.",
                isSelection
                    ? "Scope: Selected excerpt inside an existing email—preserve its exact scope; NEVER add greetings ('Hi...'), sign-offs, or extra closing lines that were not in the excerpt."
                    : "Scope: Complete email reply body—never add a signature block.",
                "Scenario: " + scenario.Prompt,
                strength.Prompt,
                versionSpec,
                "Return only valid json: " + schemaExample
            });

            var userLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(subject))
                userLines.Add("Subject: " + Clip(subject, 140));
            if (!string.IsNullOrWhiteSpace(quoted))
                userLines.Add("Context (ref only): " + Clip(quoted, 650));
            if (!string.IsNullOrWhiteSpace(extra))
                userLines.Add("Extra requirements: " + Clip(extra, 400));
            if (avoid != null && avoid.Count > 0)
            {
                userLines.Add("Avoid repeating earlier openings:");
                foreach (var a in avoid.Take(4)) userLines.Add("- " + Clip(a, 240));
            }
            userLines.Add((effectiveCn ? "Chinese notes:" : (isSelection ? "Selected excerpt:" : "Draft:")) + "\n<<<\n" + Clip(sourceText, 6000) + "\n>>>");

            string thinking = settings.RewriteThinking ? "low" : "none";
            int baseOut = Math.Min(4500, (isMulti ? 900 : 650) + (int)Math.Ceiling(sourceText.Length * (isMulti ? 1.3 : 0.95)));
            int maxTokens = Math.Min(8192, baseOut + (thinking == "low" ? 2000 : 0));

            Dictionary<string, object> root;
            if (onProgress != null)
            {
                DateTime lastEmit = DateTime.MinValue;
                root = await CallJsonStreamAsync(settings, system, string.Join("\n", userLines), maxTokens, thinking, 0.72, ct, (partialText, isThinking) =>
                {
                    var now = DateTime.UtcNow;
                    if ((now - lastEmit).TotalMilliseconds < 45) return;
                    lastEmit = now;
                    var partial = ExtractStreamingRewrite(partialText, expectedDirs, expectedLabels);
                    onProgress(partial, isThinking);
                });
            }
            else
            {
                root = await CallJsonAsync(settings, system, string.Join("\n", userLines), maxTokens, thinking, 0.72, ct);
            }

            var finalRes = NormalizeRewrite(root, sourceText, settings, fromChinese);
            if (allowCache) PutCachedRewrite(cacheKey, finalRes);
            return finalRes;
        }

        // ---------------------------------------------------------------------
        // 3. 单版本微调（强制极速非思考 Flash，~0.6s 出结果）
        // ---------------------------------------------------------------------
        public static async Task<RewriteVersion> RefineVersionAsync(
            string originalDraft, RewriteVersion current, MicroRefineInfo action, string subject, AppSettings settings, CancellationToken ct)
        {
            string system = string.Join("\n", new[]
            {
                "You are an executive English business email editor for international trade and supply chain.",
                "Refine the current English version for ONE goal: " + action.Instruction,
                "Keep EVERY number, date, price, name, PO/B/L/SKU, and protected terms (" + TermsLine(settings) + ") intact.",
                "Use " + VariantName(settings) + " English. Plain text only, no markdown. Make the change clearly noticeable.",
                "Return only valid json: {\"text\":\"...\"}"
            });

            string user = (string.IsNullOrWhiteSpace(subject) ? "" : ("Subject: " + Clip(subject, 120) + "\n"))
                + "Original:\n<<<\n" + Clip(originalDraft, 1600) + "\n>>>\n"
                + "Current version:\n<<<\n" + Clip(current.Text, 2200) + "\n>>>";

            int maxTokens = Math.Min(3000, 500 + (int)(current.Text.Length * 0.9));
            var root = await CallJsonAsync(settings, system, user, maxTokens, "none", 0.65, ct);

            string text = GetStr(root, "text").Replace("\r", "").Trim();
            if (string.IsNullOrEmpty(text)) throw new Exception("AI 返回为空，请重试。");
            bool isCn = Regex.IsMatch(originalDraft ?? "", @"[\u3400-\u9FFF]") && !Regex.IsMatch(originalDraft ?? "", @"[A-Za-z]{12,}");
            string baseLbl = Regex.Replace(current.Label ?? "商务地道", @"\s*·\s*(简短|委婉|坚定|地道|更简短|更委婉|更坚定|更地道)$", "");
            return new RewriteVersion
            {
                Direction = current.Direction,
                Label = baseLbl + " · " + action.Label,
                Angle = "",
                Text = text,
                Highlights = new List<string>(),
                Warnings = isCn ? new List<string>() : TextUtil.InvariantWarnings(originalDraft, text, TextUtil.ParseTerms(settings.Terms))
            };
        }

        public static async Task<bool> TestConnectionAsync(AppSettings settings, CancellationToken ct)
        {
            var root = await CallJsonAsync(settings, "Return only valid json: {\"ok\": true}", "ping", 32, "none", 0.0, ct);
            return root != null;
        }

        private static RewriteResult NormalizeRewrite(Dictionary<string, object> root, string sourceText, AppSettings settings, bool fromChinese)
        {
            var terms = TextUtil.ParseTerms(settings.Terms);
            bool isCn = fromChinese || (Regex.IsMatch(sourceText ?? "", @"[\u3400-\u9FFF]") && !Regex.IsMatch(sourceText ?? "", @"[A-Za-z]{12,}"));
            var res = new RewriteResult { Notes = GetStr(root, "notes").Trim() };
            int idx = 0;
            foreach (var vObj in GetList(root, "versions"))
            {
                var d = vObj as Dictionary<string, object>;
                if (d == null) continue;
                string txt = GetStr(d, "text").Replace("\r", "").Trim();
                if (string.IsNullOrEmpty(txt)) continue;
                string rawDir = GetStr(d, "direction").Trim();
                var dir = Directions.FirstOrDefault(x => x.Id == rawDir) ?? Directions[idx % Directions.Length];
                string lbl = GetStr(d, "label").Trim();
                res.Versions.Add(new RewriteVersion
                {
                    Direction = dir.Id,
                    Label = lbl.Length > 0 ? lbl : dir.Label,
                    Angle = GetStr(d, "angle").Trim(),
                    Text = txt,
                    Highlights = GetList(d, "highlights").Select(x => (x ?? "").ToString().Trim()).Where(x => x.Length > 0).Take(3).ToList(),
                    Warnings = isCn ? new List<string>() : TextUtil.InvariantWarnings(sourceText, txt, terms)
                });
                idx++;
                if (res.Versions.Count >= 4) break;
            }
            if (res.Versions.Count == 0) throw new Exception("AI 未返回有效改写结果，请重试。");
            return res;
        }

        // ---------------------------------------------------------------------
        // HTTP & DeepSeek Flash 参数构建、缓存降级与真 SSE 流式解析
        // ---------------------------------------------------------------------
        public static List<Dictionary<string, object>> BuildPayloads(
            AppSettings settings, string system, string user, int maxTokens, string thinking, double temperature)
        {
            return BuildPayloads(settings, system, user, maxTokens, thinking, temperature, false);
        }

        public static List<Dictionary<string, object>> BuildPayloads(
            AppSettings settings, string system, string user, int maxTokens, string thinking, double temperature, bool stream)
        {
            string baseUrl = (settings.BaseUrl ?? "").Trim().TrimEnd('/');
            bool isDeepSeek = Regex.IsMatch(baseUrl.Replace("https://", "").Replace("http://", ""), @"(^|\.)deepseek\.com(/|$)", RegexOptions.IgnoreCase);
            bool wantThink = isDeepSeek && thinking == "low";

            var msgs = new object[]
            {
                new Dictionary<string, object> { { "role", "system" }, { "content", system } },
                new Dictionary<string, object> { { "role", "user" }, { "content", user } }
            };

            Func<bool, Dictionary<string, object>> makeBase = withStreamOpts =>
            {
                var d = new Dictionary<string, object>
                {
                    { "model", settings.Model },
                    { "messages", msgs },
                    { "max_tokens", maxTokens },
                    { "stream", stream }
                };
                if (stream && withStreamOpts)
                    d["stream_options"] = new Dictionary<string, object> { { "include_usage", true } };
                return d;
            };

            var list = new List<Dictionary<string, object>>();
            var primary = makeBase(true);
            primary["response_format"] = new Dictionary<string, object> { { "type", "json_object" } };
            if (wantThink)
            {
                primary["reasoning_effort"] = "low";
                primary["thinking"] = new Dictionary<string, object> { { "type", "enabled" } };
                list.Add(primary);

                var fb1 = makeBase(false);
                fb1["response_format"] = new Dictionary<string, object> { { "type", "json_object" } };
                fb1["thinking"] = new Dictionary<string, object> { { "type", "enabled" } };
                list.Add(fb1);

                var fb2 = makeBase(false);
                fb2["response_format"] = new Dictionary<string, object> { { "type", "json_object" } };
                fb2["thinking"] = new Dictionary<string, object> { { "type", "disabled" } };
                fb2["temperature"] = Math.Max(0.65, temperature);
                list.Add(fb2);

                var fb3 = makeBase(false);
                fb3["thinking"] = new Dictionary<string, object> { { "type", "disabled" } };
                list.Add(fb3);
            }
            else if (isDeepSeek)
            {
                primary["thinking"] = new Dictionary<string, object> { { "type", "disabled" } };
                primary["temperature"] = temperature;
                list.Add(primary);

                if (stream)
                {
                    var fbStream = makeBase(false);
                    fbStream["response_format"] = new Dictionary<string, object> { { "type", "json_object" } };
                    fbStream["thinking"] = new Dictionary<string, object> { { "type", "disabled" } };
                    fbStream["temperature"] = temperature;
                    list.Add(fbStream);
                }

                var fb1 = makeBase(false);
                fb1["thinking"] = new Dictionary<string, object> { { "type", "disabled" } };
                list.Add(fb1);
            }
            else
            {
                primary["temperature"] = temperature;
                list.Add(primary);
            }
            list.Add(makeBase(false));
            return list;
        }

        private static string PayloadCacheKey(string baseUrl, string model, string thinking, bool stream)
        {
            return (baseUrl ?? "") + "|" + (model ?? "") + "|" + (thinking ?? "") + "|" + (stream ? "S" : "N");
        }

        private static int GetStartingPayloadIdx(string cacheKey, int count)
        {
            lock (CacheLock)
            {
                int idx;
                if (GoodPayloadCache.TryGetValue(cacheKey, out idx) && idx >= 0 && idx < count) return idx;
                return 0;
            }
        }

        private static void RememberGoodPayloadIdx(string cacheKey, int idx)
        {
            lock (CacheLock) { GoodPayloadCache[cacheKey] = idx; }
        }

        private static async Task<Dictionary<string, object>> CallJsonStreamAsync(
            AppSettings settings, string system, string user, int maxTokens, string thinking, double temperature,
            CancellationToken ct, Action<string, bool> onDelta)
        {
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
                throw new Exception("还没有填写 DeepSeek API Key，请点击右上角齿轮填写。");
            var u = SettingsStore.LoadUsage();
            if (u.Calls >= settings.DailyCap)
                throw new Exception("已达到今日调用上限（可在设置里调高）。");

            string baseUrl = (settings.BaseUrl ?? "").Trim().TrimEnd('/');
            if (!baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new Exception("API 地址必须以 https:// 开头。");
            string url = baseUrl + "/chat/completions";

            var payloads = BuildPayloads(settings, system, user, maxTokens, thinking, temperature, true);
            string pKey = PayloadCacheKey(baseUrl, settings.Model, thinking, true);
            int payloadIdx = GetStartingPayloadIdx(pKey, payloads.Count);
            Exception lastErr = null;

            for (int attempt = 0; attempt < 5; attempt++)
            {
                var bodyObj = payloads[Math.Min(payloadIdx, payloads.Count - 1)];
                string reqJson = Json.Serialize(bodyObj);
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.Add("Authorization", "Bearer " + settings.ApiKey.Trim());
                        req.Headers.ConnectionClose = false;
                        req.Content = new StringContent(reqJson, Encoding.UTF8, "application/json");
                        using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                        {
                            int code = (int)resp.StatusCode;
                            if (!resp.IsSuccessStatusCode)
                            {
                                string errText = await resp.Content.ReadAsStringAsync();
                                string detail = ExtractServerError(errText);
                                if ((code == 400 || code == 422) && payloadIdx + 1 < payloads.Count)
                                {
                                    payloadIdx++;
                                    lastErr = new Exception("请求参数被拒绝（" + code + "）：" + detail);
                                    continue;
                                }
                                if (code == 429 || code >= 500)
                                {
                                    lastErr = new Exception(code == 429 ? "请求太频繁，请稍后重试。" : "AI 服务繁忙（" + code + "），请稍后重试。");
                                    await Task.Delay(1200 * (attempt + 1), ct);
                                    continue;
                                }
                                if (code == 401) throw new Exception("API Key 无效，请检查设置。");
                                if (code == 402) throw new Exception("DeepSeek 余额不足，请前往 platform.deepseek.com 充值。");
                                throw new Exception("AI 服务错误 " + code + (string.IsNullOrEmpty(detail) ? "" : "：" + detail));
                            }

                            RememberGoodPayloadIdx(pKey, payloadIdx);

                            // 若代理返回非流式 JSON，优雅兜底解析
                            string mediaType = resp.Content.Headers.ContentType != null ? (resp.Content.Headers.ContentType.MediaType ?? "") : "";
                            if (mediaType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                string respText = await resp.Content.ReadAsStringAsync();
                                var parsed = Json.DeserializeObject(respText) as Dictionary<string, object>;
                                if (parsed == null) { lastErr = new Exception("返回数据格式异常。"); continue; }
                                var usage0 = parsed.ContainsKey("usage") ? parsed["usage"] as Dictionary<string, object> : null;
                                SettingsStore.RecordUsage(EstimateCost(settings.Model, usage0));
                                var choices0 = GetList(parsed, "choices");
                                if (choices0.Count == 0) { lastErr = new Exception("AI 返回为空，请重试。"); continue; }
                                var ch0 = choices0[0] as Dictionary<string, object>;
                                var msg0 = ch0 != null && ch0.ContainsKey("message") ? ch0["message"] as Dictionary<string, object> : null;
                                string c0 = GetStr(msg0, "content");
                                return ParseJsonLoose(c0);
                            }

                            var contentSb = new StringBuilder(512);
                            Dictionary<string, object> finalUsage = null;
                            string finishReason = "";

                            using (var stream = await resp.Content.ReadAsStreamAsync())
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                            {
                                string line;
                                while ((line = await reader.ReadLineAsync()) != null)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    if (line.Length == 0) continue;
                                    if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                                    string data = line.Substring(5).Trim();
                                    if (data.Length == 0) continue;
                                    if (data == "[DONE]") break;

                                    Dictionary<string, object> chunk = null;
                                    try { chunk = Json.DeserializeObject(data) as Dictionary<string, object>; }
                                    catch { continue; }
                                    if (chunk == null) continue;

                                    if (chunk.ContainsKey("usage") && chunk["usage"] is Dictionary<string, object>)
                                        finalUsage = (Dictionary<string, object>)chunk["usage"];

                                    var choices = GetList(chunk, "choices");
                                    if (choices.Count == 0) continue;
                                    var ch = choices[0] as Dictionary<string, object>;
                                    if (ch == null) continue;
                                    string fr = GetStr(ch, "finish_reason");
                                    if (!string.IsNullOrEmpty(fr)) finishReason = fr;

                                    var delta = ch.ContainsKey("delta") ? ch["delta"] as Dictionary<string, object> : null;
                                    if (delta == null) continue;

                                    string rc = GetStr(delta, "reasoning_content");
                                    string piece = GetStr(delta, "content");
                                    if (!string.IsNullOrEmpty(piece))
                                    {
                                        contentSb.Append(piece);
                                        if (onDelta != null) onDelta(contentSb.ToString(), false);
                                    }
                                    else if (!string.IsNullOrEmpty(rc) && contentSb.Length == 0)
                                    {
                                        if (onDelta != null) onDelta("", true);
                                    }
                                }
                            }

                            SettingsStore.RecordUsage(EstimateCost(settings.Model, finalUsage));
                            string fullContent = contentSb.ToString();
                            if (string.IsNullOrWhiteSpace(fullContent))
                            {
                                lastErr = new Exception("AI 返回为空，请重试。");
                                continue;
                            }
                            try
                            {
                                return ParseJsonLoose(fullContent);
                            }
                            catch
                            {
                                if (finishReason == "length") throw new Exception("回复过长被截断，请分段改写。");
                                lastErr = new Exception("AI 返回 JSON 格式异常，请重试。");
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    throw new Exception("AI 响应超时，请稍后重试。");
                }
                catch (HttpRequestException)
                {
                    throw new Exception("连不上 AI 服务，请检查网络或代理设置。");
                }
            }
            throw lastErr ?? new Exception("请求失败，请重试。");
        }

        /// <summary>
        /// 实时增量 JSON 解析器：从尚未收尾的流式 JSON 中安全提取已完成或正在生成的版本正文（零依赖、支持所有转义符）
        /// </summary>
        public static RewriteResult ExtractStreamingRewrite(string partialJson, string[] fallbackDirs, string[] fallbackLabels)
        {
            var res = new RewriteResult();
            if (string.IsNullOrEmpty(partialJson)) return res;

            int pos = 0;
            int len = partialJson.Length;
            string curDir = "";
            string curLabel = "";

            while (pos < len)
            {
                int q = partialJson.IndexOf('"', pos);
                if (q < 0) break;
                string key;
                bool keyClosed;
                pos = ReadJsonString(partialJson, q, out key, out keyClosed);
                if (!keyClosed) break;

                int colon = pos;
                while (colon < len && char.IsWhiteSpace(partialJson[colon])) colon++;
                if (colon >= len || partialJson[colon] != ':') continue;
                int valStart = colon + 1;
                while (valStart < len && char.IsWhiteSpace(partialJson[valStart])) valStart++;
                if (valStart >= len) break;

                if (partialJson[valStart] == '"')
                {
                    string val;
                    bool valClosed;
                    pos = ReadJsonString(partialJson, valStart, out val, out valClosed);
                    if (key == "direction" && valClosed) curDir = val.Trim();
                    else if (key == "label" && valClosed) curLabel = val.Trim();
                    else if (key == "text")
                    {
                        int idx = res.Versions.Count;
                        string dId = !string.IsNullOrEmpty(curDir)
                            ? curDir
                            : (fallbackDirs != null && idx < fallbackDirs.Length ? fallbackDirs[idx] : "executive");
                        var dInfo = Directions.FirstOrDefault(x => x.Id == dId) ?? Directions[idx % Directions.Length];
                        string lbl = !string.IsNullOrEmpty(curLabel)
                            ? curLabel
                            : (fallbackLabels != null && idx < fallbackLabels.Length ? fallbackLabels[idx] : dInfo.Label);
                        string cleanTxt = (val ?? "").Replace("\r", "");
                        if (valClosed) cleanTxt = cleanTxt.Trim();
                        if (cleanTxt.Length > 0 || !valClosed)
                        {
                            res.Versions.Add(new RewriteVersion
                            {
                                Direction = dInfo.Id,
                                Label = lbl,
                                Text = cleanTxt,
                                IsStreaming = !valClosed
                            });
                        }
                        if (valClosed) { curDir = ""; curLabel = ""; }
                    }
                }
            }
            return res;
        }

        private static int ReadJsonString(string s, int startQuote, out string value, out bool closed)
        {
            var sb = new StringBuilder();
            int i = startQuote + 1;
            int len = s.Length;
            while (i < len)
            {
                char c = s[i];
                if (c == '"')
                {
                    value = sb.ToString();
                    closed = true;
                    return i + 1;
                }
                if (c == '\\')
                {
                    if (i + 1 >= len) break;
                    char nxt = s[i + 1];
                    if (nxt == '"') { sb.Append('"'); i += 2; }
                    else if (nxt == '\\') { sb.Append('\\'); i += 2; }
                    else if (nxt == '/') { sb.Append('/'); i += 2; }
                    else if (nxt == 'n') { sb.Append('\n'); i += 2; }
                    else if (nxt == 'r') { sb.Append('\r'); i += 2; }
                    else if (nxt == 't') { sb.Append('\t'); i += 2; }
                    else if (nxt == 'b') { sb.Append('\b'); i += 2; }
                    else if (nxt == 'f') { sb.Append('\f'); i += 2; }
                    else if (nxt == 'u')
                    {
                        if (i + 5 >= len) break;
                        int code;
                        if (int.TryParse(s.Substring(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                            sb.Append((char)code);
                        i += 6;
                    }
                    else { sb.Append(nxt); i += 2; }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            value = sb.ToString();
            closed = false;
            return len;
        }

        private static async Task<Dictionary<string, object>> CallJsonAsync(
            AppSettings settings, string system, string user, int maxTokens, string thinking, double temperature, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
                throw new Exception("还没有填写 DeepSeek API Key，请点击右上角齿轮填写。");
            var u = SettingsStore.LoadUsage();
            if (u.Calls >= settings.DailyCap)
                throw new Exception("已达到今日调用上限（可在设置里调高）。");

            string baseUrl = (settings.BaseUrl ?? "").Trim().TrimEnd('/');
            if (!baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new Exception("API 地址必须以 https:// 开头。");
            string url = baseUrl + "/chat/completions";

            var payloads = BuildPayloads(settings, system, user, maxTokens, thinking, temperature, false);
            string pKey = PayloadCacheKey(baseUrl, settings.Model, thinking, false);
            Exception lastErr = null;
            int payloadIdx = GetStartingPayloadIdx(pKey, payloads.Count);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                var bodyObj = payloads[Math.Min(payloadIdx, payloads.Count - 1)];
                string reqJson = Json.Serialize(bodyObj);
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.Add("Authorization", "Bearer " + settings.ApiKey.Trim());
                        req.Headers.ConnectionClose = false;
                        req.Content = new StringContent(reqJson, Encoding.UTF8, "application/json");
                        using (var resp = await Http.SendAsync(req, ct))
                        {
                            string respText = await resp.Content.ReadAsStringAsync();
                            int code = (int)resp.StatusCode;
                            if (!resp.IsSuccessStatusCode)
                            {
                                string detail = ExtractServerError(respText);
                                if ((code == 400 || code == 422) && payloadIdx + 1 < payloads.Count)
                                {
                                    payloadIdx++;
                                    lastErr = new Exception("请求参数被拒绝（" + code + "）：" + detail);
                                    continue;
                                }
                                if (code == 429 || code >= 500)
                                {
                                    lastErr = new Exception(code == 429 ? "请求太频繁，请稍后重试。" : "AI 服务繁忙（" + code + "），请稍后重试。");
                                    await Task.Delay(1200 * (attempt + 1), ct);
                                    continue;
                                }
                                if (code == 401) throw new Exception("API Key 无效，请检查设置。");
                                if (code == 402) throw new Exception("DeepSeek 余额不足，请前往 platform.deepseek.com 充值。");
                                throw new Exception("AI 服务错误 " + code + (string.IsNullOrEmpty(detail) ? "" : "：" + detail));
                            }

                            RememberGoodPayloadIdx(pKey, payloadIdx);

                            var parsed = Json.DeserializeObject(respText) as Dictionary<string, object>;
                            if (parsed == null) { lastErr = new Exception("返回数据格式异常。"); continue; }

                            var usage = parsed.ContainsKey("usage") ? parsed["usage"] as Dictionary<string, object> : null;
                            SettingsStore.RecordUsage(EstimateCost(settings.Model, usage));

                            var choices = GetList(parsed, "choices");
                            if (choices.Count == 0) { lastErr = new Exception("AI 返回为空，请重试。"); continue; }
                            var ch0 = choices[0] as Dictionary<string, object>;
                            var msg = ch0 != null && ch0.ContainsKey("message") ? ch0["message"] as Dictionary<string, object> : null;
                            string content = GetStr(msg, "content");
                            string finish = GetStr(ch0, "finish_reason");
                            if (string.IsNullOrWhiteSpace(content)) { lastErr = new Exception("AI 返回了空内容，请重试。"); continue; }
                            try
                            {
                                return ParseJsonLoose(content);
                            }
                            catch
                            {
                                if (finish == "length") throw new Exception("回复过长被截断，请分段改写。");
                                lastErr = new Exception("AI 返回 JSON 格式异常，请重试。");
                            }
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException();
                    throw new Exception("AI 响应超时，请稍后重试。");
                }
                catch (HttpRequestException)
                {
                    throw new Exception("连不上 AI 服务，请检查网络或代理设置。");
                }
            }
            throw lastErr ?? new Exception("请求失败，请重试。");
        }

        public static Dictionary<string, object> ParseJsonLoose(string content)
        {
            string s = (content ?? "").Trim();
            s = Regex.Replace(s, @"^```(?:json)?\s*", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*```$", "");
            try
            {
                var d = Json.DeserializeObject(s) as Dictionary<string, object>;
                if (d != null) return d;
            }
            catch { }
            int a = s.IndexOf('{');
            int b = s.LastIndexOf('}');
            if (a >= 0 && b > a)
            {
                var d = Json.DeserializeObject(s.Substring(a, b - a + 1)) as Dictionary<string, object>;
                if (d != null) return d;
            }
            throw new Exception("bad_json");
        }

        private static string ExtractServerError(string respText)
        {
            try
            {
                var d = Json.DeserializeObject(respText) as Dictionary<string, object>;
                if (d != null && d.ContainsKey("error"))
                {
                    var err = d["error"] as Dictionary<string, object>;
                    if (err != null) return Clip(GetStr(err, "message"), 120);
                }
            }
            catch { }
            return Clip(respText, 120);
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        private static double GetDouble(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            double v;
            return double.TryParse(d[key].ToString(), out v) ? v : 0;
        }

        private static List<object> GetList(Dictionary<string, object> d, string key)
        {
            var res = new List<object>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return res;
            var enumerable = d[key] as IEnumerable;
            if (enumerable == null || d[key] is string) return res;
            foreach (var item in enumerable) res.Add(item);
            return res;
        }
    }
}
