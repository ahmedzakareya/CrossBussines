using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p140: an analyser's ORU^R01 that names several orders (one OBR each) was filed whole on the FIRST order: the second
	// order's results landed on the first patient's order. Now each order is split off as its own ORU^R01 (MSH-10
	// «control-n», the header and PID kept, that OBR and its OBX only) and filed by the laboratory's one receive path,
	// one after another; one ACK after all of them. A message with one order is filed whole, exactly as before. Pure.
	public class HospitalOruOrdersTests
	{
		private const string Head = "MSH|^~\\&|XN-1|LAB|HIS|HOSP|20261227101500||ORU^R01^ORU_R01|C77|P|2.5.1\r" +
			"PID|1||MRN-100003^^^HOSP||TEST^PATIENT\rPV1|1|O\r";
		private const string Two = Head +
			"ORC|RE|LAB-000101\rOBR|1|LAB-000101||CBC^Blood count\rOBX|1|NM|WBC^WBC||6.1|10*3/uL|||||F\rOBX|2|NM|HGB^Hb||13.2|g/dL|||||F\r" +
			"ORC|RE|LAB-000102\rOBR|2||LAB-000102|GLU^Glucose\rOBX|1|NM|GLU^Glucose||5.4|mmol/L|||||F\r";

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}

		[Fact]
		public void One_order_is_filed_whole_as_before()
		{
			Assert.Null(HospitalHl7.SplitOru(Head + "OBR|1|LAB-000101||CBC\rOBX|1|NM|WBC^WBC||6.1|10*3/uL|||||F\r"));
			Assert.Null(HospitalHl7.SplitOru(Head));
			Assert.Null(HospitalHl7.SplitOru(""));
			Assert.Null(HospitalHl7.SplitOru("not hl7"));
		}

		[Fact]
		public void Without_a_control_id_or_as_another_type_it_is_left_to_the_one_path_which_refuses_it()
		{
				Assert.Null(HospitalHl7.SplitOru(Two.Replace("|C77|", "||")));
			Assert.Null(HospitalHl7.SplitOru(Two.Replace("ORU^R01^ORU_R01", "ORM^O01")));
		}

		[Fact]
		public void Two_orders_become_two_messages_each_with_its_own_results_only()
		{
			var parts = HospitalHl7.SplitOru(Two)!;
			Assert.Equal(2, parts.Count);
			Assert.Equal(new[] { "LAB-000101", "LAB-000102" }, parts.Select(p => p.Accession));   // OBR-2, else OBR-3
			Assert.Equal(new[] { 1, 2 }, parts.Select(p => p.Index));

			var (a, whyA) = HospitalHl7.ParseOru(parts[0].Oru);
			var (b, whyB) = HospitalHl7.ParseOru(parts[1].Oru);
			Assert.Null(whyA); Assert.Null(whyB);
			Assert.Equal("C77-1", a!.MessageId); Assert.Equal("C77-2", b!.MessageId);
			Assert.Equal("XN-1", a.Device); Assert.Equal("XN-1", b.Device);
			Assert.Equal("LAB-000101", a.Placer);
			Assert.Equal("LAB-000102", b.Filler);
			Assert.Equal(new[] { "WBC", "HGB" }, a.Results.Select(o => o.Code));
			Assert.Equal(new[] { "GLU" }, b.Results.Select(o => o.Code));
			// each keeps the message's patient, so the laboratory still checks it against the order
			Assert.Equal(new[] { "MRN-100003" }, a.PatientIds); Assert.Equal(new[] { "MRN-100003" }, b.PatientIds);
			// the ORC are left out, nothing else from another order comes along
			Assert.DoesNotContain("ORC", parts[0].Oru); Assert.DoesNotContain("LAB-000102", parts[0].Oru); Assert.DoesNotContain("LAB-000101", parts[1].Oru);
		}

		[Fact]
		public void Each_order_is_filed_in_turn_by_the_one_path_and_answered_once()
		{
			var l = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalMllpListener.cs")).Replace("\r\n", "\n");   // a Windows checkout is CRLF
			int lab = l.IndexOf("public static async Task<string> LabAsync(", StringComparison.Ordinal);
			int oul = l.IndexOf("if (HospitalHl7.IsOul(raw)) return await OulAsync(", lab, StringComparison.Ordinal);
			int split = l.IndexOf("if (HospitalHl7.SplitOru(raw) is { } orders) return await OrdersAsync(sp, i, ctx, raw, orders, ct, channel);", lab, StringComparison.Ordinal);
			int whole = l.IndexOf("ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);", lab, StringComparison.Ordinal);
			Assert.True(oul > lab && split > oul && whole > split, "OUL first, then several orders, then the whole message");

			int a = l.IndexOf("public static async Task<string> OrdersAsync(", StringComparison.Ordinal);
			var body = l[a..l.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int loop = body.IndexOf("foreach (var o in orders)", StringComparison.Ordinal);
			int recv = body.IndexOf("await svc.ReceiveAsync(ctx, o.Oru, i.ActsAsEmployeeId, nowUtc, ct);", StringComparison.Ordinal);
			int log = body.IndexOf("await LoggedAsync(sp, i, channel, control, code, \"Orders \" + orders.Count + \": \" + string.Join(\"; \", said), ct);", StringComparison.Ordinal);
			int ack = body.IndexOf("return HospitalInterfaceRules.Ack(control, code,", StringComparison.Ordinal);
			Assert.True(loop > 0 && recv > loop && log > recv && ack > log, "each order received (and committed) in turn; logged and answered after all of them");
			Assert.Contains("string code = HospitalHl7.OulCode(acks), control = HospitalInterfaceRules.ControlId(raw) ?? \"\";", body);   // AA all, AE some, AR none
			Assert.DoesNotContain("BeginOrJoinAsync", body, StringComparison.Ordinal);   // each order has its own transaction
			Assert.DoesNotContain("SaveResultsAsync", body, StringComparison.Ordinal);   // no second filing path
		}
	}
}
