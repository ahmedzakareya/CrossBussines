using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H142: what the desk typed in the one search, carried into the registration window. What must never happen:
	//   · a mobile number put in the ID field, or an ID in the mobile field;
	//   · Arabic-Indic digits kept as typed (the patient service accepts 0-9 only, so the save would fail);
	//   · an Arabic name in the English field, or the reverse.
	// ==========================================================================================
	public class HospitalFrontDeskRegisterTests
	{
		[Theory]
		[InlineData("01012345678", null, null, null, "01012345678")]
		[InlineData("+966 55 120 4471", null, null, null, "+966551204471")]
		[InlineData("29001011234567", null, null, "29001011234567", null)]
		[InlineData("٢٩٠٠١٠١١٢٣٤٥٦٧", null, null, "29001011234567", null)]
		[InlineData("٠١٠١٢٣٤٥٦٧٨", null, null, null, "01012345678")]
		[InlineData("أحمد محمد", "أحمد محمد", null, null, null)]
		[InlineData("Ahmed Mohamed", null, "Ahmed Mohamed", null, null)]
		[InlineData("123", null, null, null, null)]   // too short for anything: nothing is guessed
		[InlineData("  ", null, null, null, null)]
		public void The_search_fills_the_right_field(string q, string? name, string? nameEn, string? id, string? phone)
			=> Assert.Equal(new HospitalDeskRegisterPrefill(name, nameEn, id, phone), HospitalDeskRegisterRules.Prefill(q));

		// sg75: opening a file is never one click - the confirm names the patient and what follows (counter or walk-in);
		// a similar file already found keeps its own warning
		[Fact]
		public void Registering_a_patient_asks_first_and_names_the_patient()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var view = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Views", "Hospital", "FrontDesk.cshtml"));
			var save = view[view.IndexOf("function saveRegistration(", StringComparison.Ordinal)..];
			save = save[..save.IndexOf("\n            }", StringComparison.Ordinal)];
			Assert.Contains("cbConfirm(dupHits.length ? W3.dupAsk : ask, ", save);
			Assert.Contains("var who = W3.ar ? (body.name || body.nameEn || '') : (body.nameEn || body.name || '');", save);   // sg76: the screen's language first
			Assert.DoesNotContain("else go();", save);
		}

		// sg76: the walk-in confirm agrees with the patient's sex (neutral words when it is not recorded), and the registration
		// confirm names the patient in the screen's language first
		[Fact]
		public void The_desk_confirms_agree_with_the_patient_and_the_screen_language()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { d!.FullName, "CrossBuy" }.Concat(p).ToArray()));
			var view = Read("Views", "Hospital", "FrontDesk.cshtml");
			Assert.Contains("return s === 'F' ? W.askSlotF : s === 'M' ? W.askSlotM : W.askSlot;", view);
			Assert.DoesNotContain("cbConfirm(W.askSlot.", view);
			Assert.Contains("var who = W3.ar ? (body.name || body.nameEn || '') : (body.nameEn || body.name || '');", view);
			Assert.Contains("data-walkin-name data-sex=\"@pt.Sex\"", Read("Views", "Hospital", "_DeskWalkIn.cshtml"));
			Assert.Contains("data-desk-name data-sex=\"@p.Sex\"", Read("Views", "Hospital", "_DeskCard.cshtml"));
		}
	}
}
