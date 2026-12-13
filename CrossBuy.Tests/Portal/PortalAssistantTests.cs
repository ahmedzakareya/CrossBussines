using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Portal;
using CrossBuy.Models.Context.Portal;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests.Portal
{
	// The client portal's assistant (BL/Portal/PortalAssistant.cs, PortalActs.cs). The writers are the
	// portal's own services, called, never changed. Pinned here: which sentences reach which act, how the
	// sentence is read, and the gate — capability on BOTH phases, a plan kept for ONE portal user and
	// taken once.
	public class PortalAssistantTests
	{
		// ---- fakes: the portal identity and the portal's read/write service -------------------------

		private sealed class Me : IPortalContextAccessor
		{
			public PortalContext? Current;
			public Task<PortalContext?> TryGetCurrentAsync(CancellationToken ct = default) => Task.FromResult(Current);
		}

		private sealed class Data : IPortalDataService
		{
			public List<PortalQuotation> Quotes = new();
			public List<(int id, bool accept)> Answers = new();
			public List<(int? quote, string? msg)> Contacts = new();
			public Task<PortalHome?> HomeAsync(CancellationToken ct = default) => Task.FromResult<PortalHome?>(
				new PortalHome("ZZ Customer", Quotes.Count(q => q.AwaitingResponse), 0, 1, 12.5m, Quotes, Array.Empty<PortalInvoice>()));
			public Task<IReadOnlyList<PortalQuotation>> QuotationsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PortalQuotation>>(Quotes);
			public Task<IReadOnlyList<PortalProject>> ProjectsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PortalProject>>(Array.Empty<PortalProject>());
			public Task<IReadOnlyList<PortalInvoice>> InvoicesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PortalInvoice>>(Array.Empty<PortalInvoice>());
			public Task<PortalDecisionResult> RespondToQuotationAsync(int quotationId, bool accept, CancellationToken ct = default)
			{ Answers.Add((quotationId, accept)); return Task.FromResult(PortalDecisionResult.Accepted(accept ? "Accepted" : "Rejected")); }
			public Task<PortalIdentityCard?> IdentityAsync(CancellationToken ct = default) => Task.FromResult<PortalIdentityCard?>(null);
			public Task<PortalDecisionResult> RequestContactAsync(int? quotationId, string? message, CancellationToken ct = default)
			{ Contacts.Add((quotationId, message)); return Task.FromResult(PortalDecisionResult.Accepted(PortalContactRequestStatus.Requested)); }
		}

		private static PortalContext Ctx(int user, params string[] caps) => new(1, 77, user, caps);

		private static PortalQuotation Quote(int id, string no, bool awaiting = true, string status = "Sent")
			=> new(id, no, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), 1250m, status, awaiting, CanRespond: awaiting, CanRequestContact: true);

		private static (PortalAssistant ai, Me me, Data data) Host(PortalContext? ctx)
		{
			var me = new Me { Current = ctx };
			var data = new Data();
			var sp = new ServiceCollection().BuildServiceProvider();
			var acts = new IPortalAct[] { new PortalQuotationAcceptAct(data), new PortalQuotationRejectAct(data), new PortalContactAct(data), new PortalSupportAct(sp) };
			return (new PortalAssistant(me, data, acts, new MemoryCache(new MemoryCacheOptions()), sp), me, data);
		}

		private static readonly IPortalAct[] Catalogue =
		{
			new PortalQuotationAcceptAct(new Data()), new PortalQuotationRejectAct(new Data()),
			new PortalContactAct(new Data()), new PortalSupportAct(new ServiceCollection().BuildServiceProvider()),
		};

		private static string? Reached(string text) => PortalAssistant.Named(text, Catalogue)?.Key;

		// ---- which sentence reaches which act ---------------------------------------------------------

		[Theory]
		[InlineData("أقبل عرض السعر رقم QT-0012", "portal.quotation.accept")]
		[InlineData("انا موافق على العرض", "portal.quotation.accept")]
		[InlineData("accept quotation QT-0012", "portal.quotation.accept")]
		[InlineData("ارفض عرض السعر الأخير", "portal.quotation.reject")]
		[InlineData("لا أوافق على العرض", "portal.quotation.reject")]
		[InlineData("مش موافق على عرض السعر ده", "portal.quotation.reject")]
		[InlineData("decline the offer please", "portal.quotation.reject")]
		[InlineData("اطلب أن يتواصلوا معي بخصوص عرض السعر 12", "portal.contact.request")]
		[InlineData("ابي احد يكلمني عن العرض", "portal.contact.request")]
		[InlineData("please call me about the delivery", "portal.contact.request")]
		[InlineData("افتح طلب دعم: الفاتورة الأخيرة فيها خطأ في الكمية", "portal.support.open")]
		[InlineData("عندي مشكلة في الفاتورة الأخيرة", "portal.support.open")]
		[InlineData("open a ticket: the delivery arrived damaged", "portal.support.open")]
		public void The_sentence_reaches_its_act(string text, string act) => Assert.Equal(act, Reached(text));

		[Theory]
		// Questions about the account are not instructions.
		[InlineData("كم المبلغ المستحق علي؟")]
		[InlineData("ما هي عروض الأسعار عندي")]
		[InlineData("عرض")]
		[InlineData("show me my invoices")]
		public void A_question_reaches_no_act(string text) => Assert.Null(Reached(text));

		// ---- reading the sentence ---------------------------------------------------------------------

		[Theory]
		[InlineData("أقبل عرض السعر رقم QT-0012", "QT-0012")]
		[InlineData("اقبل العرض ١٢", "12")]
		[InlineData("أقبل عرض السعر", null)]
		[InlineData("أقبل عرض السعر QT-0012 _55", "QT-0012")]   // a pressed choice's id is not read as the number
		public void The_number_is_read(string text, string? no) => Assert.Equal(no, PortalAssistant.NumberIn(text));

		[Theory]
		[InlineData("QT-0012", "12", true)]
		[InlineData("QT-0012", "qt-0012", true)]
		[InlineData("QT-0112", "12", false)]
		[InlineData("QT-0012", "SO-12", false)]
		public void A_number_matches_only_its_own(string stored, string said, bool same) => Assert.Equal(same, PortalAssistant.SameNumber(stored, said));

		[Fact]
		public void A_pressed_choice_token_is_read_and_removed()
		{
			Assert.Equal(55, PortalAssistant.TokenIn("أقبل عرض السعر QT-0012 _55"));
			Assert.Equal("أقبل عرض السعر QT-0012", PortalAssistant.WithoutToken("أقبل عرض السعر QT-0012 _55"));
			Assert.Null(PortalAssistant.TokenIn("أقبل عرض السعر QT_0012"));
		}

		[Theory]
		[InlineData("اطلب أن يتواصلوا معي بخصوص موعد التوريد", "موعد التوريد")]
		[InlineData("please call me about the delivery.", "the delivery")]
		[InlineData("كلموني", null)]
		[InlineData("اطلب أن يتواصلوا معي بخصوص عرض السعر 2006 لتعديل الكمية", "لتعديل الكمية")]
		[InlineData("call me about quotation QT-2026-02006", null)]
		public void The_contact_message_is_read(string text, string? msg) => Assert.Equal(msg, PortalContactAct.MessageIn(text));

		[Theory]
		[InlineData("افتح طلب دعم: الفاتورة الأخيرة فيها خطأ في الكمية", "الفاتورة الأخيرة فيها خطأ في الكمية")]
		[InlineData("افتح تذكرة بخصوص تأخر التوريد", "تأخر التوريد")]
		[InlineData("عندي مشكلة في الفاتورة الأخيرة", "عندي مشكلة في الفاتورة الأخيرة")]
		[InlineData("افتح طلب دعم", "")]
		public void The_support_description_is_read(string text, string body) => Assert.Equal(body, PortalSupportAct.BodyIn(text));

		[Fact]
		public void A_support_subject_is_short()
		{
			var s = PortalSupportAct.SubjectOf(string.Join(" ", Enumerable.Repeat("كلمة", 30)));
			Assert.True(s.Split(' ').Length <= 8 && s.Length <= 81);
		}

		// ---- the gate ---------------------------------------------------------------------------------

		[Fact]
		public async Task Without_the_capability_the_act_is_refused_by_name_and_nothing_is_kept()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations));   // the default grant: may read, not answer
			data.Quotes.Add(Quote(12, "QT-0012"));
			var plan = await ai.PlanAsync("أقبل عرض السعر QT-0012");
			Assert.Equal(AskRefusal.NotPermitted, plan.Refusal);
			Assert.False(plan.Ready);
			Assert.Empty(data.Answers);
		}

		[Fact]
		public async Task A_confirmed_plan_runs_once_through_the_portal_service()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations));
			data.Quotes.Add(Quote(12, "QT-0012"));
			var plan = await ai.PlanAsync("أقبل عرض السعر QT-0012");
			Assert.True(plan.Ready);
			Assert.Equal(PageUndo.Final, plan.Undo);   // stamped from the act: a contractual answer
			Assert.Empty(data.Answers);                // planning wrote nothing

			Assert.True((await ai.RunAsync(plan.Id)).Ok);
			Assert.Equal(new[] { (12, true) }, data.Answers);

			var again = await ai.RunAsync(plan.Id);    // a double click
			Assert.False(again.Ok);
			Assert.Equal("plan_expired", again.Code);
			Assert.Single(data.Answers);
		}

		[Fact]
		public async Task A_withdrawn_capability_stops_the_run()
		{
			var (ai, me, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations));
			data.Quotes.Add(Quote(12, "QT-0012"));
			var plan = await ai.PlanAsync("ارفض عرض السعر QT-0012");
			Assert.True(plan.Ready);

			me.Current = Ctx(5, PortalCapabilities.ViewQuotations);   // the company withdrew it meanwhile
			var done = await ai.RunAsync(plan.Id);
			Assert.False(done.Ok);
			Assert.Equal("not_permitted", done.Code);
			Assert.Empty(data.Answers);
		}

		[Fact]
		public async Task Another_portal_user_cannot_run_the_plan()
		{
			var (ai, me, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations));
			data.Quotes.Add(Quote(12, "QT-0012"));
			var plan = await ai.PlanAsync("أقبل عرض السعر QT-0012");

			me.Current = Ctx(6, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations);
			Assert.Equal("plan_expired", (await ai.RunAsync(plan.Id)).Code);
			Assert.Empty(data.Answers);
		}

		[Fact]
		public async Task No_portal_identity_reaches_nothing()
		{
			var (ai, _, data) = Host(null);
			Assert.Equal(AskRefusal.NotPermitted, (await ai.PlanAsync("أقبل عرض السعر")).Refusal);
			Assert.False((await ai.ReportAsync()).Answered);
			Assert.Empty(await ai.ActionsAsync());
			Assert.Empty(data.Answers);
		}

		[Fact]
		public async Task Two_open_quotations_are_never_guessed()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations));
			data.Quotes.Add(Quote(12, "QT-0012"));
			data.Quotes.Add(Quote(13, "QT-0013"));
			var plan = await ai.PlanAsync("أقبل عرض السعر");
			Assert.False(plan.Ready);
			Assert.Equal(2, plan.Choices.Count);
			Assert.All(plan.Choices, c => Assert.Matches(@"_1[23]$", c.Question));

			// Pressing one re-asks with its id, which is only a filter over this customer's own rows.
			var picked = await ai.PlanAsync(plan.Choices.First(c => c.Question.EndsWith("_13")).Question);
			Assert.True(picked.Ready);
			Assert.Equal("13", picked.Parameters["id"]);

			var foreign = await ai.PlanAsync("أقبل عرض السعر QT-0099 _99");   // not this customer's
			Assert.False(foreign.Ready);
		}

		[Fact]
		public async Task An_answered_quotation_is_marked_under_its_field()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RespondToQuotations));
			data.Quotes.Add(Quote(12, "QT-0012", awaiting: false, status: "Accepted"));
			var plan = await ai.PlanAsync("ارفض عرض السعر QT-0012");
			Assert.False(plan.Ready);
			Assert.NotNull(plan.Fields.Single(f => f.Key == "quote").Problem);
		}

		[Fact]
		public async Task A_contact_request_carries_the_checked_quotation_and_the_words()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.RequestContact));
			data.Quotes.Add(Quote(12, "QT-0012"));
			var plan = await ai.PlanAsync("اطلب أن يتواصلوا معي بخصوص عرض السعر 12");
			Assert.True(plan.Ready);
			Assert.True((await ai.RunAsync(plan.Id)).Ok);
			Assert.Equal(12, data.Contacts.Single().quote);

			var unknown = await ai.PlanAsync("اطلب أن يتواصلوا معي بخصوص عرض السعر 99");
			Assert.False(unknown.Ready);   // a number that is not theirs is refused, not dropped
		}

		[Fact]
		public async Task A_support_request_without_a_description_is_not_runnable()
		{
			var (ai, _, _) = Host(Ctx(5));   // no capability needed: the Support screen needs none
			var plan = await ai.PlanAsync("افتح طلب دعم");
			Assert.False(plan.Ready);
			Assert.NotNull(plan.Fields.Single(f => f.Key == "body").Problem);
		}

		[Fact]
		public async Task Only_granted_acts_are_offered()
		{
			var (ai, _, _) = Host(Ctx(5, PortalCapabilities.ViewQuotations));
			Assert.Equal(new[] { "portal.support.open" }, (await ai.ActionsAsync()).Select(a => a.Key).ToArray());
		}

		[Fact]
		public async Task A_question_is_answered_from_the_account_not_planned()
		{
			var (ai, _, data) = Host(Ctx(5, PortalCapabilities.ViewQuotations, PortalCapabilities.ViewInvoices));
			data.Quotes.Add(Quote(12, "QT-0012"));
			System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("ar");
			var (isAct, reply) = await ai.ConverseAsync("كم المبلغ المستحق علي؟");
			Assert.False(isAct);
			Assert.Contains("12.5", reply.Ar);
			Assert.True((await ai.ConverseAsync("أقبل عرض السعر QT-0012")).IsAct);
		}
	}
}
