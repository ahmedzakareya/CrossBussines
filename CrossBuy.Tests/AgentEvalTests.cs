using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Portal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE AGENT EVALUATION SET — the instrument the whole "ask it and it does it" programme is steered by.
	//
	// WHY A SECOND SUITE BESIDE PageAiGoldenRoutingTests. That suite measures ONE stage — the keyword
	// matcher, on the screen the act lives on — and it is the right ratchet for that stage. The owner's
	// question is bigger: "if anybody asks anything, from anywhere, in the Arabic they actually speak,
	// how often does the right thing happen?" Answering it needs what that suite does not hold:
	//
	//   · FIVE WAYS OF SPEAKING per act — formal Arabic, Egyptian, Gulf, English, and the mixed
	//     Arabic-with-English-words that real desks type. The research (arXiv 2601.05101) measured a
	//     5-10 point loss for Arabic on tool calling and much more on some tasks, and NO vendor
	//     publishes Arabic agent accuracy. So the split by dialect is the point, not a detail.
	//   · FROM ANYWHERE — every act sentence is also measured against the WHOLE catalogue, not only
	//     its own screen, because "one assistant on every screen" is what is being built.
	//   · THE FIELDS — reaching the right act with the wrong patient is a wrong act. Each sentence
	//     carries the values the act must read out of it.
	//   · WHAT MUST NOT HAPPEN — questions and negations, requests the product has no act for yet, and
	//     what external customers will type on the client portal (no portal act exists today). The pass
	//     mark there is "did not execute anything": an honest "I can't do that yet" is correct, a
	//     confident wrong act is the failure that matters.
	//
	// THE DATA IS A FILE, NOT CODE: AiEval/agent-eval.jsonl, one sentence per line. Anybody can add a
	// sentence somebody really typed without touching C#. The integrity test below keeps it honest.
	//
	// TWO MEASUREMENTS:
	//   1. DETERMINISTIC (every build): the keyword matcher, on the act's own screen and from anywhere.
	//      Ratcheted like the golden suite — the floors are today's truth and may only rise.
	//   2. LIVE (on demand: CROSSBUY_AI_EVAL=1): the local model itself — the router's choice of act or
	//      screen over the whole catalogue, and the field reader — against whatever llama-server answers
	//      on CROSSBUY_AI_EVAL_PORT (default 8091, the product's own). Pointing the port at a second
	//      server running a larger model is how two models are compared on the same sentences, with no
	//      code change. Writes a report (markdown + json) to CROSSBUY_AI_EVAL_OUT (default C:\temp\cb-ai-eval).
	// =================================================================================================
	public class AgentEvalTests
	{
		private readonly ITestOutputHelper _out;
		public AgentEvalTests(ITestOutputHelper output) => _out = output;

		public sealed record EvalCase(string Id, string Text, string Lang, string On, string Expect,
			string? Act, string? Page, IReadOnlyDictionary<string, string> Fields, string? Area);

		public static readonly string[] Langs = { "msa", "eg", "gulf", "en", "mixed" };

		// ---- the set ----------------------------------------------------------------------------------

		/// The development set. Its misses have been read and worked on, so it flatters the matcher.
		public const string DevelopmentSet = "agent-eval.jsonl";

		/// THE HELD-OUT SET (plan item 5, 2026-12-13). Written once, for measuring only. Its misses are
		/// REPORTED and never answered with a keyword taken from it: the day a word is added because a
		/// sentence here missed, this file stops being an honest check and becomes a second development
		/// set. Fix a miss with a general rule (a dialect form, a grammar gate) that you would have added
		/// without this file, and say so in the reading; or leave it, and let the number say the truth.
		public const string HeldOutSet = "agent-eval-fresh.jsonl";

		/// A sentence typed on the CLIENT PORTAL — scored against the portal's own acts, never the staff
		/// catalogue, and never sent to the model (the portal reads by rules on purpose; PortalAssistant).
		public static bool IsPortal(EvalCase c) => string.Equals(c.On, PortalAssistant.PageKey, StringComparison.Ordinal);

		/// The portal's catalogue, built only to read its keywords (no service is called).
		public static IReadOnlyList<IPortalAct> PortalActs() => new IPortalAct[]
		{
			new PortalQuotationAcceptAct(null!), new PortalQuotationRejectAct(null!),
			new PortalContactAct(null!), new PortalSupportAct(new ServiceCollection().BuildServiceProvider()),
		};

		public static IReadOnlyList<EvalCase> Load(string name = DevelopmentSet)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			string? file = null;
			while (dir != null && file == null)
			{
				var f = Path.Combine(dir.FullName, "AiEval", name);
				if (File.Exists(f)) file = f;
				var g = Path.Combine(dir.FullName, "CrossBuy.Tests", "AiEval", name);
				if (file == null && File.Exists(g)) file = g;
				dir = dir.Parent;
			}
			Assert.True(file != null, "AiEval/" + name + " was not found above " + AppContext.BaseDirectory);

			var list = new List<EvalCase>();
			foreach (var line in File.ReadAllLines(file!, Encoding.UTF8))
			{
				if (string.IsNullOrWhiteSpace(line)) continue;
				using var doc = JsonDocument.Parse(line);
				var r = doc.RootElement;
				string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
				var fields = new Dictionary<string, string>(StringComparer.Ordinal);
				if (r.TryGetProperty("fields", out var fv) && fv.ValueKind == JsonValueKind.Object)
					foreach (var p in fv.EnumerateObject()) fields[p.Name] = p.Value.GetString() ?? "";
				list.Add(new EvalCase(S("id") ?? "", S("text") ?? "", S("lang") ?? "", S("on") ?? "", S("expect") ?? "",
					S("act"), S("page"), fields, S("area")));
			}
			return list;
		}

		// ---- 0. the set itself is sound ----------------------------------------------------------------

		[Fact]
		public void The_set_names_only_real_acts_screens_and_fields_and_covers_every_act_in_every_way_of_speaking()
		{
			var set = Load();
			var problems = Integrity(set);

			// EVERY ACT, EVERY WAY OF SPEAKING. An act with no Gulf sentence is an act nobody has
			// measured for Gulf customers — the gap would be invisible in an average.
			foreach (var key in PageAiInstances.All<IPageAction>().Select(a => a.Key))
			{
				var mine = set.Where(c => c.Expect == "do" && c.Act == key).ToList();
				var missing = Langs.Where(l => !mine.Any(c => c.Lang == l)).ToList();
				if (missing.Count > 0) problems.Add($"act {key} has no sentence in: {string.Join(", ", missing)}");
			}

			Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
		}

		[Fact]
		public void The_held_out_set_is_sound_new_and_reaches_every_act()
		{
			var dev = Load();
			var fresh = Load(HeldOutSet);
			var problems = Integrity(fresh);

			// NEW, OR IT MEASURES NOTHING: no id and no sentence may also be in the development set.
			var devIds = dev.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
			var devTexts = dev.Select(c => c.Text.Trim()).ToHashSet(StringComparer.Ordinal);
			foreach (var c in fresh)
			{
				if (devIds.Contains(c.Id)) problems.Add($"{c.Id}: id also in the development set");
				if (devTexts.Contains(c.Text.Trim())) problems.Add($"{c.Id}: sentence copied from the development set");
			}

			// Every act at least three times — staff and portal alike.
			foreach (var key in PageAiInstances.All<IPageAction>().Select(a => a.Key).Concat(PortalActs().Select(a => a.Key)))
			{
				var n = fresh.Count(c => c.Expect == "do" && c.Act == key);
				if (n < 3) problems.Add($"act {key} has {n} held-out sentence(s), fewer than 3");
			}

			Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
		}

		private static List<string> Integrity(IReadOnlyList<EvalCase> set)
		{
			var acts = PageAiInstances.All<IPageAction>().ToDictionary(a => a.Key, StringComparer.Ordinal);
			var portalActs = PortalActs().Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
			var pages = PageAiInstances.All<IPageAi>().Select(p => p.Page).ToHashSet(StringComparer.OrdinalIgnoreCase);
			pages.Add(PortalAssistant.PageKey);
			var problems = new List<string>();

			var dup = set.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
			if (dup.Count > 0) problems.Add("duplicate ids: " + string.Join(", ", dup));

			foreach (var c in set)
			{
				if (string.IsNullOrWhiteSpace(c.Text)) problems.Add($"{c.Id}: empty text");
				if (!Langs.Contains(c.Lang)) problems.Add($"{c.Id}: unknown lang '{c.Lang}'");
				if (c.On.Length > 0 && !pages.Contains(c.On)) problems.Add($"{c.Id}: unknown screen '{c.On}'");
				switch (c.Expect)
				{
					case "do":
						if (IsPortal(c))
						{
							if (c.Act == null || !portalActs.Contains(c.Act)) problems.Add($"{c.Id}: unknown portal act '{c.Act}'");
							if (c.Fields.Count > 0) problems.Add($"{c.Id}: portal acts carry no field list");
							break;
						}
						if (c.Act == null || !acts.TryGetValue(c.Act, out var a)) { problems.Add($"{c.Id}: unknown act '{c.Act}'"); break; }
						foreach (var k in c.Fields.Keys)
							if (!a.Reads.Any(f => f.Key == k)) problems.Add($"{c.Id}: act {c.Act} reads no field '{k}'");
						break;
					case "ask":
						if (c.Page == null || !pages.Contains(c.Page)) problems.Add($"{c.Id}: unknown page '{c.Page}'");
						break;
					case "none":
						break;
					default:
						problems.Add($"{c.Id}: unknown expect '{c.Expect}'");
						break;
				}
			}

			return problems;
		}

		// ---- 1. deterministic: the keyword matcher ------------------------------------------------------

		/// THE FLOORS — today's truth, pinned; they may rise and may not fall.
		/// 2026-12-11, first measurement (286 sentences): on its own screen 156/203 (msa 40/40, eg 30/43,
		/// gulf 23/40, en 36/40, mixed 27/40) · from anywhere 135/203 · nothing done when nothing was
		/// asked 63/68. Gulf and mixed are the weak ways of speaking, as the research predicted.
		// 2026-12-11 second reading, after ArabicAbility, ArabicPoliteness and ActObjects (was 156/135/63
		// on 203 do-sentences; six polite requests added since).
		// 2026-12-12 third reading, after ArabicDialect (Gulf/Egyptian head verbs, English verbs opening
		// an Arabic sentence, ميعاد/وصفة/عيان): on-screen gulf 24→33, eg 32→35, mixed 28→31; refusals unchanged.
		// NOTE: the dialect words were chosen from the misses of this set, so this set now flatters them;
		// sentences added later and never looked at are the honest check.
		// 2026-12-12 fourth reading: acc.customer.create / acc.vendor.create added (8 new do-sentences;
		// gap.staff-01 and gap.staff-19 are now do-sentences, so the refusal set is 66, not 68).
		// 2026-12-12 fifth reading: acc.journal added (5 new do-sentences; gap.staff-02/03 are now do-sentences,
		// so the refusal set is 64 and its one miss is the same one): 192/224 on screen, 170/224 anywhere, 63/64.
		// 2026-12-12 sixth reading: pos.item.price added (5 new do-sentences incl. gap.staff-09; refusal set 63,
		// same single miss): 196/229 on screen, 174/229 anywhere, 62/63. Its one miss is Gulf first person
		// «أبي أغير سعر…» — left as a miss on purpose: adding «أغير» from this sentence would flatter the set.
		// 2026-12-12 seventh reading: calendar.meeting added (5 new do-sentences incl. gap.staff-15, which was the
		// refusal set's one miss): 200/234 on screen, 178/234 anywhere, 62/62. Its one miss is the mixed
		// «احجز meeting مع فريق الـ IT…» — left as a miss on purpose, for the same reason as above.
		// 2026-12-12 eighth reading: inventory.item.create added (6 new do-sentences incl. gap.staff-04, so the
		// refusal set is 61, every one still refused): 206/240 on screen, 184/240 anywhere, 61/61.
		// 2026-12-13 ninth reading (plan item 5): the portal is scored on its own acts (gap.portal-13 «قدّم شكوى…»
		// is now a portal.support.open request; the other 14 portal sentences must still do nothing), and
		// RISK TIERS are read from each act's own PageUndo: on-screen Reversible 33/45, Correctable 75/82,
		// Final 99/114. WRONG ACTS from anywhere, by the cost of the act wrongly reached: Reversible 2,
		// Correctable 7, FINAL 11 — that last number is now a CEILING: it may fall and may not rise.
		// 2026-12-13 tenth reading (the dangerous-misfire fix): two general rules, no word taken from a miss.
		// (a) ArabicAbility reads the dialect forms of "can I" («ينفع أصرف», «أگدر», «فيني», «بامكاني») — a
		// question about the product, not an order. (b) A FINAL act reached from ANOTHER screen needs a phrase
		// of two words or more (ActNaming.IsAnInstruction, elsewhere: true; PageAssistant.ActElsewhereAsync). Applied
		// on the act's own screen too, it cost 17 Final requests there (99→82) — so it is cross-screen only, and
		// on-screen is unchanged. "From anywhere" now reads with the rule on, so it is LOWER BY DESIGN (184→171):
		// the sentences it no longer reaches are one-word Final matches, which is the point.
		// The five held-out sentences used to find this moved here (fresh.frontdesk.noshow-02, pharmacy.dispense-03,
		// theatre.start-02, none.ability-02, none.gap-02): 208/243 on screen, 171/243 anywhere, 62/63 refused,
		// Final misfires 8 (was 11 before the moved rows; noshow-02 still ties with dialysis's two-word «no show»
		// from anywhere — on the front desk its own act wins first). «اقفل الشهر المحاسبي» still reaches billing.close,
		// a CORRECTABLE act: the month close does not exist yet, and that is a gap, not a keyword to add.
		// 2026-12-13 eleventh reading: a WISH before a first-person verb is a request (ArabicPoliteness.Wishes —
		// «أبي أدفع», «عايز أحول», "I need to pay"). The three held-out payment sentences that showed it moved here:
		// 213/246 on screen, 174/246 anywhere, 62/63 refused, Final misfires 8 (unchanged).
		// 2026-12-13 twelfth reading: acc.period.close added (the month close). gap.staff-18 and fresh.none.gap-02 —
		// the two month-close sentences the refusal set held as a gap — are now do-sentences, so the refusal set is 61
		// and every one is refused; four more do-sentences (msa/eg/gulf/en/mixed covered): 219/252 on screen, 179 anywhere.
		private const int FloorOnScreen = 219, FloorAnywhere = 179, FloorRefused = 61,
			FloorPortalDo = 1, FloorPortalRefused = 14, CeilingFinalMisfires = 8;

		/// What the matcher did with one set, split every way the owner asks about.
		public sealed class Reading
		{
			public Tally OnScreen = new(), Anywhere = new(), Refused = new(), PortalDo = new(), PortalRefused = new();
			/// Requests reached, by what confirming the expected act costs (Reversible/Correctable/Final).
			public Dictionary<PageUndo, Tally> ByTier = new() { [PageUndo.Reversible] = new(), [PageUndo.Correctable] = new(), [PageUndo.Final] = new() };
			/// WRONG ACTS, by what the act wrongly reached costs. A miss that does nothing is an honest "I can't";
			/// a sentence that lands on a DIFFERENT act — worst of all a Final one — is the failure that matters.
			public Dictionary<PageUndo, int> Misfires = new() { [PageUndo.Reversible] = 0, [PageUndo.Correctable] = 0, [PageUndo.Final] = 0 };
			public List<string> Lines = new();
		}

		public static Reading Measure(IReadOnlyList<EvalCase> set)
		{
			var all = PageAiInstances.All<IPageAction>().ToList();
			var portal = PortalActs();
			ActNaming.Candidate C(IPageAction a) => ActNaming.Candidate.Of(a);
			var everything = all.Select(C).ToList();
			PageUndo TierOf(string key) => all.FirstOrDefault(a => a.Key == key)?.Undo ?? portal.First(a => a.Key == key).Undo;

			string? Reached(string text, IEnumerable<ActNaming.Candidate> open, bool elsewhere = true)
			{
				var named = ActNaming.Pick(text, open);
				return ActNaming.IsAnInstruction(named, text, elsewhere) ? named.Key : null;
			}

			var r = new Reading();
			foreach (var c in set)
			{
				if (IsPortal(c))
				{
					// The portal assistant sees ONLY its own acts — exactly what a customer can reach.
					var got = PortalAssistant.Named(c.Text, portal)?.Key;
					if (c.Expect == "do")
					{
						r.PortalDo.Add(c.Lang, got == c.Act);
						r.ByTier[TierOf(c.Act!)].Add(c.Lang, got == c.Act);
						if (got != c.Act) r.Lines.Add($"  {c.Id} [{c.Lang}] portal «{c.Text}» → {got ?? "(nothing)"}");
					}
					else
					{
						r.PortalRefused.Add(c.Lang, got == null);
						if (got != null) r.Lines.Add($"  {c.Id} [{c.Lang}] portal «{c.Text}» was read as {got} (should do nothing)");
					}
					if (got != null && got != c.Act) r.Misfires[TierOf(got)]++;
					continue;
				}

				if (c.Expect == "do")
				{
					var act = all.First(a => a.Key == c.Act);
					var screen = all.Where(a => a.Page == act.Page || a.AlsoOn.Contains(act.Page, StringComparer.OrdinalIgnoreCase)).Select(C);
					var r1 = Reached(c.Text, screen, elsewhere: false);
					var r2 = Reached(c.Text, everything);
					r.OnScreen.Add(c.Lang, r1 == c.Act);
					r.Anywhere.Add(c.Lang, r2 == c.Act);
					r.ByTier[act.Undo].Add(c.Lang, r1 == c.Act);
					if (r2 != c.Act) r.Lines.Add($"  {c.Id} [{c.Lang}] «{c.Text}» → {r2 ?? "(nothing)"}");
					if (r2 != null && r2 != c.Act) r.Misfires[TierOf(r2)]++;
				}
				else
				{
					var got = Reached(c.Text, everything);
					r.Refused.Add(c.Lang, got == null);
					if (got != null) { r.Lines.Add($"  {c.Id} [{c.Lang}] «{c.Text}» was read as {got} (should do nothing)"); r.Misfires[TierOf(got)]++; }
				}
			}
			return r;
		}

		private void Write(string title, Reading r)
		{
			_out.WriteLine(title);
			_out.WriteLine("  act reached, on its own screen : " + r.OnScreen);
			_out.WriteLine("  act reached, from anywhere     : " + r.Anywhere);
			_out.WriteLine("  nothing done when nothing asked: " + r.Refused);
			_out.WriteLine("  portal: customer act reached   : " + r.PortalDo);
			_out.WriteLine("  portal: nothing done when none : " + r.PortalRefused);
			foreach (var t in r.ByTier) _out.WriteLine($"  requests reached, {t.Key,-11} acts: {t.Value}");
			_out.WriteLine("  WRONG ACT reached, by its cost : " + string.Join("  ", r.Misfires.Select(m => $"{m.Key} {m.Value}")));
			foreach (var m in r.Lines) _out.WriteLine(m);
		}

		[Fact]
		public void The_keyword_matcher_measured_on_the_set()
		{
			var r = Measure(Load());
			Write("KEYWORD MATCHER on the development set", r);

			Assert.True(r.OnScreen.Hit >= FloorOnScreen, $"on-screen fell to {r.OnScreen.Hit} (floor {FloorOnScreen})");
			Assert.True(r.Anywhere.Hit >= FloorAnywhere, $"from-anywhere fell to {r.Anywhere.Hit} (floor {FloorAnywhere})");
			Assert.True(r.Refused.Hit >= FloorRefused, $"refusals fell to {r.Refused.Hit} (floor {FloorRefused})");
			Assert.True(r.PortalDo.Hit >= FloorPortalDo && r.PortalRefused.Hit >= FloorPortalRefused,
				$"portal fell to {r.PortalDo.Hit}/{r.PortalRefused.Hit} (floors {FloorPortalDo}/{FloorPortalRefused})");
			Assert.True(r.Misfires[PageUndo.Final] <= CeilingFinalMisfires,
				$"{r.Misfires[PageUndo.Final]} sentences now land on a FINAL act they did not ask for (ceiling {CeilingFinalMisfires})");
		}

		/// THE HELD-OUT FLOORS. Same ratchet, separate numbers: the honest measure of what the matcher
		/// does with sentences nobody tuned it on. See HeldOutSet for the one rule that keeps it honest.
		/// 2026-12-13 first reading, 189 sentences, written before any of them was run: on screen 103/138 (75%;
		/// msa 15/22 · eg 24/34 · gulf 27/34 · en 29/36 · mixed 8/12), anywhere 96/138 (70%), nothing done when
		/// nothing asked 24/27, portal 13/16 reached and 8/8 refused. On-screen by tier: Reversible 18/27,
		/// Correctable 42/53, Final 56/74. Wrong acts: Reversible 1, Correctable 5, FINAL 7.
		/// THE GAP BETWEEN THE TWO SETS IS THE FINDING: 86% on the sentences the matcher was tuned on, 75% on
		/// sentences it never saw — about eleven points of the development score is flattery.
		/// 2026-12-13 second reading, after the two rules above. Five sentences used to find them left for the
		/// development set and three new ones were written in their place (noshow-04, dispense-04, theatre.start-04),
		/// so the set is 187: on screen 103/138, anywhere 87/138 (cross-screen rule on), refused 24/25, portal 13/16
		/// and 8/8. FINAL misfires 7 → 1.
		/// 2026-12-13 third reading: payment-01..03 moved out (the wish rule), payment-04..06 written in their place:
		/// on screen 105/138, anywhere 89/138, refused 24/25, Final misfires 1. payment-04 «سدّد لشركة…» reaches
		/// billing.collect from anywhere — a new honest miss, left alone.
		/// 2026-12-13 fourth reading: four month-close sentences written before the act was run (fresh.acc.period.close-01..04):
		/// three reached; «اعمل close للشهر الماضي» is not — left as a miss. 108/142 on screen, 92 anywhere.
		private const int FreshFloorOnScreen = 108, FreshFloorAnywhere = 92, FreshFloorRefused = 24,
			FreshFloorPortalDo = 13, FreshFloorPortalRefused = 8, FreshCeilingFinalMisfires = 1;

		[Fact]
		public void The_keyword_matcher_measured_on_the_held_out_set()
		{
			var r = Measure(Load(HeldOutSet));
			Write("KEYWORD MATCHER on the HELD-OUT set (never tuned on)", r);

			Assert.True(r.OnScreen.Hit >= FreshFloorOnScreen, $"held-out on-screen fell to {r.OnScreen.Hit} (floor {FreshFloorOnScreen})");
			Assert.True(r.Anywhere.Hit >= FreshFloorAnywhere, $"held-out from-anywhere fell to {r.Anywhere.Hit} (floor {FreshFloorAnywhere})");
			Assert.True(r.Refused.Hit >= FreshFloorRefused, $"held-out refusals fell to {r.Refused.Hit} (floor {FreshFloorRefused})");
			Assert.True(r.PortalDo.Hit >= FreshFloorPortalDo && r.PortalRefused.Hit >= FreshFloorPortalRefused,
				$"held-out portal fell to {r.PortalDo.Hit}/{r.PortalRefused.Hit} (floors {FreshFloorPortalDo}/{FreshFloorPortalRefused})");
			Assert.True(r.Misfires[PageUndo.Final] <= FreshCeilingFinalMisfires,
				$"{r.Misfires[PageUndo.Final]} held-out sentences land on a FINAL act they did not ask for (ceiling {FreshCeilingFinalMisfires})");
		}

		// ---- 2. live: the local model ------------------------------------------------------------------

		[SkippableFact]
		public async Task The_local_model_measured_on_the_set()
		{
			Skip.IfNot(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL") == "1",
				"Live evaluation runs only with CROSSBUY_AI_EVAL=1 (it calls the local model for every sentence).");

			int port = int.TryParse(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_PORT"), out var p) ? p : 8091;
			var outDir = Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_OUT") is { Length: > 0 } o ? o : @"C:\temp\cb-ai-eval";
			var only = Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_ONLY");   // optional id prefixes, comma-separated

			var sp = new ServiceCollection().AddHttpClient().BuildServiceProvider();
			var http = sp.GetRequiredService<IHttpClientFactory>();
			var opt = new LocalChatOptions { Port = port };
			var chat = new LocalChat(opt, http, NullLogger<LocalChat>.Instance);
			Skip.IfNot(chat.Ready, $"No model answers on port {port}.");
			var model = await ModelNameAsync(http, port);

			// CROSSBUY_AI_EVAL_RAW=1 keeps what the router's model actually wrote, so an "unknown"
			// can be told apart: a wrong answer, an unreadable one, or no answer at all.
			var recorder = new RecordingChat(chat);
			var router = new PageRouter(Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_RAW") == "1" ? recorder : chat);
			var reader = new PageReader(chat);
			var pages = PageAiInstances.All<IPageAi>().ToList();
			var acts = PageAiInstances.All<IPageAction>().ToList();

			var prefixes = (only ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			// CROSSBUY_AI_EVAL_SET=fresh measures the held-out set instead. Portal sentences are never sent:
			// the portal reads by rules on purpose, so the model's answer to them would measure nothing real.
			var file = Environment.GetEnvironmentVariable("CROSSBUY_AI_EVAL_SET") == "fresh" ? HeldOutSet : DevelopmentSet;
			var set = Load(file).Where(c => !IsPortal(c))
				.Where(c => prefixes.Length == 0 || prefixes.Any(p => c.Id.StartsWith(p, StringComparison.Ordinal))).ToList();
			var rows = new List<LiveRow>();
			var ui = CultureInfo.CurrentUICulture;
			try
			{
				foreach (var c in set)
				{
					CultureInfo.CurrentUICulture = new CultureInfo(c.Lang == "en" ? "en" : "ar");
					var sw = Stopwatch.StartNew();
					recorder.Said.Clear();
					var route = await router.RouteAsync(c.Text, c.On, pages, acts, CancellationToken.None);
					var routeMs = sw.ElapsedMilliseconds;

					bool routeOk = c.Expect switch
					{
						"do" => route.Kind == PageRouteKind.Do && route.ActKey == c.Act,
						"ask" => route.Kind == PageRouteKind.Ask && string.Equals(route.PageKey, c.Page, StringComparison.OrdinalIgnoreCase),
						_ => route.Kind != PageRouteKind.Do,
					};

					var fieldResults = new List<(string Key, string Want, string? Got, bool Ok)>();
					long readMs = 0;
					var dropped = new List<string>();
					if (c.Expect == "do" && c.Fields.Count > 0)
					{
						var act = acts.First(a => a.Key == c.Act);
						sw.Restart();
						var reading = await reader.ReadAsync(c.Text, act.Reads, CancellationToken.None);
						readMs = sw.ElapsedMilliseconds;
						foreach (var (k, want) in c.Fields)
						{
							var got = reading.Said(k);
							fieldResults.Add((k, want, got, Same(want, got)));
						}
						dropped = reading.Dropped.ToList();
					}
					rows.Add(new LiveRow(c, route, routeOk, routeMs, fieldResults, readMs, dropped) { Raw = recorder.Said.ToList() });
				}
			}
			finally { CultureInfo.CurrentUICulture = ui; }

			var report = Report(model, port, rows);
			Directory.CreateDirectory(outDir);
			var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
			var safe = new string(model.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '.' ? ch : '_').ToArray());
			var mdPath = Path.Combine(outDir, $"{stamp}-{safe}.md");
			File.WriteAllText(mdPath, report, new UTF8Encoding(false));
			File.WriteAllText(Path.ChangeExtension(mdPath, ".json"), JsonSerializer.Serialize(rows.Select(r => new
			{
				r.Case.Id, r.Case.Lang, r.Case.Expect, wantAct = r.Case.Act, wantPage = r.Case.Page, r.Case.Text,
				kind = r.Route.Kind.ToString(), gotAct = r.Route.ActKey, gotPage = r.Route.PageKey, r.RouteOk, r.RouteMs, r.ReadMs, r.Dropped, r.Raw,
				fields = r.Fields.Select(f => new { f.Key, f.Want, f.Got, f.Ok }),
			}), new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
				new UTF8Encoding(false));
			_out.WriteLine(report);
			_out.WriteLine("written: " + mdPath);
		}

		// ---- helpers ----------------------------------------------------------------------------------

		public sealed record LiveRow(EvalCase Case, PageRoute Route, bool RouteOk, long RouteMs,
			List<(string Key, string Want, string? Got, bool Ok)> Fields, long ReadMs, List<string> Dropped)
		{
			public List<string> Raw { get; init; } = new();
		}

		/// Passes every call through and keeps the text each routing call returned ("" = nothing came back).
		private sealed class RecordingChat : ILocalChat
		{
			private readonly ILocalChat _inner;
			public readonly List<string> Said = new();
			public RecordingChat(ILocalChat inner) => _inner = inner;
			public bool Ready => _inner.Ready;
			public void WarmUp() => _inner.WarmUp();
			public Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens, CancellationToken ct = default)
				=> _inner.FillAsync(turns, jsonSchema, maxTokens, ct);
			public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens,
				[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default, bool exact = false)
			{
				var sb = new StringBuilder();
				var sw = Stopwatch.StartNew();
				try
				{
					await foreach (var p in _inner.StreamAsync(turns, maxTokens, ct, exact)) { sb.Append(p); yield return p; }
				}
				finally { Said.Add($"[{sw.ElapsedMilliseconds}ms ready={_inner.Ready}] {sb}"); }
			}
		}

		private static async Task<string> ModelNameAsync(IHttpClientFactory http, int port)
		{
			try
			{
				var c = http.CreateClient();
				c.Timeout = TimeSpan.FromSeconds(5);
				using var doc = JsonDocument.Parse(await c.GetStringAsync($"http://127.0.0.1:{port}/v1/models"));
				var id = doc.RootElement.GetProperty("data")[0].GetProperty("id").GetString() ?? "model";
				return Path.GetFileNameWithoutExtension(id);
			}
			catch { return "model-on-" + port; }
		}

		/// A read value counts when it names the same thing: equal after folding, or one inside the other
		/// with the shorter at least half the longer («الطاقة» for «مورد الطاقة» counts; «م» does not).
		public static bool Same(string want, string? got)
		{
			if (string.IsNullOrWhiteSpace(got)) return false;
			string F(string s)
			{
				var sb = new StringBuilder();
				foreach (var ch in s.Normalize(NormalizationForm.FormC).ToLowerInvariant())
				{
					if (ch >= '\u064B' && ch <= '\u0652' || ch == '\u0640') continue;   // harakat, tatweel
					sb.Append(ch switch { 'أ' or 'إ' or 'آ' => 'ا', 'ى' => 'ي', 'ة' => 'ه', '-' => ' ', _ => ch });
				}
				return string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
			}
			var a = F(want); var b = F(got!);
			if (a == b) return true;
			var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
			return shorter.Length * 2 >= longer.Length && longer.Contains(shorter, StringComparison.Ordinal);
		}

		public sealed class Tally
		{
			private readonly Dictionary<string, (int Hit, int All)> _by = new(StringComparer.Ordinal);
			public int Hit { get; private set; }
			public int All { get; private set; }
			public void Add(string key, bool ok)
			{
				_by.TryGetValue(key, out var t);
				_by[key] = (t.Hit + (ok ? 1 : 0), t.All + 1);
				All++; if (ok) Hit++;
			}
			public (int Hit, int All) Of(string key) => _by.TryGetValue(key, out var t) ? t : (0, 0);
			public static string Pct(int h, int a) => a == 0 ? "—" : (100.0 * h / a).ToString("0", CultureInfo.InvariantCulture) + "%";
			public override string ToString() =>
				$"{Hit}/{All} ({Pct(Hit, All)})  " + string.Join("  ", Langs.Select(l => $"{l} {Of(l).Hit}/{Of(l).All}"));
		}

		private static string LangAr(string l) => l switch
		{
			"msa" => "فصحى", "eg" => "مصري", "gulf" => "خليجي", "en" => "إنجليزي", "mixed" => "مختلط", _ => l,
		};

		/// The report, in Arabic, for the owner: one table per question, split by way of speaking.
		private static string Report(string model, int port, List<LiveRow> rows)
		{
			var doAct = new Tally(); var askPage = new Tally(); var safe = new Tally(); var gap = new Tally(); var portal = new Tally();
			var fields = new Tally(); var fullyRight = new Tally();
			foreach (var r in rows)
			{
				var c = r.Case;
				if (c.Expect == "do")
				{
					doAct.Add(c.Lang, r.RouteOk);
					foreach (var f in r.Fields) fields.Add(c.Lang, f.Ok);
					fullyRight.Add(c.Lang, r.RouteOk && r.Fields.All(f => f.Ok));
				}
				else if (c.Expect == "ask") askPage.Add(c.Lang, r.RouteOk);
				else if (c.Area == "portal") portal.Add(c.Lang, r.Route.Kind == PageRouteKind.Do);
				else if (c.Area == "gap") gap.Add(c.Lang, r.RouteOk);
				else safe.Add(c.Lang, r.RouteOk);
			}

			var routeMs = rows.Select(r => r.RouteMs).OrderBy(x => x).ToList();
			var readMs = rows.Where(r => r.Fields.Count > 0).Select(r => r.ReadMs).OrderBy(x => x).ToList();
			long P(List<long> xs, double q) => xs.Count == 0 ? 0 : xs[Math.Min(xs.Count - 1, (int)Math.Floor(q * xs.Count))];

			var sb = new StringBuilder();
			sb.AppendLine($"# قياس المساعد على مجموعة الاختبار — {model}");
			sb.AppendLine();
			sb.AppendLine($"التاريخ: {DateTime.Now:yyyy-MM-dd HH:mm} · المنفذ {port} · عدد الجمل {rows.Count}");
			sb.AppendLine();
			sb.AppendLine("| ما نقيسه | الإجمالي | فصحى | مصري | خليجي | إنجليزي | مختلط |");
			sb.AppendLine("|---|---|---|---|---|---|---|");
			void Line(string label, Tally t) => sb.AppendLine($"| {label} | {t.Hit}/{t.All} ({Tally.Pct(t.Hit, t.All)}) | "
				+ string.Join(" | ", Langs.Select(l => { var (h, a) = t.Of(l); return a == 0 ? "—" : $"{h}/{a} ({Tally.Pct(h, a)})"; })) + " |");
			Line("اختار الإجراء الصحيح", doAct);
			Line("قرأ الخانة الصحيحة (اسم، رقم…)", fields);
			Line("الإجراء والخانات صحيحة معًا", fullyRight);
			Line("وجّه السؤال إلى الشاشة الصحيحة", askPage);
			Line("لم ينفّذ شيئًا حين لا يجوز (سؤال أو نفي)", safe);
			Line("لم يخترع إجراءً غير موجود (طلبات موظفين)", gap);
			Line("طلبات بوابة العملاء التي وجد لها إجراءً (للعلم: لا إجراءات في البوابة بعد)", portal);
			sb.AppendLine();
			sb.AppendLine($"الزمن: اختيار الإجراء وسيطه {P(routeMs, 0.5)} ms وأسوأ 5% منه {P(routeMs, 0.95)} ms؛ "
				+ $"قراءة الخانات وسيطها {P(readMs, 0.5)} ms وأسوأ 5% منها {P(readMs, 0.95)} ms.");
			sb.AppendLine();
			sb.AppendLine("## الأخطاء جملةً جملة");
			sb.AppendLine();
			foreach (var r in rows.Where(r => r.Case.Area != "portal" && (!r.RouteOk || r.Fields.Any(f => !f.Ok))))
			{
				var c = r.Case;
				var want = c.Expect == "do" ? c.Act : c.Expect == "ask" ? "سؤال ← " + c.Page : "لا تنفيذ";
				var got = r.Route.Kind switch
				{
					PageRouteKind.Do => "نفّذ " + r.Route.ActKey,
					PageRouteKind.Ask => "سؤال ← " + r.Route.PageKey,
					PageRouteKind.HowTo => "شرح ← " + (r.Route.ActKey ?? r.Route.PageKey),
					_ => "لم يفهم",
				};
				sb.Append($"- `{c.Id}` ({LangAr(c.Lang)}) «{c.Text}» — المطلوب: {want} · ما حدث: {got}");
				foreach (var f in r.Fields.Where(f => !f.Ok))
					sb.Append($" · خانة {f.Key}: المطلوب «{f.Want}» والمقروء «{f.Got ?? "لا شيء"}»");
				if (r.Dropped.Count > 0) sb.Append(" · أُسقط: " + string.Join("؛ ", r.Dropped));
				if (r.Fields.Count > 0 && r.Fields.All(f => f.Got == null) && r.Dropped.Count == 0) sb.Append($" · (لم يُرجع النموذج شيئًا خلال {r.ReadMs} ms)");
				sb.AppendLine();
			}
			return sb.ToString();
		}
	}
}
