using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// TREATMENT-PLAN PAYMENT TERMS, read aloud on the plans screen (dental phase 3b, commit 32bec670).
	//
	//   · «كم باقي على خطة TP-2026-0005؟»  → what the plan costs the patient, what was paid toward it, what is left,
	//     the deposit, what is behind, the next instalment, and each instalment's state.
	//   · «مين متأخر في الأقساط؟»          → every plan with terms that is behind: by how much, and since when.
	//
	// EVERY FIGURE IS HospitalDentalPlanTermsService.TermsAsync's (expected = deposit + instalments due; behind =
	// expected − paid; what is paid covers the deposit first, then the instalments in order). This layer decides
	// none of it. No act: a payment is money into the cashier's shift, taken at the desk by a person.
	// =================================================================================================
	public static class DentalTerms
	{
		/// Built the way HospitalController builds it: insurance → dental, and the deposit service, by hand.
		internal static HospitalDentalPlanTermsService Svc(IServiceProvider sp)
		{
			var insurance = ActivatorUtilities.CreateInstance<HospitalInsuranceService>(sp);
			var dental = ActivatorUtilities.CreateInstance<HospitalDentalService>(sp, insurance);
			var deposits = ActivatorUtilities.CreateInstance<HospitalDepositService>(sp);
			return ActivatorUtilities.CreateInstance<HospitalDentalPlanTermsService>(sp, dental, deposits);
		}

		internal static readonly PageSay.ArNoun Instalments = new("لا أقساط", "قسط واحد", "قسطان", "أقساط", "قسطًا");
		internal static readonly PageSay.ArNoun Plans = new("لا خطط", "خطة واحدة", "خطتان", "خطط", "خطة");

		private static bool Has(string[] w, Func<string, bool> f) => w.Any(f);
		private static bool C(string x, string s) => x.Contains(s, StringComparison.Ordinal);

		/// <summary>Instalment or deposit words — about terms whether or not a plan is named. Exposed for the tests.</summary>
		public static bool AsksInstalments(string? question)
		{
			var w = ArabicText.Words(question);
			return Has(w, x => C(x, "قسط") || C(x, "اقساط") || C(x, "تقسيط") || C(x, "عربون") || x is "المقدم" or "مقدم" or "الدفعه" || x.StartsWith("instal", StringComparison.Ordinal)
				|| x.StartsWith("install", StringComparison.Ordinal) || x is "deposit" or "deposits");
		}

		/// <summary>Money-left words — about terms only when a plan is named. Exposed for the tests.</summary>
		public static bool AsksLeft(string? question)
		{
			var w = ArabicText.Words(question);
			return AsksInstalments(question) || Has(w, x => x is "باقي" or "الباقي" or "متبقي" or "المتبقي" or "فاضل" or "ناقص" or "مدفوع" or "المدفوع" or "دفع" or "دفعوا" or "سدد" or "سدده" or "مسدد"
				|| C(x, "متاخر") || x is "left" or "remaining" or "owe" or "owes" or "owed" or "outstanding" or "paid" or "behind" or "balance");
		}

		private static string M(decimal v, HospitalPriceCurrency? c) => "⁦" + BillingPage.Money(v, c) + "⁩";
		internal static string Date(DateTime d) => "⁦" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "⁩";

		private static AskText State(string s) => s switch
		{
			HospitalInstalmentState.Paid => AskText.Of("مدفوع", "paid"),
			HospitalInstalmentState.Partly => AskText.Of("مدفوع جزئيًا", "partly paid"),
			HospitalInstalmentState.Overdue => AskText.Of("متأخر", "overdue"),
			HospitalInstalmentState.DueToday => AskText.Of("مستحق اليوم", "due today"),
			_ => AskText.Of("قادم", "upcoming"),
		};

		/// The plans-screen answer about payment terms, or null when the sentence is not about them.
		internal static async Task<PageAnswer?> AnswerAsync(IServiceProvider sp, CrossBuy.Models.Platform.BusinessContext ctx, string question, bool ar, CancellationToken ct)
		{
			bool inst = AsksInstalments(question), left = AsksLeft(question);
			if (!inst && !left) return null;
			var plans = await DentalDiscounts.PlansAsync(sp, ctx, ct);
			var named = DentalDiscounts.PlanNamed(question, plans);
			if (named == null && !inst) return null;     // «الباقي» alone, with no plan, is not about terms
			var pricing = sp.GetRequiredService<HospitalPricingService>();
			var svc = Svc(sp);
			var today = DateTime.Now.Date;
			try
			{
				// ONE PLAN, NAMED.
				if (named is DentalDiscounts.PlanRef p)
				{
					var t = await svc.TermsAsync(ctx, p.Id, DateTime.UtcNow, today, ct);
					if (t == null) return null;
					var cur = await pricing.CurrencyOfAsync(ctx, p.CurrencyId, ct);
					var next = t.Schedule.FirstOrDefault(s => s.State != HospitalInstalmentState.Paid);
					string depAr = t.DepositRequired is decimal d ? (t.DepositMet ? $" العربون {M(d, cur)} مدفوع." : $" العربون {M(d, cur)} لم يُدفع كاملًا، فلا يُنجز العمل قبله.") : "";
					string depEn = t.DepositRequired is decimal e ? (t.DepositMet ? $" The {M(e, cur)} deposit is paid." : $" The {M(e, cur)} deposit is not fully paid, so no work is marked done before it.") : "";
					string behindAr = t.Behind > 0 ? $" متأخر {M(t.Behind, cur)}." : "";
					string behindEn = t.Behind > 0 ? $" {M(t.Behind, cur)} is behind." : "";
					string nextAr = next != null ? $" القسط التالي رقم {next.No}: {M(next.Amount - next.Covered, cur)} في {Date(next.DueOn)} ({State(next.State).Ar})." : "";
					string nextEn = next != null ? $" Next: instalment {next.No}, {M(next.Amount - next.Covered, cur)} on {Date(next.DueOn)} ({State(next.State).En})." : "";
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of(
							$"الخطة ⁦{p.PlanNo}⁩ لـ{p.Patient}: على المريض {M(t.PlanShare, cur)}، دُفع {M(t.Paid, cur)}، والباقي {M(t.Left, cur)}.{depAr}{behindAr}{(t.Instalments is int n ? $" مقسّطة على {PageSay.Ar(n, Instalments)}." : " لا أقساط عليها.")}{nextAr}",
							$"Plan {p.PlanNo} for {p.PatientName(false)}: the patient's share is {M(t.PlanShare, cur)}, {M(t.Paid, cur)} paid, {M(t.Left, cur)} left.{depEn}{behindEn}{(t.Instalments is int m ? $" Split into {m} instalments." : " No instalments.")}{nextEn}"),
						Facts = t.Schedule.Take(24).Select(s => ar
							? $"• القسط {s.No} — {Date(s.DueOn)} — {M(s.Amount, cur)} — {State(s.State).Ar}" + (s.Covered > 0 && s.Covered < s.Amount ? $" (دُفع {M(s.Covered, cur)})" : "")
							: $"• Instalment {s.No} — {Date(s.DueOn)} — {M(s.Amount, cur)} — {State(s.State).En}" + (s.Covered > 0 && s.Covered < s.Amount ? $" ({M(s.Covered, cur)} paid)" : "")).ToList(),
						Notes = AskText.Of("المدفوع يغطي العربون أولًا ثم الأقساط بالترتيب. المتأخر: العربون والأقساط التي حلّ موعدها، ناقص المدفوع.",
							"What is paid covers the deposit first, then the instalments in order. Behind: the deposit and the instalments already due, less what was paid."),
					};
				}

				// EVERY PLAN WITH TERMS THAT IS BEHIND.
				var db = sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
				var withTerms = await db.Set<HospitalDentalPlan>().AsNoTracking()
					.Where(x => x.CompanyId == ctx.CompanyId && (x.Instalments != null || x.DepositRequired != null))
					.OrderBy(x => x.FirstDueOn).Select(x => x.ID).Take(100).ToListAsync(ct);
				var byId = plans.ToDictionary(x => x.Id);
				var behind = new List<(DentalDiscounts.PlanRef Plan, HospitalDentalPlanTermsView T, HospitalPriceCurrency? Cur)>();
				foreach (var id in withTerms)
				{
					if (!byId.TryGetValue(id, out var pr)) continue;
					var t = await svc.TermsAsync(ctx, id, DateTime.UtcNow, today, ct);
					if (t == null || t.Behind <= 0) continue;
					behind.Add((pr, t, await pricing.CurrencyOfAsync(ctx, pr.CurrencyId, ct)));
				}
				if (behind.Count == 0)
					return new PageAnswer
					{
						Answered = true,
						Spoken = AskText.Of($"لا خطة متأخرة في أقساطها أو عربونها. خطط عليها شروط دفع: {N(withTerms.Count)}.",
							$"No plan is behind on its instalments or deposit. Plans with payment terms: {N(withTerms.Count)}."),
					};
				behind = behind.OrderByDescending(b => b.T.Behind).ToList();
				string Since(HospitalDentalPlanTermsView t) => t.Schedule.Where(s => s.State == HospitalInstalmentState.Overdue).Select(s => Date(s.DueOn)).FirstOrDefault()
					?? (t.DepositMet ? "—" : (ar ? "العربون" : "the deposit"));
				return new PageAnswer
				{
					Answered = true,
					Spoken = AskText.Of(
						$"متأخرة في الدفع: {PageSay.Ar(behind.Count, Plans)}. أكثرها تأخرًا ⁦{behind[0].Plan.PlanNo}⁩ لـ{behind[0].Plan.Patient} بـ{M(behind[0].T.Behind, behind[0].Cur)}.",
						$"Behind on payment: {PageSay.En(behind.Count, "plan", "plans")}. Furthest behind: {behind[0].Plan.PlanNo} for {behind[0].Plan.PatientName(false)}, {M(behind[0].T.Behind, behind[0].Cur)}."),
					Facts = behind.Take(15).Select(b => ar
						? $"• ⁦{b.Plan.PlanNo}⁩ — {b.Plan.Patient} ({b.Plan.Mrn}) — متأخر {M(b.T.Behind, b.Cur)} منذ {Since(b.T)} — الباقي {M(b.T.Left, b.Cur)}"
						: $"• {b.Plan.PlanNo} — {b.Plan.PatientName(false)} ({b.Plan.Mrn}) — {M(b.T.Behind, b.Cur)} behind since {Since(b.T)} — {M(b.T.Left, b.Cur)} left").ToList(),
					Notes = AskText.Of("المتأخر: العربون والأقساط التي حلّ موعدها، ناقص المدفوع للخطة.", "Behind: the deposit and the instalments already due, less what was paid toward the plan."),
				};
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
			{
				return new PageAnswer { Answered = true, Spoken = AskText.Of("شروط دفع الخطط غير مثبّتة بعد على قاعدة البيانات.", "Plan payment terms are not installed on the database yet.") };
			}
		}

		private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
	}
}
