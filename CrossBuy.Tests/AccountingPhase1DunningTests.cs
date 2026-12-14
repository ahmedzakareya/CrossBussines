using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Reporting;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 14: payment reminders by aging stage.
	// No database of any kind is opened here (owner policy). The rules are pure functions; the reads and the automatic
	// switch run against the real SQL Server provider whose connection is never opened: a command interceptor answers each
	// query with the rows a test gives it (or none), so every query is translated exactly as it would be on the server.
	// Sending itself (outbox, letters, the per-customer lock) was proved end to end on the local database.
	public class AccountingPhase1DunningTests
	{
		private static readonly DateTime Today = new(2026, 12, 14);

		// ------------------------------------------------------------ the aging refactor changes nothing

		// HEAD's AgingEngine.Age before item 14, VERBATIM (only its name changed). Item 14 split it into OpenItems (rules 1-3)
		// and Age (rule 4) so reminders and the aging read one computation; this keeps the old one to compare against.
		private static List<AgingRow> OldAge(IEnumerable<(int Id, string Name)> parties, IEnumerable<AgingEngine.Invoice> invoices, IEnumerable<AgingEngine.Credit> credits, DateTime asOf)
		{
			var day = asOf.Date;
			var byParty = invoices.Where(i => i.Date.Date <= day).GroupBy(i => i.PartyId).ToDictionary(g => g.Key, g => g.ToList());
			var creditsByParty = credits.Where(c => c.Date.Date <= day && c.Amount != 0).GroupBy(c => c.PartyId).ToDictionary(g => g.Key, g => g.ToList());

			var rows = new List<AgingRow>();
			foreach (var (id, name) in parties)
			{
				if (!byParty.TryGetValue(id, out var invs)) continue;
				var open = invs.ToDictionary(i => i.Id, i => i.Amount);
				decimal pool = 0;

				foreach (var c in creditsByParty.GetValueOrDefault(id) ?? new())
				{
					if (c.InvoiceId is int target && open.TryGetValue(target, out var left) && left > 0)
					{
						var used = Math.Min(left, c.Amount);
						open[target] = left - used;
						pool += c.Amount - used;   // an over-allocation spills into the pool, never vanishes
					}
					else pool += c.Amount;
				}

				foreach (var inv in invs.OrderBy(i => i.Due).ThenBy(i => i.Date).ThenBy(i => i.Id))
				{
					if (pool <= 0) break;
					var left = open[inv.Id];
					if (left <= 0) continue;
					var used = Math.Min(left, pool);
					open[inv.Id] = left - used;
					pool -= used;
				}

				var row = new AgingRow { PartyId = id, Name = name };
				foreach (var inv in invs)
				{
					var amt = open[inv.Id];
					if (amt <= 0) continue;
					var late = (day - inv.Due.Date).Days;
					if (late <= 30) row.Current += amt;
					else if (late <= 60) row.D30 += amt;
					else if (late <= 90) row.D60 += amt;
					else row.D90 += amt;
				}
				if (row.Total > 0) rows.Add(row);
			}
			return rows.OrderByDescending(r => r.Total).ToList();
		}

		private static (List<(int, string)> Parties, List<AgingEngine.Invoice> Invoices, List<AgingEngine.Credit> Credits, DateTime AsOf) Dataset(Random r)
		{
			var asOf = Today.AddDays(-r.Next(0, 400)).AddHours(r.Next(0, 24));
			var partyIds = Enumerable.Range(1, r.Next(1, 7)).Select(i => i * 10 + r.Next(0, 3)).Distinct().ToList();
			var parties = partyIds.Select(id => (id, "P" + id)).ToList();
			if (r.Next(5) == 0) parties.Add(parties[0]);                       // a party listed twice
			var invoices = new List<AgingEngine.Invoice>();
			var nextId = r.Next(1, 50);
			foreach (var p in partyIds.Append(999))                             // 999: invoices of a party not listed
				for (var k = r.Next(0, 9); k > 0; k--)
				{
					var date = asOf.AddDays(-r.Next(-20, 200)).AddMinutes(r.Next(0, 1440));   // some after the day
					var due = date.Date.AddDays(r.Next(4) == 0 ? 0 : r.Next(0, 91));
					var amt = r.Next(6) == 0 ? 0m : Math.Round((decimal)r.NextDouble() * 900m + 0.001m, 3);
					invoices.Add(new(nextId++, p, date, due, amt));
				}
			var credits = new List<AgingEngine.Credit>();
			foreach (var p in partyIds.Append(998))                             // 998: credits of a party with no invoice
				for (var k = r.Next(0, 7); k > 0; k--)
				{
					var mine = invoices.Where(i => i.PartyId == p).ToList();
					int? target = mine.Count > 0 && r.Next(3) > 0 ? mine[r.Next(mine.Count)].Id : r.Next(6) == 0 ? 77777 : null;
					var amt = Math.Round((decimal)r.NextDouble() * 700m, 3) * (r.Next(12) == 0 ? -1 : 1);   // a reversal now and then
					if (r.Next(10) == 0) amt = 0m;
					credits.Add(new(p, asOf.AddDays(-r.Next(-15, 220)), amt, target));
				}
			return (parties, invoices, credits, asOf);
		}

		[Fact]
		public void The_split_aging_gives_exactly_the_old_aging_on_thousands_of_generated_ledgers()
		{
			// owner condition 2 for item 14: prove the refactor changes nothing. Same parties, same order, same four buckets
			// to the last fils, on 4000 generated ledgers that include future-dated documents, a party listed twice, credits
			// tied to a missing invoice, over-allocations, reversals, zero amounts and invoices of unlisted parties.
			var r = new Random(20261214);
			var compared = 0;
			for (var n = 0; n < 4000; n++)
			{
				var (parties, invoices, credits, asOf) = Dataset(r);
				var before = OldAge(parties, invoices, credits, asOf);
				var after = AgingEngine.Age(parties, invoices, credits, asOf);
				Assert.Equal(before.Select(x => (x.PartyId, x.Name, x.Current, x.D30, x.D60, x.D90)), after.Select(x => (x.PartyId, x.Name, x.Current, x.D30, x.D60, x.D90)));
				compared += before.Count;
			}
			Assert.True(compared > 4000, compared.ToString());   // the generator really produced rows to compare
		}

		[Fact]
		public void A_reminder_s_open_invoices_add_up_to_the_customer_s_aging_total()
		{
			var r = new Random(14);
			for (var n = 0; n < 1000; n++)
			{
				var (parties, invoices, credits, asOf) = Dataset(r);
				var items = AgingEngine.OpenItems(invoices, credits, asOf);
				Assert.All(items, i => Assert.True(i.Open > 0 && i.Date.Date <= asOf.Date));
				foreach (var row in AgingEngine.Age(parties.Distinct(), invoices, credits, asOf))
					Assert.Equal(row.Total, items.Where(i => i.PartyId == row.PartyId).Sum(i => i.Open));
			}
		}

		[Fact]
		public void A_receipt_tied_to_an_invoice_settles_that_invoice_and_the_rest_goes_oldest_due_first()
		{
			var inv = new List<AgingEngine.Invoice> { new(1, 7, Today.AddDays(-90), Today.AddDays(-60), 100m), new(2, 7, Today.AddDays(-50), Today.AddDays(-20), 100m), new(3, 7, Today.AddDays(-10), Today.AddDays(20), 100m) };
			var cr = new List<AgingEngine.Credit> { new(7, Today.AddDays(-5), 130m, 3), new(7, Today.AddDays(-4), 40m, null) };
			var open = AgingEngine.OpenItems(inv, cr, Today);
			// invoice 3 is paid by its own receipt; the 30 it did not need and the 40 unallocated settle invoice 1 (oldest due)
			Assert.Equal(new[] { (1, 30m), (2, 100m) }, open.OrderBy(i => i.InvoiceId).Select(i => (i.InvoiceId, i.Open)));
		}

		// ------------------------------------------------------------ the stage and the decision

		private static DunningLevel L(int seq, int days, int repeat = 0, bool active = true) => new() { ID = seq * 11, Seq = seq, DaysOverdue = days, RepeatDays = repeat, IsActive = active, SendEmail = true };

		[Fact]
		public void A_customer_gets_the_highest_active_stage_their_oldest_invoice_has_reached()
		{
			var levels = new[] { L(1, 1), L(2, 30, 14), L(3, 60, 7, active: false), L(4, 45) };
			Assert.Null(DunningService.PickLevel(levels, 0));
			Assert.Equal(1, DunningService.PickLevel(levels, 1)!.Seq);
			Assert.Equal(1, DunningService.PickLevel(levels, 29)!.Seq);
			Assert.Equal(2, DunningService.PickLevel(levels, 30)!.Seq);
			Assert.Equal(4, DunningService.PickLevel(levels, 45)!.Seq);
			Assert.Equal(4, DunningService.PickLevel(levels, 400)!.Seq);   // the stopped 60-day stage is skipped
		}

		[Fact]
		public void A_reminder_from_an_earlier_settled_episode_does_not_count()
		{
			var last = new DunningLastSent(3, Today.AddDays(-100));
			Assert.Null(DunningService.InEpisode(last, Today.AddDays(-40)));
			Assert.Same(last, DunningService.InEpisode(last, Today.AddDays(-100)));
			Assert.Null(DunningService.InEpisode(null, Today));
		}

		[Theory]
		// onHold, belowMin, level, canEmail, canSms, last seq, last days ago, expected, next
		[InlineData(true, true, true, true, true, 0, 0, "OnHold", null)]
		[InlineData(false, true, true, true, true, 0, 0, "BelowMinimum", null)]
		[InlineData(false, false, false, true, true, 0, 0, "NoLevel", null)]
		[InlineData(false, false, true, false, false, 0, 0, "NoContact", null)]
		[InlineData(false, false, true, true, false, 0, 0, "Due", null)]          // never reminded
		[InlineData(false, false, true, false, true, 1, 3, "Due", null)]          // reminded at a lower stage
		[InlineData(false, false, true, true, true, 2, 13, "NotYet", 1)]          // stage 2 repeats every 14 days
		[InlineData(false, false, true, true, true, 2, 14, "Due", null)]
		[InlineData(false, false, true, true, true, 3, 1, "NotYet", 13)]          // a later stage already sent: wait the repeat
		public void The_decision_says_why_in_a_fixed_order(bool hold, bool belowMin, bool hasLevel, bool canEmail, bool canSms, int lastSeq, int daysAgo, string expected, int? next)
		{
			var level = hasLevel ? L(2, 30, 14) : null;
			var last = lastSeq == 0 ? null : new DunningLastSent(lastSeq, Today.AddDays(-daysAgo).AddHours(9));
			var (decision, inDays) = DunningService.Decide(level, last, Today, hold, belowMin, canEmail, canSms);
			Assert.Equal(expected, decision);
			Assert.Equal(next, inDays);
		}

		[Fact]
		public void A_stage_sent_once_is_not_sent_again()
		{
			Assert.Equal((DunningService.Decisions.NotYet, (int?)null), DunningService.Decide(L(1, 1, 0), new DunningLastSent(1, Today.AddDays(-300)), Today, false, false, true, false));
		}

		[Theory]
		[InlineData("billing@example.com", true)]
		[InlineData(" billing@example.com ", true)]
		[InlineData("Billing <billing@example.com>", false)]   // a display name is not an address the letter goes to
		[InlineData("billing@", false)]
		[InlineData("", false)]
		[InlineData(null, false)]
		public void An_email_is_used_only_when_it_is_a_plain_address(string? s, bool ok) => Assert.Equal(ok, DunningService.ValidEmail(s));

		[Theory]
		[InlineData("+965 5555 0777", true)]
		[InlineData("(02) 2345-6789", true)]
		[InlineData("0555070777", true)]
		[InlineData("12345", false)]
		[InlineData("phone 5555", false)]
		[InlineData(null, false)]
		public void A_phone_is_used_only_when_it_has_enough_digits(string? s, bool ok) => Assert.Equal(ok, DunningService.ValidPhone(s));

		// ------------------------------------------------------------ the letter

		private static DunningService.LetterContext Ctx(string customer = "Example <Trading> & Co", bool arabic = false) => new(customer, arabic ? "شركة المثال" : "Example Co", 1250.5m, "KWD", 3, 47, Today,
			new[] { new DunningInvoice(5, "SI-<5>", Today.AddDays(-77), Today.AddDays(-47), 47, 1000m), new DunningInvoice(6, null, Today.AddDays(-40), Today.AddDays(-10), 10, 250.5m) });

		[Fact]
		public void A_letter_encodes_every_value_and_keeps_numbers_in_their_own_direction()
		{
			var html = DunningService.Fill("Dear {customer},\n{total} {currency} over {count} invoices, the oldest {oldest_days} days late.<b>\n{invoices}", Ctx(), true, false);
			Assert.Contains("Dear Example &lt;Trading&gt; &amp; Co,<br>", html);
			Assert.Contains("<bdi dir=\"ltr\">1,250.500</bdi> KWD over <bdi dir=\"ltr\">2</bdi> invoices, the oldest <bdi dir=\"ltr\">47</bdi> days late.&lt;b&gt;<br>", html);
			Assert.DoesNotContain("<Trading>", html);
			Assert.Contains("SI-&lt;5&gt;", html);           // an invoice number is encoded too
			Assert.Contains(">#6<", html);                   // an invoice without a number shows its id
			Assert.Contains("<bdi dir=\"ltr\">1,250.500 KWD</bdi></td></tr></tbody></table>", html);   // the total row
			var sms = DunningService.Fill("{customer}: {total} {currency}, {invoices} invoices", Ctx(), false, false);
			Assert.Equal("Example <Trading> & Co: ⁦1,250.500⁩ KWD, ⁦2⁩ invoices", sms);   // a text is not html
		}

		[Fact]
		public void The_letter_follows_the_company_language_and_never_goes_out_empty()
		{
			var level = new DunningLevel { Seq = 1, SubjectAr = "تذكير من {company}", SubjectEn = "Reminder from {company}", BodyAr = "السادة {customer}", BodyEn = "Dear {customer}", SmsAr = "مستحق {total}", SmsEn = "Due {total}" };
			var ar = Ctx("عميل المثال", true); var en = Ctx("Example Client");
			var both = DunningService.Compose(level, "both", ar, en);
			Assert.Equal("تذكير من شركة المثال | Reminder from Example Co", both.Subject);
			Assert.True(both.Html.IndexOf("السادة عميل المثال", StringComparison.Ordinal) < both.Html.IndexOf("Dear Example Client", StringComparison.Ordinal));
			Assert.Equal("مستحق ⁦1,250.500⁩\nDue ⁦1,250.500⁩", both.Sms);
			var onlyAr = DunningService.Compose(level, "ar", ar, en);
			Assert.DoesNotContain("Dear", onlyAr.Html);
			Assert.Equal("تذكير من شركة المثال", onlyAr.Subject);
			var onlyEn = DunningService.Compose(level, "en", ar, en);
			Assert.DoesNotContain("السادة", onlyEn.Html);
			// no English text: the English letter falls back to the Arabic text rather than going out empty
			var noEn = new DunningLevel { Seq = 1, SubjectAr = "تذكير", BodyAr = "السادة {customer}" };
			var fallback = DunningService.Compose(noEn, "en", ar, en);
			Assert.Equal("تذكير", fallback.Subject);
			Assert.Contains("السادة Example Client", fallback.Html);
			Assert.Null(fallback.Sms);   // no text message written: none is sent
			Assert.Single(Regex.Matches(DunningService.Compose(noEn, "both", ar, en).Html, "<div dir="));   // not the same letter twice
		}

		[Fact]
		public void A_letter_aligns_to_its_own_start_so_arabic_words_are_never_stretched()
		{
			// Shot 07: an Arabic letter aligned "right" came out with kashida-stretched words in the preview. "start"
			// follows each block's own dir: right in the Arabic letter, left in the English one, the table included.
			var level = new DunningLevel { Seq = 1, SubjectAr = "s", SubjectEn = "s", BodyAr = "السادة {customer}\n{invoices}", BodyEn = "Dear {customer}\n{invoices}" };
			var html = DunningService.Compose(level, "both", Ctx("عميل المثال", true), Ctx("Example Client")).Html;
			Assert.Equal(2, Regex.Matches(html, @"<div dir=""(rtl|ltr)"" style=""text-align:start;").Count);
			Assert.Equal(10, Regex.Matches(html, @"<th style=""[^""]*text-align:start""").Count);   // five headings in each letter
			Assert.DoesNotMatch(@"text-align:\s*(right|left|justify)", html);
			// Tahoma draws a long stroke after «س» that reads as stretching in a signature standing alone; Segoe UI first.
			Assert.Contains("<div dir=\"rtl\" style=\"text-align:start;font-family:'Segoe UI',Tahoma,", html);
		}

		[Fact]
		public void A_long_text_message_is_cut_to_the_limit()
		{
			var level = new DunningLevel { Seq = 1, SubjectAr = "s", BodyAr = "b", SmsAr = new string('م', DunningService.SmsMax) };
			Assert.Equal(DunningService.SmsMax, DunningService.Compose(level, "ar", Ctx(), Ctx()).Sms!.Length);
		}

		// ------------------------------------------------------------ the levels form

		private static DunningLevelForm GoodLevel() => new() { Seq = 2, Name = "تذكير ثان", DaysOverdue = 30, RepeatDays = 14, SendEmail = true, SendSms = true, SubjectAr = "تذكير {company}", BodyAr = "السادة {customer} {invoices}", SmsAr = "مستحق {total}" };

		[Theory]
		[InlineData("seq")]
		[InlineData("name")]
		[InlineData("daysOverdue")]
		[InlineData("repeatDays")]
		[InlineData("sendEmail")]
		[InlineData("subjectAr")]
		[InlineData("bodyAr")]
		[InlineData("smsAr")]
		[InlineData("smsEn")]
		[InlineData("placeholder")]
		public void Each_wrong_entry_of_a_level_is_refused_under_its_own_field(string what)
		{
			Assert.Null(DunningService.CheckLevel(GoodLevel()));
			var f = GoodLevel();
			switch (what)
			{
				case "seq": f.Seq = DunningService.MaxSeq + 1; break;
				case "name": f.Name = " "; break;
				case "daysOverdue": f.DaysOverdue = 0; break;
				case "repeatDays": f.RepeatDays = 366; break;
				case "sendEmail": f.SendEmail = false; f.SendSms = false; break;
				case "subjectAr": f.SubjectAr = null; break;
				case "bodyAr": f.BodyAr = ""; break;
				case "smsAr": f.SmsAr = null; break;
				case "smsEn": f.SmsEn = new string('x', DunningService.SmsMax + 1); break;
				case "placeholder": f.BodyAr = "السادة {customr}"; break;
			}
			var r = DunningService.CheckLevel(f);
			Assert.NotNull(r);
			Assert.Equal(what == "placeholder" ? "bodyAr" : what, r!.Field);
			if (what == "placeholder") Assert.Equal("{customr}", r.Args[0]);
		}

		[Fact]
		public void The_suggested_levels_are_valid_fusha_and_use_only_known_placeholders()
		{
			var levels = DunningService.SuggestedLevels(1, 5, DateTime.UtcNow);
			Assert.Equal(new[] { 1, 2, 3 }, levels.Select(l => l.Seq));
			Assert.Equal(new[] { 1, 30, 60 }, levels.Select(l => l.DaysOverdue));
			foreach (var l in levels)
			{
				var f = new DunningLevelForm { Seq = l.Seq, Name = l.Name, DaysOverdue = l.DaysOverdue, RepeatDays = l.RepeatDays, SendEmail = l.SendEmail, SendSms = l.SendSms,
					SubjectAr = l.SubjectAr, SubjectEn = l.SubjectEn, BodyAr = l.BodyAr, BodyEn = l.BodyEn, SmsAr = l.SmsAr, SmsEn = l.SmsEn };
				Assert.Null(DunningService.CheckLevel(f));
				foreach (var t in new[] { l.Name, l.SubjectAr, l.BodyAr, l.SmsAr ?? "" }) Assert.DoesNotContain('ـ', t);   // no kashida
				// A count or a number of days is filled in at send time, so no Arabic noun may follow it ("1 فواتير", "1 يومًا"
				// read wrong): the number is stated after a label instead. Likewise "{count} overdue invoices" in English.
				foreach (var t in new[] { l.SubjectAr, l.BodyAr, l.SmsAr ?? "" }) Assert.DoesNotMatch(@"\{(count|oldest_days)\}\s*[ء-ي]", t);
				foreach (var t in new[] { l.SubjectEn ?? "", l.SmsEn ?? "" }) Assert.DoesNotMatch(@"\{count\}\s*[A-Za-z]", t);
				Assert.Equal(5, l.UpdatedBy);
				Assert.True(l.IsActive);
			}
		}

		[Fact]
		public void A_failed_reminder_always_says_why()
		{
			Assert.Equal(DunningService.MsgNoReason, DunningService.FailReason(DunningStatuses.Failed, null));
			Assert.Equal(DunningService.MsgNoReason, DunningService.FailReason(DunningStatuses.Failed, " "));
			Assert.Equal("mailbox full", DunningService.FailReason(DunningStatuses.Failed, "mailbox full"));
			Assert.Equal(400, DunningService.FailReason(DunningStatuses.Failed, new string('e', 900))!.Length);
			Assert.Null(DunningService.FailReason(DunningStatuses.Queued, null));
		}

		// ------------------------------------------------------------ nobody is recorded as nobody

		private sealed class NoOpenInterceptor : DbConnectionInterceptor
		{
			public int Opens;
			public override InterceptionResult ConnectionOpening(DbConnection c, ConnectionEventData e, InterceptionResult r)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
			public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c, ConnectionEventData e, InterceptionResult r, CancellationToken ct = default)
			{ Opens++; throw new InvalidOperationException("the database was reached"); }
		}

		public static IEnumerable<object?[]> NoActorCases()
		{
			foreach (var m in new[] { "Send", "RetryTexts", "SaveSettings", "SaveLevel", "SetLevelActive", "SeedLevels", "SaveHold", "LiftHold" })
				foreach (var a in new int?[] { null, 0, -3 }) yield return new object?[] { m, a };
		}

		[Theory]
		[MemberData(nameof(NoActorCases))]
		public void An_unidentified_actor_is_refused_before_anything_is_read_or_written(string method, int? actorId)
		{
			var spy = new NoOpenInterceptor();
			using var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").AddInterceptors(spy).Options);
			var svc = new DunningService(db, null!, null!, null!);
			// every form passes its own checks, so a missing guard goes on to the database rather than a form refusal
			DunningRefusal? refusal = method switch
			{
				"Send" => svc.SendAsync(1, new[] { 9045 }, Today, actorId).GetAwaiter().GetResult().Refusal,
				"RetryTexts" => svc.RetryTextsAsync(1, actorId).GetAwaiter().GetResult().Refusal,
				"SaveSettings" => svc.SaveSettingsAsync(1, new DunningSettingsForm { AutoSend = true, Language = "both", MinAmount = 1 }, actorId).GetAwaiter().GetResult(),
				"SaveLevel" => svc.SaveLevelAsync(1, GoodLevel(), actorId).GetAwaiter().GetResult(),
				"SetLevelActive" => svc.SetLevelActiveAsync(1, 7, false, actorId).GetAwaiter().GetResult(),
				"SeedLevels" => svc.SeedLevelsAsync(1, actorId).GetAwaiter().GetResult(),
				"SaveHold" => svc.SaveHoldAsync(1, 9045, "a dispute", null, Today, actorId).GetAwaiter().GetResult(),
				"LiftHold" => svc.LiftHoldAsync(1, 3, Today, actorId).GetAwaiter().GetResult(),
				_ => throw new ArgumentOutOfRangeException(nameof(method)),
			};
			Assert.NotNull(refusal);
			Assert.Equal(DunningService.MsgNoActor, refusal!.Message);
			Assert.Null(refusal.Field);
			Assert.Equal(0, spy.Opens);
			Assert.Empty(db.ChangeTracker.Entries());
		}

		// ------------------------------------------------------------ reads translated by the real provider, no database

		/// The connection is never opened; each query is answered with the rows a test gives its table (or none), in the
		/// column order the provider's own SQL asks for. COUNT answers 0 and EXISTS answers false. Every command is kept.
		private sealed class FakeServer
		{
			public readonly List<string> Commands = new();
			public readonly Dictionary<string, List<Dictionary<string, object>>> Rows = new(StringComparer.Ordinal);

			public CrossBuy.Models.Context.CrossDbContext Db() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").AddInterceptors(new Conn(), new Cmd(this)).Options);

			private sealed class Conn : DbConnectionInterceptor
			{
				public override InterceptionResult ConnectionOpening(DbConnection c, ConnectionEventData e, InterceptionResult r) => InterceptionResult.Suppress();
				public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection c, ConnectionEventData e, InterceptionResult r, CancellationToken ct = default) => new(InterceptionResult.Suppress());
			}

			private sealed class Cmd : DbCommandInterceptor
			{
				private readonly FakeServer _s;
				public Cmd(FakeServer s) { _s = s; }
				public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) => InterceptionResult<DbDataReader>.SuppressWithResult(_s.Answer(c.CommandText));
				public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) => new(InterceptionResult<DbDataReader>.SuppressWithResult(_s.Answer(c.CommandText)));
				public override InterceptionResult<int> NonQueryExecuting(DbCommand c, CommandEventData e, InterceptionResult<int> r) { _s.Commands.Add(c.CommandText); return InterceptionResult<int>.SuppressWithResult(0); }
				public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { _s.Commands.Add(c.CommandText); return new(InterceptionResult<int>.SuppressWithResult(0)); }
				public override InterceptionResult<object> ScalarExecuting(DbCommand c, CommandEventData e, InterceptionResult<object> r) { _s.Commands.Add(c.CommandText); return InterceptionResult<object>.SuppressWithResult(0); }
				public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r, CancellationToken ct = default) { _s.Commands.Add(c.CommandText); return new(InterceptionResult<object>.SuppressWithResult(0)); }
			}

			private DbDataReader Answer(string sql)
			{
				Commands.Add(sql);
				var t = new DataTable();
				if (Regex.IsMatch(sql, @"^SELECT COUNT\(\*\)"))
				{ t.Columns.Add("c", typeof(int)); t.Rows.Add(0); return t.CreateDataReader(); }
				if (Regex.IsMatch(sql, @"^SELECT CASE\s+WHEN EXISTS"))
				{ t.Columns.Add("c", typeof(bool)); t.Rows.Add(false); return t.CreateDataReader(); }
				var from = Regex.Match(sql, @"\bFROM \[(\w+)\] AS \[(\w+)\]");
				if (from.Success && Rows.TryGetValue(from.Groups[1].Value, out var rows))
				{
					var alias = from.Groups[2].Value;
					var select = sql[..from.Index];
					var cols = Regex.Matches(select, @"\[" + alias + @"\]\.\[(\w+)\]").Select(m => m.Groups[1].Value).ToList();
					foreach (var c in cols) t.Columns.Add(c, rows[0][c].GetType());
					foreach (var row in rows) t.Rows.Add(cols.Select(c => row[c]).ToArray());
				}
				return t.CreateDataReader();
			}
		}

		private static Dictionary<string, object> Setting(bool autoSend) => new()
		{
			["ID"] = 1, ["CompanyID"] = 1, ["AutoSend"] = autoSend, ["Language"] = "both", ["MinAmount"] = 0m, ["UpdatedBy"] = 5, ["UpdatedAt"] = Today,
		};

		[Fact]
		public void Automatic_sending_is_off_until_a_person_turns_it_on()
		{
			// owner condition 3: off by default. A company that never saved its settings, and one that saved them with
			// automatic sending off, are not even looked at: one read (the settings) and nothing else, no list, no letter.
			Assert.False(new DunningSetting().AutoSend);
			foreach (var row in new[] { null, Setting(false) })
			{
				var server = new FakeServer();
				if (row != null) server.Rows["DunningSettings"] = new() { row };
				using var db = server.Db();
				var summary = new DunningService(db, null!, null!, null!).AutoRunAsync(1, Today).GetAwaiter().GetResult();
				Assert.Null(summary);
				Assert.Single(server.Commands);
				Assert.Contains("FROM [DunningSettings]", server.Commands[0]);
				Assert.Empty(db.ChangeTracker.Entries());
			}
			// turned on, the daily run draws the same list the screen does (the receivables aging); with nothing overdue it
			// writes nothing
			var on = new FakeServer();
			on.Rows["DunningSettings"] = new() { Setting(true) };
			using var dbOn = on.Db();
			var ran = new DunningService(dbOn, null!, null!, null!).AutoRunAsync(1, Today).GetAwaiter().GetResult();
			Assert.Equal(new DunningSendSummary(0, 0, 0, 0, 0), ran);
			foreach (var t in new[] { "Customers", "SalesInvoices", "Receipts", "SalesReturns" })
				Assert.Contains(on.Commands, c => c.Contains("FROM [" + t + "]"));
			Assert.DoesNotContain(on.Commands, c => c.StartsWith("INSERT", StringComparison.Ordinal) || c.Contains("sp_getapplock"));
		}

		[Fact]
		public void The_daily_run_asks_for_today_s_reminders_of_the_company_it_was_given()
		{
			var spy = new SpyDunning();
			new DunningFollowUp(spy).RunAsync(42).GetAwaiter().GetResult();
			Assert.Equal((42, DateTime.Today), spy.Auto.Single());
		}

		private sealed class SpyDunning : IDunningService
		{
			public readonly List<(int, DateTime)> Auto = new();
			public Task<DunningSendSummary?> AutoRunAsync(int companyId, DateTime today, CancellationToken ct = default) { Auto.Add((companyId, today)); return Task.FromResult<DunningSendSummary?>(null); }
			public bool SmsConfigured => false;
			public Task<DunningSetting> SettingsAsync(int companyId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<List<DunningLevel>> LevelsAsync(int companyId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<List<DunningCandidate>> ProposeAsync(int companyId, DateTime today, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(DunningRefusal? Refusal, DunningLetterView? Letter)> PreviewAsync(int companyId, int customerId, DateTime today, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(DunningRefusal? Refusal, DunningSendSummary? Summary)> SendAsync(int companyId, IReadOnlyCollection<int>? customerIds, DateTime today, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(DunningRefusal? Refusal, int Sent)> RetryTextsAsync(int companyId, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> SaveSettingsAsync(int companyId, DunningSettingsForm form, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> SaveLevelAsync(int companyId, DunningLevelForm form, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> SetLevelActiveAsync(int companyId, int levelId, bool active, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> SeedLevelsAsync(int companyId, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(List<DunningLetterRow> Rows, int Total)> LettersAsync(int companyId, string? q, string? channel, string? status, int page, int pageSize, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<(List<DunningHoldRow> Rows, int Total)> HoldsAsync(int companyId, string? q, DateTime today, int page, int pageSize, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> SaveHoldAsync(int companyId, int? customerId, string? reason, DateTime? until, DateTime today, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<DunningRefusal?> LiftHoldAsync(int companyId, int holdId, DateTime today, int? actorId, CancellationToken ct = default) => throw new NotSupportedException();
		}

		[Fact]
		public void The_log_and_the_holds_are_read_for_one_company_with_their_search_and_filters()
		{
			var server = new FakeServer();
			using var db = server.Db();
			var svc = new DunningService(db, null!, null!, null!);
			var (rows, total) = svc.LettersAsync(42, "acme", DunningChannels.Sms, DunningStatuses.Failed, 3, 25).GetAwaiter().GetResult();
			Assert.Empty(rows); Assert.Equal(0, total);
			var (holds, held) = svc.HoldsAsync(42, "dispute", Today, 1, 25).GetAwaiter().GetResult();
			Assert.Empty(holds); Assert.Equal(0, held);
			Assert.True(server.Commands.Count >= 4);
			Assert.All(server.Commands, c => Assert.Matches(@"\[CompanyID\] = @", c));   // every read is bound to the company
			var count = server.Commands.First(c => c.StartsWith("SELECT COUNT(*)", StringComparison.Ordinal) && c.Contains("[DunningLetters]"));
			Assert.Contains("[Channel] = @", count);
			Assert.Contains("[Status] = @", count);
			Assert.Contains("[Recipient] LIKE", count);   // the search reaches the database
		}

		[Fact]
		public void Lifting_touches_only_a_hold_still_in_force_and_a_hold_names_a_customer_of_the_company()
		{
			var server = new FakeServer();
			using var db = server.Db();
			var svc = new DunningService(db, null!, null!, null!);
			// nothing matched (the fake answers 0 rows): refused, not reported as lifted
			Assert.Equal(DunningService.MsgHoldNotFound, svc.LiftHoldAsync(42, 3, Today, 5).GetAwaiter().GetResult()!.Message);
			var update = Assert.Single(server.Commands);
			Assert.StartsWith("UPDATE", update.TrimStart());
			Assert.Contains("[CompanyID] = @", update);
			Assert.Matches(@"\[Until\] IS NULL OR \[\w+\]\.\[Until\] >= @", update);   // an ended hold keeps the date it ended
			server.Commands.Clear();
			var r = svc.SaveHoldAsync(42, 9045, "a dispute", Today.AddDays(30), Today, 5).GetAwaiter().GetResult();
			Assert.Equal("customerId", r!.Field);   // a customer of another company (the fake has none) is refused
			Assert.Contains("FROM [Customers]", Assert.Single(server.Commands));
			Assert.Empty(db.ChangeTracker.Entries());
			Assert.Equal("until", svc.SaveHoldAsync(42, 9045, "a dispute", Today.AddDays(-1), Today, 5).GetAwaiter().GetResult()!.Field);
			Assert.Equal("reason", svc.SaveHoldAsync(42, 9045, " ", null, Today, 5).GetAwaiter().GetResult()!.Field);
		}

		// ------------------------------------------------------------ the slice and the model

		private static CrossBuy.Models.Context.CrossDbContext NoDb() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
			.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);

		private static readonly Type[] Entities = { typeof(DunningLevel), typeof(DunningLetter), typeof(DunningSetting), typeof(DunningHold) };

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_dunning.sql");
			foreach (var t in Entities)
				foreach (var p in t.GetProperties())
					Assert.Contains("(N'" + t.Name + "s',N'" + p.Name + "')", slice);   // in the read-back
			foreach (var s in new[] { DunningStatuses.Queued, DunningStatuses.Sent, DunningStatuses.Failed, DunningChannels.Email, DunningChannels.Sms, DunningModes.Manual, DunningModes.Auto })
				Assert.Contains("N'" + s + "'", slice);
			foreach (var l in DunningService.Languages) Assert.Contains("N'" + l + "'", slice);
			Assert.True(slice.IndexOf("SET LOCK_TIMEOUT 60000;", StringComparison.Ordinal) < slice.IndexOf("BEGIN TRANSACTION;", StringComparison.Ordinal));
			Assert.Contains("THROW 51763", slice);
			Assert.Contains("CONSTRAINT CK_DunningLetters_Mode CHECK (([Mode] = N'Manual' AND [SentBy] IS NOT NULL AND [SentBy] > 0) OR ([Mode] = N'Auto' AND [SentBy] IS NULL))", slice);
			Assert.Contains("[AutoSend]  bit NOT NULL CONSTRAINT DF_DunningSettings_AutoSend DEFAULT (0)", slice);
			Assert.Contains("N'DF_DunningSettings_AutoSend=0'", slice);   // the read-back refuses any other default
			Assert.DoesNotMatch(@"\bDROP\s", slice);
			Assert.DoesNotMatch(@"(?m)^\s*CREATE (UNIQUE )?INDEX", slice);
			Assert.Equal(5, Regex.Matches(slice, @"EXEC\(N'CREATE (UNIQUE )?INDEX").Count);
			Assert.Equal(5, Regex.Matches(slice, @"(?m)^   AND COL_LENGTH\(").Count);
			Assert.DoesNotContain("TRIGGER", slice);
			Assert.DoesNotContain("REFERENCES dbo.CommMessages", slice);
			// the lengths the service clips to are the columns' lengths
			Assert.Contains("[SmsAr]       nvarchar(" + DunningService.SmsMax + ")", slice);
			Assert.Contains("[Seq]         int NOT NULL CONSTRAINT CK_DunningLevels_Seq CHECK ([Seq] BETWEEN 1 AND " + DunningService.MaxSeq + ")", slice);
			using var db = NoDb();
			foreach (var t in Entities)
			{
				var e = db.Model.FindEntityType(t)!;
				Assert.Equal(t.Name + "s", e.GetTableName());
				Assert.Empty(e.GetProperties().Where(p => p.IsShadowProperty()).Select(p => t.Name + "." + p.Name));
			}
			Assert.Equal("date", db.Model.FindEntityType(typeof(DunningHold))!.FindProperty(nameof(DunningHold.Until))!.GetColumnType());
		}

		// ------------------------------------------------------------ screens

		private static readonly Dictionary<string, string> ActionPerm = new()
		{
			["Dunning"] = "read", ["DunningPreview"] = "read", ["DunningLog"] = "read", ["DunningLevels"] = "read", ["DunningHolds"] = "read",
			["SendDunning"] = "post", ["RetryDunningTexts"] = "post", ["SaveDunningHold"] = "post", ["LiftDunningHold"] = "post",
			["SaveDunningLevel"] = "manage", ["SetDunningLevelActive"] = "manage", ["SeedDunningLevels"] = "manage", ["SaveDunningSettings"] = "manage",
		};

		public static IEnumerable<object[]> Actions() => ActionPerm.Keys.Select(k => new object[] { k });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated_with_the_right_permission(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action && x.DeclaringType == typeof(AccountingController));
			var attr = m.CustomAttributes.Single(x => x.AttributeType.Name == "AccPermAttribute");
			Assert.Equal(ActionPerm[action], attr.ConstructorArguments[0].Value);
			bool post = m.CustomAttributes.Any(x => x.AttributeType.Name == "HttpPostAttribute");
			Assert.Equal(post, m.CustomAttributes.Any(x => x.AttributeType.Name == "ValidateAntiForgeryTokenAttribute"));
			Assert.Equal(ActionPerm[action] != "read", post);
		}

		private static readonly string[] Views = { "Dunning.cshtml", "DunningLog.cshtml", "DunningLevels.cshtml", "DunningHolds.cshtml" };

		[Fact]
		public void Every_save_asks_first_and_never_through_the_browser()
		{
			var pages = new Dictionary<string, string[]>
			{
				["Dunning.cshtml"] = new[] { "SendDunning" },
				["DunningLog.cshtml"] = new[] { "RetryDunningTexts" },
				["DunningLevels.cshtml"] = new[] { "SaveDunningSettings", "SeedDunningLevels", "SetDunningLevelActive", "SaveDunningLevel" },
				["DunningHolds.cshtml"] = new[] { "LiftDunningHold", "SaveDunningHold" },
			};
			foreach (var (v, forms) in pages)
			{
				var page = Src("Views", "Accounting", v);
				foreach (var a in forms)
					Assert.Matches(@"<form asp-action=""" + a + @"""[^>]*method=""post""[^>]*data-cb-confirm data-cb-action=""generic"" data-cb-text=""@", page);
				Assert.Equal(forms.Length, Regex.Matches(page, @"method=""post""").Count);
			}
			foreach (var v in Views)
			{
				var s = Src("Views", "Accounting", v);
				foreach (var bad in new[] { "confirm(", "alert(", "innerHTML", "ki-plus", "badge-success", "badge-warning", "text-success", "text-warning", "toastr" })
					Assert.DoesNotContain(bad, s);
				// IHtmlLocalizer: SR["... {0} ...", x].Value is the format string UNFILLED (the browser test showed "Again in {0}
				// days"); the arguments are applied only when the string is written. A value needed as text uses SR.GetString.
				Assert.DoesNotMatch(@"SR\[""[^""]*\{\d\}[^""]*""\s*,[^\]]*\]\.Value", s);
			}
		}

		[Fact]
		public void A_new_customer_is_confirmed_like_an_edit_and_its_button_carries_no_cross()
		{
			// The reminder test created its customer with no question asked: the form confirmed only when f_id was not 0.
			var page = Src("Views", "Accounting", "Customers.cshtml");
			var form = Regex.Match(page, @"<form asp-action=""SaveCustomer""[^>]*>").Value;
			Assert.Contains(" data-cb-confirm ", form);
			Assert.DoesNotContain("data-cb-confirm-if", form);
			Assert.DoesNotContain("data-cb-confirm-unless", form);
			Assert.Contains("data-text-new=\"@Localizer[\"Save this new customer?\"]\"", form);
			Assert.Contains("custMode('save','new');", page);
			Assert.Contains("custMode('edit','edit');", page);
			Assert.DoesNotContain("ki-plus", page);
			foreach (var lang in new[] { "ar", "en", "fr" })
				Assert.Contains("<data name=\"Save this new customer?\"", Src("Resources", "Views", "Accounting", "Customers." + lang + ".resx"));
		}

		[Fact]
		public void Vendors_and_accounts_confirm_adding_too_and_the_customer_list_uses_the_brand_palette_and_company_decimals()
		{
			var vendors = Src("Views", "Accounting", "Vendors.cshtml");
			var vf = Regex.Match(vendors, @"<form asp-action=""SaveVendor""[^>]*>").Value;
			Assert.Contains(" data-cb-confirm ", vf);
			Assert.DoesNotContain("data-cb-confirm-if", vf);
			Assert.Contains("vendMode('save','new');", vendors);
			var coa = Src("Views", "Accounting", "ChartOfAccounts.cshtml");
			foreach (var action in new[] { "CreateAccount", "EditAccount" })
			{
				var f = Regex.Match(coa, @"<form asp-action=""" + action + @"""[^>]*>").Value;
				Assert.Contains(" data-cb-confirm ", f);
				Assert.DoesNotContain("data-cb-confirm-if", f);
			}
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				Assert.Contains("<data name=\"Save this new vendor?\"", Src("Resources", "Views", "Accounting", "Vendors." + lang + ".resx"));
				Assert.Contains("<data name=\"Create this account?\"", Src("Resources", "Views", "Accounting", "ChartOfAccounts." + lang + ".resx"));
			}
			var rows = Src("Views", "Accounting", "_CustomerRows.cshtml");
			foreach (var bad in new[] { "success", "warning", "\"N0\"", "\"N2\"" }) Assert.DoesNotContain(bad, rows);
			// A partial does not run _ViewStart, so a row partial that formats money loads the company's decimals itself:
			// the customer list showed 100,000.00 for a 3-decimal KWD company.
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "Views", "Accounting"), "_*.cshtml"))
			{
				var t = File.ReadAllText(f);
				if (Path.GetFileName(f) == "_ViewStart.cshtml" || !t.Contains("Fmt.")) continue;
				Assert.True(t.Contains("await Fmt.LoadAsync()"), Path.GetFileName(f));
			}
		}

		[Fact]
		public void The_email_label_and_the_sent_status_read_as_proper_arabic()
		{
			var ar = System.Xml.Linq.XDocument.Parse(Src("Resources", "SharedResources.ar.resx")).Root!.Elements("data")
				.Where(d => (string)d.Attribute("name")! is "Email" or "Sent").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value"));
			Assert.Equal("البريد الإلكتروني", ar["Email"]);
			Assert.Equal("مُرسَل", ar["Sent"]);
			// «بعد 7 يومًا» is wrong Arabic: from 3 to 10 the noun is a plural. The number follows a label instead.
			var again = System.Xml.Linq.XDocument.Parse(Src("Resources", "SharedResources.ar.resx")).Root!.Elements("data").Single(d => (string)d.Attribute("name")! == "Again in {0} days");
			Assert.DoesNotMatch(@"\{0\}\s*[ء-ي]", (string)again.Element("value")!);
		}

		[Fact]
		public void A_refusal_is_shown_under_its_field_and_the_lists_search_and_page()
		{
			var levels = Src("Views", "Accounting", "DunningLevels.cshtml");
			foreach (var f in new[] { "seq", "name", "daysOverdue", "repeatDays", "sendEmail", "subjectAr", "subjectEn", "bodyAr", "bodyEn", "smsAr", "smsEn" })
				Assert.Contains("E(\"level\",\"" + f + "\")", levels);
			foreach (var f in new[] { "language", "minAmount" }) Assert.Contains("E(\"settings\",\"" + f + "\")", levels);
			var holds = Src("Views", "Accounting", "DunningHolds.cshtml");
			foreach (var f in new[] { "customerId", "reason", "until" }) Assert.Contains("E(\"" + f + "\")", holds);
			foreach (var v in new[] { levels, holds }) Assert.Contains("class=\"invalid-feedback d-block\"", v);
			foreach (var v in new[] { "Dunning.cshtml", "DunningLog.cshtml", "DunningHolds.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				Assert.Contains("name=\"q\"", s);
				Assert.Contains("class=\"pagination\"", s);
			}
			// a hidden false comes AFTER its checkbox, or the first value bound is always false
			foreach (var n in new[] { "AutoSend", "SendEmail", "SendSms" })
				Assert.True(levels.IndexOf("type=\"checkbox\" name=\"" + n + "\"", StringComparison.Ordinal) < levels.IndexOf("type=\"hidden\" name=\"" + n + "\" value=\"false\"", StringComparison.Ordinal), n);
			Assert.Contains("type=\"date\"", holds);
			Assert.Contains("data-control=\"select2\"", holds);
		}

		[Fact]
		public void The_log_prints_through_report_studio_and_reads_one_company()
		{
			var def = DunningDatasets.Register();
			Assert.Equal(AccountingReportPermissions.View, def.RequiredPermissionKey);
			var shown = def.Fields.Where(f => f.VisibleByDefault).ToList();
			Assert.InRange(shown.Count, 1, 9);
			Assert.InRange(shown.Sum(f => f.WidthMm), 150, 182);
			Assert.All(shown.Where(f => f.Type == ReportFieldType.Date), f => Assert.True(f.WidthMm >= 21, f.Key));
			var reg = Src("BL", "Reporting", "ReportingRegistration.cs");
			Assert.Contains("AddSingleton<IReportDefinitionProvider, DunningReportDefinitionProvider>()", reg);
			Assert.Contains("AddScoped<IReportDataSource, DunningDataSource>()", reg);
			Assert.Contains("DunningDatasets.Register()", reg);
			var log = Src("Views", "Accounting", "DunningLog.cshtml");
			Assert.Contains("/Reports/Viewer?id=@(CrossBuy.BL.Reporting.DunningDatasets.Code)&run=true", log);
			Assert.DoesNotContain("window.print", log);
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = typeof(DunningService).GetFields().Where(f => f.IsLiteral && f.Name.StartsWith("Msg", StringComparison.Ordinal))
				.Select(f => (string)f.GetRawConstantValue()!).ToList();
			foreach (var v in Views)
				keys.AddRange(Regex.Matches(Src("Views", "Accounting", v), @"SR\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(Src("Controllers", "AccountingController.Dunning.cs"), @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 100, keys.Count.ToString());
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var t = Src("Resources", "SharedResources." + lang + ".resx");
				var have = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
				var set = have.ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !set.Contains(k)).Select(k => lang + ": " + k));
				Assert.Empty(have.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => lang + ": " + string.Join(" / ", g)));
			}
			var ar = System.Xml.Linq.XDocument.Parse(Src("Resources", "SharedResources.ar.resx")).Root!.Elements("data")
				.GroupBy(d => (string)d.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Element("value") ?? "");
			Assert.Empty(keys.Where(k => ar.TryGetValue(k, out var v) && v.Contains('ـ')));
		}

		[Fact]
		public void No_local_or_parameter_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "DunningService.cs" }, new[] { "BL", "ReceivableAging.cs" }, new[] { "Controllers", "AccountingController.Dunning.cs" }, new[] { "BL", "Reporting", "DunningDatasets.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_assistant_the_menu_the_container_and_the_daily_run_know_the_feature()
		{
			var skill = Src("AiSkills", "send-payment-reminders", "SKILL.md").Replace("\r\n", "\n");
			Assert.StartsWith("---\nname: send-payment-reminders\n", skill);
			Assert.Contains("never sends a reminder itself", skill);
			var menu = Src("Models", "Menu", "MainMenu.cs");
			foreach (var a in new[] { "Dunning", "DunningLog", "DunningLevels" }) Assert.Contains("Action = \"" + a + "\", Controller = \"Accounting\"", menu);
			Assert.Contains("AddScoped<CrossBuy.BL.IDunningService, CrossBuy.BL.DunningService>", Src("Program.cs"));
			var ctx = Src("Models", "Context", "CrossDbContext.cs");
			foreach (var t in Entities) Assert.Contains("DbSet<Accounting." + t.Name + "> " + t.Name + "s", ctx);
			// the daily run: its own try, resolved from the company-bound scope, like the follow-ups beside it
			var worker = Src("BL", "Documents", "DocumentExpiryHostedService.cs");
			Assert.Contains("ActivatorUtilities.CreateInstance<CrossBuy.BL.DunningFollowUp>(scope.ServiceProvider)", worker);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
