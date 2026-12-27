using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p139: an ECG cart, a Holter station or a nerve function device that sends the same message again (same MSH-10 on
	// the same interface, first one not refused) is answered as the laboratory answers a resend: AA, "Already received:
	// nothing changed", one log line, and the study is not touched (a reported study could never be changed anyway).
	// Pure: no database.
	public class HospitalResendTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
		private static string Src(string p) => File.ReadAllText(Path.Combine(Root(), p)).Replace("\r\n", "\n");   // a Windows checkout is CRLF

		[Theory]
		[InlineData(null, null)]
		[InlineData("", null)]
		[InlineData("MSG-1", "MSG-1")]
		public void The_control_id_is_kept_as_the_log_keeps_it(string? control, string? kept) =>
			Assert.Equal(kept, HospitalInterfaceHealthRules.LoggedId(control));

		[Fact]
		public void A_long_control_id_is_looked_up_by_the_same_60_characters_the_log_wrote()
		{
			string id = new string('7', 75);
			Assert.Equal(60, HospitalInterfaceHealthRules.LoggedId(id)!.Length);
			var i = new HospitalInterface { ID = 4, CompanyId = 1, Code = "ECG-1" };
			Assert.Equal(HospitalInterfaceHealthRules.LoggedId(id), HospitalInterfaceHealthRules.LogRow(i, HospitalInterfaceChannel.Mllp, id, "AA", null, DateTime.UtcNow).MessageId);
		}

		[Fact]
		public void The_answer_and_the_log_text_are_the_laboratorys_own()
		{
			Assert.Equal("Already received: nothing changed", HospitalInterfaceInbound.AlreadyReceived);
			Assert.Contains("\"Already received: nothing changed\"", Src("CrossBuy/BL/Hospital/HospitalLabDeviceService.cs"));
			// translated for the log screen in every language
			foreach (var r in new[] { "", ".ar", ".en", ".fr" })
				Assert.Contains("<data name=\"Already received: nothing changed\"", Src($"CrossBuy/Resources/HospitalResources{r}.resx"));
		}

		[Fact]
		public void Only_a_message_the_interface_took_counts_on_that_interface_and_company()
		{
			var inbound = Src("CrossBuy/BL/Hospital/HospitalMllpListener.cs");
			int at = inbound.IndexOf("public static async Task<bool> ReceivedBeforeAsync(", StringComparison.Ordinal);
			Assert.True(at > 0);
			var body = inbound[at..inbound.IndexOf("\n\t\t}\n", at, StringComparison.Ordinal)];
			Assert.Contains("HospitalInterfaceHealthRules.LoggedId(control) is not string id) return false;", body);   // no control id: never a duplicate
			Assert.Contains("x.CompanyId == i.CompanyId && x.InterfaceId == i.ID && x.MessageId == id && x.Ack != \"AR\"", body);   // a refused one may be sent again
			// both device paths hand the check to their import, with the message's own control id
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(inbound, @"ImportAsync\(ctx, raw, DateTime\.UtcNow, ct, c => ReceivedBeforeAsync\(sp, i, HospitalInterfaceRules\.ControlId\(raw\), c\)\);").Count);
		}

		[Theory]
		[InlineData("CrossBuy/BL/Hospital/HospitalCardiologyService.cs", "public async Task<HospitalEcgImport> ImportAsync(", "Studies(ctx)")]
		[InlineData("CrossBuy/BL/Hospital/HospitalNerveService.cs", "public async Task<HospitalNerveImport> ImportAsync(", "Studies(ctx.CompanyId)")]
		public void The_resend_is_answered_after_the_rights_check_and_before_the_study_is_read(string file, string start, string study)
		{
			var s = Src(file);
			int at = s.IndexOf(start, StringComparison.Ordinal);
			Assert.True(at > 0);
			int rights = s.IndexOf("_access.CanAsync(ctx, HospitalActions.Consult", at, StringComparison.Ordinal);
			int resend = s.IndexOf("if (receivedBefore != null && await receivedBefore(ct)) return new(\"AA\", HospitalInterfaceInbound.AlreadyReceived, null);", at, StringComparison.Ordinal);
			int read = s.IndexOf(study, at, StringComparison.Ordinal);
			Assert.True(rights > at && resend > rights && read > resend, $"{rights} < {resend} < {read}");
			// the Holter branch comes after it too, so a Holter resend keeps no second report
			if (file.Contains("Cardiology")) Assert.True(s.IndexOf("return await HolterAsync(", at, StringComparison.Ordinal) > resend);
		}
	}
}
