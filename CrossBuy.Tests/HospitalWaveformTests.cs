using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL phase 4c — a bedside monitor's live waveforms. What must never happen: a waveform message filed as a set
	// of vital signs for the nurse (or the other way round), a trace read at the wrong speed, a value that is not a
	// number drawn as one, a reader handed seconds that are long gone or the same piece twice, a stream that keeps
	// claiming to be live after the monitor stopped, or a demonstration stream with a seam or an overlap.
	// ==========================================================================================
	public class HospitalWaveformTests
	{
		private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

		private static string Sim(double seconds = 2, int hz = 125) => HospitalWaveRules.Simulated("SIM-1", "MRN-100003", "ICU-01", Now, seconds, 80, 16, 97, hz);

		[Fact]
		public void A_waveform_message_is_told_apart_from_a_set_of_vital_signs()
		{
			Assert.True(HospitalWaveRules.IsLive(Sim()));
			string vitals = HospitalDeviceSimulatorRules.Vitals("C1", "MRN-100003", "ICU-01", Now, new Random(1));
			Assert.False(HospitalWaveRules.IsLive(vitals));
			Assert.False(HospitalWaveRules.IsLive(null));
			Assert.False(HospitalWaveRules.IsLive("OBX|1|NA|131330^MDC_ECG_ELEC_POTL_II^MDC||1^2^3"));   // no MSH: not HL7
		}

		[Fact]
		public void The_simulated_monitor_reads_back_whole()
		{
			var (m, why) = HospitalWaveRules.Parse(Sim());
			Assert.Null(why);
			Assert.Equal("MRN-100003", m!.Mrn);
			Assert.Equal("ICU-01", m.Bed);
			Assert.Equal(new[] { HospitalWaveRules.EcgII, HospitalWaveRules.Pleth, HospitalWaveRules.Resp }, m.Strips.Select(s => s.Lead));
			Assert.All(m.Strips, s => { Assert.Equal(125, s.Hz); Assert.Equal(250, s.Samples.Length); });
			Assert.Equal("uV", m.Strips[0].Unit);
			Assert.Equal((80, 97, 16), (m.HeartRate!.Value, m.SpO2!.Value, m.RespRate!.Value));
			Assert.True(HospitalDeviceSimulatorRules.IsSimulated(m.Device));
		}

		[Fact]
		public void The_sample_rate_follows_its_own_trace_and_defaults_when_absent()
		{
			var (m, _) = HospitalWaveRules.Parse(Sim(hz: 250));
			Assert.All(m!.Strips, s => Assert.Equal(250, s.Hz));
			const string bare = "MSH|^~\\&|MON-7|ICU|||20261223090000||ORU^R01|X1|P|2.6\rPID|1||MRN-1\rOBX|1|NA|150452^MDC_PULS_OXIM_PLETH^MDC||1^2^3^4||||||F\r";
			var (b, _) = HospitalWaveRules.Parse(bare);
			Assert.Equal(HospitalWaveRules.DefaultHz, b!.Strips.Single().Hz);
		}

		[Theory]
		[InlineData("OBX|1|NA|131330^MDC_ECG_ELEC_POTL_II^MDC||1^x^3|uV|||||F", HospitalWaveRules.BadSamples)]
		[InlineData("OBX|1|NA|131330^MDC_ECG_ELEC_POTL_II^MDC||1^NaN^3|uV|||||F", HospitalWaveRules.BadSamples)]
		[InlineData("OBX|1|NA|999999^MDC_SOMETHING_ELSE^MDC||1^2^3|uV|||||F", HospitalWaveRules.NoTraces)]
		[InlineData("OBX|1|NA|131330^MDC_ECG_ELEC_POTL_II^MDC||1^2^3|uV|||||F\rOBX|2|NM|67980^MDC_ATTR_SAMP_RATE^MDC||5|/s|||||F", HospitalWaveRules.NoTraces)]
		public void A_trace_that_cannot_be_drawn_is_refused_by_name(string obx, string refusal)
		{
			var (m, why) = HospitalWaveRules.Parse("MSH|^~\\&|MON-7|ICU|||20261223090000||ORU^R01|X1|P|2.6\rPID|1||MRN-1\r" + obx + "\r");
			Assert.Null(m);
			Assert.Equal(refusal, why);
		}

		[Fact]
		public void More_seconds_than_a_message_may_carry_are_left_out()
		{
			var (m, why) = HospitalWaveRules.Parse(Sim(seconds: 12, hz: 100));
			Assert.Null(m);
			Assert.Equal(HospitalWaveRules.NoTraces, why);
		}

		[Theory]
		[InlineData("131329", "", HospitalWaveRules.EcgI)]
		[InlineData("", "MDC_ECG_ELEC_POTL_II", HospitalWaveRules.EcgII)]
		[InlineData("131389", "", HospitalWaveRules.EcgIII)]
		[InlineData("", "mdc_puls_oxim_pleth", HospitalWaveRules.Pleth)]
		[InlineData("151780", "", HospitalWaveRules.Resp)]
		[InlineData("147842", "MDC_ECG_HEART_RATE", null)]
		public void A_lead_is_known_by_its_code_or_its_name(string code, string text, string? lead) =>
			Assert.Equal(lead, HospitalWaveRules.Lead(code, text));

		[Fact]
		public void A_reader_gets_each_piece_once_and_never_another_patients()
		{
			var hub = new HospitalWaveHub();
			var (m, _) = HospitalWaveRules.Parse(Sim());
			Assert.True(hub.Push(1, 7, m!, Now));                 // the stream begins
			Assert.False(hub.Push(1, 7, m!, Now.AddSeconds(2)));   // and goes on
			var first = hub.Read(1, 7, 0, Now.AddSeconds(2));
			Assert.True(first.Live);
			Assert.Equal(6, first.Seq);
			Assert.Equal(80, first.HeartRate);
			var next = hub.Read(1, 7, first.Seq, Now.AddSeconds(2));
			Assert.Empty(next.Chunks);
			Assert.False(hub.Read(2, 7, 0, Now).Live);   // the same patient number in another company
			Assert.False(hub.Read(1, 8, 0, Now).Live);
		}

		[Fact]
		public void A_new_reader_starts_at_the_last_seconds_and_old_ones_are_let_go()
		{
			var hub = new HospitalWaveHub();
			var (m, _) = HospitalWaveRules.Parse(Sim());
			for (int s = 0; s <= 20; s += 2) hub.Push(1, 7, m!, Now.AddSeconds(s));
			var r = hub.Read(1, 7, 0, Now.AddSeconds(20));
			Assert.Equal(6, r.Chunks.Count);   // the last three seconds only: the messages at 18 s and 20 s, three traces each
			var all = hub.Read(1, 7, 1, Now.AddSeconds(20));
			Assert.True(all.Chunks.Count <= 3 * 7);   // nothing older than the twelve seconds kept
		}

		[Fact]
		public void A_monitor_that_stopped_is_no_longer_live_and_a_new_stream_begins_again()
		{
			var hub = new HospitalWaveHub();
			var (m, _) = HospitalWaveRules.Parse(Sim());
			hub.Push(1, 7, m!, Now);
			var late = hub.Read(1, 7, 0, Now + HospitalWaveHub.LiveFor + TimeSpan.FromSeconds(1));
			Assert.False(late.Live);
			Assert.Empty(late.Chunks);
			Assert.Null(late.HeartRate);
			Assert.True(hub.Push(1, 7, m!, Now + HospitalWaveHub.LiveFor + TimeSpan.FromSeconds(1)));
		}

		[Fact]
		public void A_reader_ahead_of_a_restarted_server_reads_from_the_start()
		{
			var hub = new HospitalWaveHub();
			var (m, _) = HospitalWaveRules.Parse(Sim());
			hub.Push(1, 7, m!, Now);
			Assert.Equal(3, hub.Read(1, 7, 500, Now).Chunks.Count);
		}

		[Fact]
		public void The_demonstration_stream_has_no_seam_and_no_overlap()
		{
			var (from, secs) = HospitalWaveSimulator.Span(null, Now);
			Assert.Equal(Now.AddSeconds(-HospitalWaveSimulator.Seconds), from);
			var end = from.AddSeconds(secs);
			var (from2, secs2) = HospitalWaveSimulator.Span(end, Now.AddSeconds(2.3));
			Assert.Equal(end, from2);
			Assert.Equal(2.3, secs2, 3);
			var (from3, _) = HospitalWaveSimulator.Span(end, Now.AddSeconds(30));   // paused: starts afresh
			Assert.Equal(Now.AddSeconds(30 - HospitalWaveSimulator.Seconds), from3);
		}

		[Fact]
		public void The_simulated_ecg_has_its_r_wave_once_per_beat()
		{
			const int hz = 500, hr = 60;
			var beat = Enumerable.Range(0, hz).Select(k => HospitalWaveRules.Ecg((double)k / hz, hr)).ToArray();
			int peak = Array.IndexOf(beat, beat.Max());
			Assert.InRange(peak, (int)(0.26 * hz), (int)(0.28 * hz));
			Assert.InRange(beat.Max(), 900, 1200);
			Assert.Equal(HospitalWaveRules.Ecg(0.3, hr), HospitalWaveRules.Ecg(1.3, hr), 6);   // the next beat is the same
		}

		[Theory]
		[InlineData(HospitalWaveRules.NoTraces)]
		[InlineData(HospitalWaveRules.BadSamples)]
		[InlineData(HospitalWaveRules.Began)]
		[InlineData("Live monitor")]
		[InlineData("No monitor is streaming")]
		[InlineData("Streaming now")]
		[InlineData("Stream from the simulated monitor")]
		[InlineData("Stop the stream")]
		public void Every_word_it_says_is_translated(string key)
		{
			string dir = Path.Combine(Root(), "CrossBuy", "Resources");
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" })
				Assert.Contains("name=\"" + System.Security.SecurityElement.Escape(key).Replace("&apos;", "'") + "\"", File.ReadAllText(Path.Combine(dir, f)));
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Resources"))) d = d.Parent;
			return d?.FullName ?? throw new DirectoryNotFoundException("repository root");
		}
	}
}
