using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124 B1: analysers that speak HL7 (IHE LAW) send their results as OUL^R22, specimen by specimen. Each specimen is
	// filed as the ORU^R01 the laboratory already reads, through its one receive path, in its own transaction; the
	// ACK^R22 goes out after all of them. What must never happen: a second filing path, a patient's name or birth date
	// copied into what is stored or answered, an observation about the specimen filed as a result, a resent message
	// filed twice, or the ORU^R01 path changed.
	// ==========================================================================================
	public class HospitalHl7LawTests
	{
		private static readonly DateTime Now = new(2026, 12, 25, 21, 0, 0, DateTimeKind.Utc);

		// two specimens; the patient segment carries a name and a birth date that must go nowhere
		private const string Two =
			"MSH|^~\\&|LAW-SIM|LAB|CROSSBUSINESS|HOSPITAL|20261225210000||OUL^R22^OUL_R22|C77|P|2.5.1\r" +
			"PID|1||MRN-100027||Patient^Test^Alpha||19900506|F\r" +
			"SPM|1|LAB-000018&LAB^LAB-000018||BLD\r" +
			"OBX|1|NM|VOL^Volume||3|mL|||||F\r" +                                  // about the specimen: not a result
			"OBR|1|LAB-000018||CBC\r" +
			"ORC|SC|LAB-000018\r" +
			"OBX|1|NM|WBC#^White cells||6.1|10*3/uL|||||F\r" +
			"OBX|2|NM|HB^Haemoglobin||13.2|g/dL|||||C\r" +
			"SPM|2|^LAB-000099||SER\r" +
			"OBR|1|||HBA1C\r" +
			"OBX|1|NM|A1C-X^HbA1c||5.4|%|||||F\r";

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		[Fact]
		public void Each_specimen_becomes_the_result_message_the_laboratory_already_reads()
		{
			Assert.True(HospitalHl7.IsOul(Two));
			var (specs, device, control, why) = HospitalHl7.SplitOul(Two);
			Assert.Null(why); Assert.Equal("LAW-SIM", device); Assert.Equal("C77", control);
			Assert.Equal(2, specs!.Count);
			Assert.Equal(new[] { "LAB-000018", "LAB-000099" }, specs.Select(s => s.Accession));   // SPM-2's placer id (its first subcomponent), else its filler id
			var (a, wa) = HospitalHl7.ParseOru(specs[0].Oru);
			Assert.Null(wa);
			Assert.Equal("LAW-SIM", a!.Device); Assert.Equal("C77-1", a.MessageId); Assert.Equal("ORU^R01", a.Type); Assert.Equal("LAB-000018", a.Placer);
			Assert.Equal(new[] { "WBC#", "HB" }, a.Results.Select(o => o.Code));        // the specimen's own OBX (VOL) is not a result
			Assert.Equal(new[] { "F", "C" }, a.Results.Select(o => o.Status));           // a correction goes the existing way
			Assert.All(a.Results, o => Assert.True(HospitalHl7.Files(o)));
			var (b, _) = HospitalHl7.ParseOru(specs[1].Oru);
			Assert.Equal("C77-2", b!.MessageId); Assert.Equal("LAB-000099", b.Placer); Assert.Equal(new[] { "A1C-X" }, b.Results.Select(o => o.Code));
			// nothing of the patient segment reaches what is filed and stored
			foreach (var s in specs)
				foreach (var leak in new[] { "PID", "Patient", "Alpha", "19900506", "MRN-100027" })
					Assert.DoesNotContain(leak, s.Oru, StringComparison.Ordinal);
		}

		[Fact]
		public void A_resent_message_has_the_same_ids_so_the_existing_duplicate_check_takes_it()
		{
			var first = HospitalHl7.SplitOul(Two).Specimens!.Select(s => HospitalHl7.ParseOru(s.Oru).Message!.MessageId).ToList();
			var again = HospitalHl7.SplitOul("\u000B" + Two + "\u001C\r").Specimens!.Select(s => HospitalHl7.ParseOru(s.Oru).Message!.MessageId).ToList();
			Assert.Equal(first, again);
			// the receive path's duplicate check keys on the device and MSH-10, unchanged
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			Assert.Contains("x.Device == row.Device && x.MessageId == row.MessageId && x.Status != HospitalDeviceMessageStatus.Refused && x.Status != HospitalDeviceMessageStatus.Duplicate", svc, StringComparison.Ordinal);
			// a duplicate is answered AA (AckCode), so the analyser stops resending
			Assert.Equal("AA", HospitalInterfaceRules.AckCode(HospitalDeviceMessageStatus.Duplicate));
		}

		[Fact]
		public void One_specimen_refused_and_one_filed_is_answered_AE_with_an_ERR_naming_only_the_refused_one()
		{
			Assert.Equal("AE", HospitalHl7.OulCode(new[] { "AA", "AR" }));
			Assert.Equal("AA", HospitalHl7.OulCode(new[] { "AA", "AA" }));
			Assert.Equal("AR", HospitalHl7.OulCode(new[] { "AR", "AR" }));
			Assert.Equal("AE", HospitalHl7.OulCode(new[] { "AA", "AE" }));
			var ack = HospitalHl7.AckR22("LAW-SIM", "C77", "AE", new[] { new HospitalOulError(2, "LAB-000099", HospitalHl7.NoOrder) }, Now);
			var seg = ack.Split('\r', StringSplitOptions.RemoveEmptyEntries);
			Assert.StartsWith("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|LAW-SIM||20261225210000||ACK^R22^ACK|ACK", seg[0], StringComparison.Ordinal);
			Assert.EndsWith("|P|2.5.1", seg[0], StringComparison.Ordinal);
			Assert.Equal("MSA|AE|C77", seg[1]);
			Assert.Equal("ERR||SPM^2^2|204^Unknown key identifier^HL70357|E||||LAB-000099: No order has this accession number", seg[2]);
			Assert.Equal(3, seg.Length);
			// any other refusal is an application error; the reason's own separators are escaped
			Assert.Contains("|207^Application internal error^HL70357|E||||LAB-1: unit 10\\S\\3 \\F\\ x", HospitalHl7.AckR22("D", "C", "AE", new[] { new HospitalOulError(1, "LAB-1", "unit 10^3 | x") }, Now), StringComparison.Ordinal);
			// the receive path's own words for an unknown order are the ones the code looks for
			Assert.Contains("order == null ? \"No order has this accession number\"", Src("BL", "Hospital", "HospitalLabDeviceService.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void A_specimen_whose_message_names_another_patient_is_refused_and_nothing_is_filed()
		{
			// PID-3 read in every repetition, never put into what is filed
			var specs = HospitalHl7.SplitOul("MSH|^~\\&|LAW-SIM||||||OUL^R22|C9|P|2.5.1\rPID|1||X-1^^^OTHER^PI~MRN-100027^^^H^MR||Name^A\rSPM|1|LAB-1\rOBR|1|LAB-1\rOBX|1|NM|X||1|u|||||F\r").Specimens!;
			Assert.Equal(new[] { "X-1", "MRN-100027" }, specs[0].PatientIds);
			Assert.DoesNotContain("MRN-100027", specs[0].Oru, StringComparison.Ordinal);
			Assert.False(HospitalHl7.PatientDiffers(specs[0].PatientIds, "MRN-100027"));
			Assert.False(HospitalHl7.PatientDiffers(specs[0].PatientIds, "mrn-100027"));
			Assert.True(HospitalHl7.PatientDiffers(specs[0].PatientIds, "MRN-100031"));
			Assert.False(HospitalHl7.PatientDiffers(Array.Empty<string>(), "MRN-100031"));   // no patient named: judged by the accession, as an ORU^R01 is
			Assert.False(HospitalHl7.PatientDiffers(specs[0].PatientIds, null));             // no such order: the receive path refuses it (204)
			Assert.Equal("204^Unknown key identifier^HL70357", HospitalHl7.ErrCode(HospitalHl7.PatientMismatch).Split('|')[0]);
			var ack = HospitalHl7.AckR22("LAW-SIM", "C9", "AR", new[] { new HospitalOulError(1, "LAB-1", HospitalHl7.PatientMismatch) }, Now);
			Assert.Contains("ERR||SPM^1^2|204^Unknown key identifier^HL70357|E||||LAB-1: The patient does not match the order", ack, StringComparison.Ordinal);
			Assert.DoesNotContain("MRN", ack, StringComparison.Ordinal);
			// the check runs before the receive path and skips it: nothing filed for that specimen
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			int a = l.IndexOf("public static async Task<string> OulAsync(", StringComparison.Ordinal);
			var body = l[a..l.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int chk = body.IndexOf("if (HospitalHl7.PatientDiffers(s.PatientIds, mrn))", StringComparison.Ordinal);
			int skip = body.IndexOf("continue;", chk, StringComparison.Ordinal);
			int recv = body.IndexOf("await svc.ReceiveAsync(", StringComparison.Ordinal);
			Assert.True(chk > 0 && skip > chk && recv > skip, "the patient is checked first, and a mismatch skips the filing");
			Assert.Contains("o.CompanyId == ctx.CompanyId && o.AccessionNo == s.Accession", body, StringComparison.Ordinal);
			Assert.Contains("db.HospitalPatients.Where(p => p.CompanyId == ctx.CompanyId)", body, StringComparison.Ordinal);
		}

		[Fact]
		public void A_message_that_cannot_be_read_is_refused_with_its_reason()
		{
			Assert.Equal("The message names no specimen (SPM)", HospitalHl7.SplitOul("MSH|^~\\&|LAW-SIM||||||OUL^R22|C1|P|2.5.1\rOBR|1|LAB-1\r").Refusal);
			Assert.Equal("The message has no control id (MSH-10)", HospitalHl7.SplitOul("MSH|^~\\&|LAW-SIM||||||OUL^R22||P|2.5.1\rSPM|1|LAB-1\r").Refusal);
			Assert.Equal("The message names no sending device (MSH-3)", HospitalHl7.SplitOul("MSH|^~\\&|||||||OUL^R22|C1|P|2.5.1\rSPM|1|LAB-1\r").Refusal);
			Assert.False(HospitalHl7.IsOul("MSH|^~\\&|D||||||ORU^R01|C1|P|2.5\r"));
			Assert.False(HospitalHl7.IsOul("not hl7"));
			// a specimen with no result is filed by nobody: the receive path refuses it ("holds no results")
			var (specs, _, _, _) = HospitalHl7.SplitOul("MSH|^~\\&|LAW-SIM||||||OUL^R22|C1|P|2.5.1\rSPM|1|LAB-1\rOBX|1|NM|VOL||3|mL|||||F\r");
			Assert.Equal("The message holds no results (OBX)", HospitalHl7.ParseOru(specs![0].Oru).Refusal);
			// the accession falls back to the order's number when SPM-2 is empty
			Assert.Equal("LAB-7", HospitalHl7.SplitOul("MSH|^~\\&|D||||||OUL^R22|C1|P|2.5.1\rSPM|1|\rOBR|1|LAB-7\rOBX|1|NM|X||1|u|||||F\r").Specimens![0].Accession);
		}

		[Fact]
		public void Each_specimen_files_through_the_one_receive_path_before_the_answer_and_the_ORU_path_is_unchanged()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			int a = l.IndexOf("public static async Task<string> OulAsync(", StringComparison.Ordinal);
			var body = l[a..l.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int loop = body.IndexOf("foreach (var s in specs)", StringComparison.Ordinal);
			int recv = body.IndexOf("await svc.ReceiveAsync(ctx, s.Oru, i.ActsAsEmployeeId, nowUtc, ct);", StringComparison.Ordinal);
			int ack = body.IndexOf("return HospitalHl7.AckR22(device, control, code, errors, nowUtc);", StringComparison.Ordinal);
			Assert.True(loop > 0 && recv > loop && ack > recv, "each specimen is received (and committed) in turn, the answer after all of them");
			Assert.DoesNotContain("BeginOrJoinAsync", body, StringComparison.Ordinal);   // no transaction around the loop: each specimen has its own
			Assert.DoesNotContain("SaveResultsAsync", body, StringComparison.Ordinal);   // no second filing path
			// the ORU^R01 path: the same lines as before, only the OUL turn added in front
			int la = l.IndexOf("public static async Task<string> LabAsync(", StringComparison.Ordinal);
			var lab = l[la..l.IndexOf("\n\t\t}\n", la, StringComparison.Ordinal)];
			Assert.Equal(
				"public static async Task<string> LabAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)\n\t\t{\n" +
				"\t\t\traw = Unframe(raw);\n" +
				"\t\t\tif (HospitalHl7.IsOul(raw)) return await OulAsync(sp, i, ctx, raw, ct, channel);   // p124 B1: an analyser speaking IHE LAW\n" +
				"\t\t\tvar r = await ActivatorUtilities.CreateInstance<HospitalLabDeviceService>(sp).ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);\n" +
				"\t\t\tstring control = HospitalInterfaceRules.ControlId(raw) ?? \"\";\n" +
				"\t\t\tif (!r.Ok) return await LoggedAsync(sp, i, channel, control, \"AR\", r.Error, ct);\n" +
				"\t\t\tvar m = await sp.GetRequiredService<CrossDbContext>().Set<HospitalDeviceMessage>().AsNoTracking()\n" +
				"\t\t\t\t.Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);\n" +
				"\t\t\treturn await LoggedAsync(sp, i, channel, control, HospitalInterfaceRules.AckCode(m?.Status ?? \"\"), m?.Detail, ct);", lab);
			// ParseOru still reads only ORU^R01
			Assert.Equal("Only result messages (ORU^R01) are read", HospitalHl7.ParseOru(Two).Refusal);
			// the log line names specimens and outcomes, never the patient
			Assert.Contains("\"Specimens \" + specs.Count + \": \" + string.Join(\"; \", said)", body, StringComparison.Ordinal);
		}
	}
}
