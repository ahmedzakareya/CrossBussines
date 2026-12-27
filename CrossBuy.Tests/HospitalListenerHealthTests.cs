using System.Net.Sockets;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// p138 — listener health. DATABASE-FREE: why a port did not open (from the socket's own error, in plain words), the
	/// state the listener leaves, the quiet span and its default, the assistant's reading of the question and its lines,
	/// the words in every language, and that the key is never carried or shown — read from the code and the view.
	public class HospitalListenerHealthTests
	{
		private static string Src(string rel) => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", rel));
		private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

		[Theory]
		[InlineData(SocketError.AddressAlreadyInUse, HospitalListenState.PortInUse)]
		[InlineData(SocketError.AddressNotAvailable, HospitalListenState.NotOnThisServer)]
		[InlineData(SocketError.AccessDenied, HospitalListenState.NoPermission)]
		[InlineData(SocketError.NetworkDown, HospitalListenState.Failed)]
		public void A_port_that_did_not_open_says_why_from_the_socket(SocketError code, string problem) =>
			Assert.Equal(problem, HospitalListenState.ProblemOf(new SocketException((int)code)));

		[Fact]
		public void Any_other_failure_is_the_plain_could_not_open() =>
			Assert.Equal(HospitalListenState.Failed, HospitalListenState.ProblemOf(new InvalidOperationException("boom")));

		[Fact]
		public void The_listener_leaves_its_state_by_port()
		{
			Assert.Null(HospitalListenState.Of(65011));
			HospitalListenState.Down(65011, HospitalListenState.PortInUse, Now);
			Assert.Equal(new HospitalListenState.Status(false, Now, HospitalListenState.PortInUse), HospitalListenState.Of(65011));
			HospitalListenState.Up(65011, Now.AddMinutes(1));
			Assert.Equal(new HospitalListenState.Status(true, Now.AddMinutes(1), null), HospitalListenState.Of(65011));
		}

		[Fact]
		public void The_listen_loop_sets_the_state_when_it_starts()
		{
			var src = Src(Path.Combine("BL", "Hospital", "HospitalMllpListener.cs"));
			int listen = src.IndexOf("private async Task ListenAsync", StringComparison.Ordinal);
			int serve = src.IndexOf("private async Task ServeAsync", listen, StringComparison.Ordinal);
			var body = src[listen..serve];
			Assert.Contains("HospitalListenState.Down(l.Port, HospitalListenState.ProblemOf(ex)", body);
			Assert.Contains("HospitalListenState.Up(l.Port", body);
			Assert.True(body.IndexOf("HospitalListenState.Up", StringComparison.Ordinal) > body.IndexOf("tcp.Start()", StringComparison.Ordinal));
		}

		[Theory]
		[InlineData(true, 0, null, 24, false)]      // opened now, nothing yet
		[InlineData(true, -25, null, 24, true)]     // opened 25 h ago, nothing since
		[InlineData(true, -48, -2, 24, false)]      // a message 2 h ago
		[InlineData(true, -48, -30, 24, true)]      // the last one 30 h ago
		[InlineData(true, -48, -30, 48, false)]     // the interface's own span is longer
		[InlineData(false, -48, -30, 24, false)]    // not listening: said as not listening, not as quiet
		public void Quiet_means_open_and_nothing_within_the_span(bool listening, int sinceH, int? lastH, int span, bool quiet) =>
			Assert.Equal(quiet, HospitalListenerHealth.IsQuiet(listening, Now.AddHours(sinceH), lastH is int h ? Now.AddHours(h) : null, span, Now));

		[Theory]
		[InlineData(null, 24)]
		[InlineData(0, 24)]
		[InlineData(6, 6)]
		public void The_span_is_the_interfaces_alarm_else_24_hours(int? watch, int span) => Assert.Equal(span, HospitalListenerHealth.SpanOf(watch));

		[Fact]
		public void The_key_is_carried_only_as_configured()
		{
			var props = typeof(HospitalListenerLine).GetProperties();
			Assert.DoesNotContain(props, p => p.Name.Contains("Key", StringComparison.Ordinal) && p.PropertyType != typeof(bool));
			var view = Src(Path.Combine("Views", "Hospital", "Interfaces.cshtml"));
			Assert.Contains("ln.KeyConfigured ? T[\"configured\"]", view);
			Assert.DoesNotContain("ln.Key)", view);
			Assert.DoesNotContain("l.Key)", Src(Path.Combine("BL", "Platform", "Ai", "Pages", "HospitalListenerAnswers.cs")));
		}

		[Fact]
		public void The_screen_says_the_reason_and_the_quiet_line_in_red()
		{
			var view = Src(Path.Combine("Views", "Hospital", "Interfaces.cshtml"));
			Assert.Contains("@T[\"listen:\" + (ln.Problem ?? HospitalListenState.NotStarted)]", view);
			Assert.Contains("ln.Quiet ? \"text-danger fw-semibold\"", view);
			Assert.Contains("T[\"No message since {0}\"", view);
			Assert.DoesNotContain("ex.Message", view);
			// the 24 h fallback is labelled, so a manager knows the interface's alarm changes it
			Assert.Contains("ln.DefaultSpan ? T[\"default {0} hours\", ln.QuietHours] : T[\"Alarm after {0} h\", ln.QuietHours]", view);
			Assert.Contains("watch.GetValueOrDefault(i.ID) is not (int and > 0)", Src(Path.Combine("BL", "Hospital", "HospitalListenerHealth.cs")));
		}

		[Fact]
		public void Every_reason_and_line_has_words_in_every_language()
		{
			var keys = HospitalListenState.Problems.Select(p => "listen:" + p)
				.Concat(new[] { "default {0} hours", "Listening port", "listening since {0}", "not listening", "configured", "Last message {0} ({1})", "No message since {0}" }).ToList();
			foreach (var suffix in new[] { "", ".ar", ".en", ".fr" })
			{
				var doc = XDocument.Parse(Src(Path.Combine("Resources", $"HospitalResources{suffix}.resx")));
				var values = doc.Root!.Elements("data").GroupBy(d => (string)d.Attribute("name")!).ToDictionary(g => g.Key, g => (string?)g.First().Element("value") ?? "");
				foreach (var k in keys) Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(k)), $"{suffix}: {k}");
				if (suffix == ".ar")
				{
					Assert.Equal("المنفذ مستخدم", values["listen:" + HospitalListenState.PortInUse]);
					Assert.Equal("لا رسائل منذ {0}", values["No message since {0}"]);
					Assert.Equal("افتراضي {0} ساعة", values["default {0} hours"]);
				}
			}
		}

		[Theory]
		[InlineData("هل جهاز التحاليل متصل؟", true)]
		[InlineData("هل الأجهزة متصلة الآن", true)]
		[InlineData("هل منفذ المحلل يستمع؟", true)]
		[InlineData("is the analyser connected?", true)]
		[InlineData("آخر قراءات المريض المنزلية MRN-100042", false)]
		[InlineData("جهاز الضغط عند المريض", false)]
		[InlineData("", false)]
		public void The_assistant_hears_the_question(string q, bool asks) => Assert.Equal(asks, HospitalListenerAnswers.AsksConnected(q));

		[Fact]
		public void The_assistant_says_why_a_port_is_closed_and_when_one_is_quiet()
		{
			var closed = new HospitalListenerLine("ASTM-XN-1", "XN", "ASTM", "127.0.0.1", 2576, true, false, HospitalListenState.PortInUse, Now, null, null, 24, false);
			Assert.Contains("لا يستمع — المنفذ مستخدم", HospitalListenerAnswers.Line(closed).Ar);
			Assert.Contains("not listening — the port is in use", HospitalListenerAnswers.Line(closed).En);
			var quiet = new HospitalListenerLine("POCT-GLU-1", "GLU", "POCT1A", "127.0.0.1", 2577, true, true, null, Now.AddHours(-50), Now.AddHours(-30), "AA", 24, true);
			Assert.Contains("لا رسائل منذ أكثر من ⁦24⁩ ساعة", HospitalListenerAnswers.Line(quiet).Ar);
			Assert.Contains("(⁦AA⁩)", HospitalListenerAnswers.Line(quiet).Ar);
			Assert.DoesNotContain("الافتراضية", HospitalListenerAnswers.Line(quiet).Ar);
			Assert.Contains("المدة الافتراضية", HospitalListenerAnswers.Line(quiet with { DefaultSpan = true }).Ar);
			Assert.Equal("لم يبدأ الاستماع بعد", HospitalListenerAnswers.Why(null).Ar);
			foreach (var p in HospitalListenState.Problems) Assert.False(string.IsNullOrWhiteSpace(HospitalListenerAnswers.Why(p).Ar));
		}

		[Fact]
		public void The_assistant_answers_under_the_screens_own_right()
		{
			var src = Src(Path.Combine("BL", "Platform", "Ai", "Pages", "HospitalListenerAnswers.cs"));
			Assert.Contains("CanAsync(ctx, HospitalActions.Manage, null, ct)", src);
			Assert.Contains("HospitalListenerHealth.ReadAsync(", src);
			Assert.Contains("HospitalListenerHealth.ReadAsync(", Src(Path.Combine("Controllers", "HospitalController.Interfaces.cs")));
			Assert.Contains("HospitalListenerAnswers.AnswerAsync(_sp, ctx, question, ct)", Src(Path.Combine("BL", "Platform", "Ai", "Pages", "FrontDeskPage.cs")));
		}
	}
}
