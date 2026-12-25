using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg77 — what case five (the paediatric clinic, patient 36) found. Pure: no database, no source text; the pins read
	// the compiled assembly (its IL and its resources), so they hold for the files that are built, not the tree's copy.
	// ==========================================================================================
	public class HospitalSg77FixesTests
	{
		private static readonly DateTime T0 = new(2026, 12, 25, 15, 0, 0, DateTimeKind.Utc);

		[Fact]
		public void The_newer_weight_wins_whichever_screen_wrote_it()
		{
			var vitals = new HospitalWeightReading(24m, T0.AddDays(-40), HospitalWeightSource.Vitals);
			var form = new HospitalWeightReading(26.4m, T0, HospitalWeightSource.Form);
			Assert.Same(form, HospitalFluidService.Newer(vitals, form));
			Assert.Same(form, HospitalFluidService.Newer(form, vitals));
			Assert.Same(vitals, HospitalFluidService.Newer(null, vitals));
			Assert.Same(vitals, HospitalFluidService.Newer(vitals, new HospitalWeightReading(0m, T0, HospitalWeightSource.Form)));   // a zero is no weight
			Assert.Null(HospitalFluidService.Newer(null, new HospitalWeightReading(0m, T0, HospitalWeightSource.Form)));
			// an old weight is shown and said to be old: the medicine-safety window, not a new one
			Assert.False(form.IsOld(T0));
			Assert.True(vitals.IsOld(T0));
			Assert.False(new HospitalWeightReading(20m, T0.AddDays(-HospitalMedSafetyRules.WeightDays), HospitalWeightSource.Vitals).IsOld(T0));
		}

		[Fact]
		public void The_dose_card_the_pharmacist_and_the_drug_safety_check_read_the_one_weight()
		{
			// The dose card read only the visit form's weight and the pharmacist's review only the vitals, so the review
			// said «not recorded» for a child the card had dosed from 26.4 kg. All three now call the one read.
			foreach (var t in new[] { typeof(HospitalVisitWidgetsService), typeof(HospitalPharmacyReviewService), typeof(HospitalDrugSafetyService) })
				Assert.True(Calls(t, nameof(HospitalFluidService.LatestWeightReadingsAsync)), t.Name + " does not read the shared weight");
			// and the older tuple read the nursing station and the worklist use is the same read underneath
			Assert.True(Calls(typeof(HospitalFluidService), nameof(HospitalFluidService.LatestWeightReadingsAsync)));
		}

		[Fact]
		public void Concept_names_show_Western_digits()
			=> Assert.Equal("يقفز على قدم واحدة 5 مرات", HospitalUi.LatinDigits("يقفز على قدم واحدة ٥ مرات"));

		[Fact]
		public void The_assistant_offers_its_examples_in_Fusha()
		{
			string[] colloquial = { "جيب", "محدش", "نتايج", "عايز", "فين" };
			int seen = 0;
			foreach (var h in typeof(AskSurfaceQueryHandler).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(AskSurfaceQueryHandler).IsAssignableFrom(t)))
			{
				var o = (AskSurfaceQueryHandler)RuntimeHelpers.GetUninitializedObject(h);
				string ar;
				try { ar = o.Example.Ar; } catch { continue; }
				seen++;
				foreach (var w in colloquial)
					Assert.False(Regex.IsMatch(ar, $@"(^|\s){w}($|\s|[؟?،,])"), $"{h.Name}: «{ar}» uses «{w}»");
			}
			Assert.True(seen >= 2, "no assistant surface was read");
			Assert.Equal("اعرض مواعيد اليوم", ((AskSurfaceQueryHandler)RuntimeHelpers.GetUninitializedObject(typeof(AskAppointmentsQueryHandler))).Example.Ar);
			Assert.Equal("هل توجد نتائج تحاليل حرجة لم تستلم بعد؟", ((AskSurfaceQueryHandler)RuntimeHelpers.GetUninitializedObject(typeof(AskLabQueryHandler))).Example.Ar);
		}

		[Theory]
		[InlineData(1, "سنة واحدة")]
		[InlineData(2, "سنتان")]
		[InlineData(8, "8 سنوات")]
		[InlineData(10, "10 سنوات")]
		[InlineData(11, "11 سنة")]
		[InlineData(65, "65 سنة")]
		public void An_age_reads_as_Arabic_counts_it(int years, string expected)
		{
			// «السنوات: 8 · أنثى» read like a form label on five screens; the count follows the noun as Arabic does
			var rm = new ResourceManager("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
			var form = rm.GetString("age:" + HospitalUi.CountForm(years), new CultureInfo("ar"));
			Assert.NotNull(form);
			Assert.Equal(expected, string.Format(form!, years));
			Assert.Equal(years == 1 ? "1 year" : $"{years} years", string.Format(rm.GetString("age:" + HospitalUi.CountForm(years), new CultureInfo("en"))!, years));
		}

		[Fact]
		public void The_pharmacy_return_link_says_what_it_does()
		{
			var rm = new ResourceManager("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
			Assert.Equal("تسجيل مرتجع", rm.GetString("Record a return", new CultureInfo("ar")));
			Assert.Equal("من نموذج الزيارة", rm.GetString("from the visit form", new CultureInfo("ar")));
			Assert.Equal("أقدم من 30 يومًا", string.Format(rm.GetString("older than {0} days", new CultureInfo("ar"))!, HospitalMedSafetyRules.WeightDays));
		}

		// Does any method of the type (async state machines and closures included) call this method of HospitalFluidService?
		private static bool Calls(Type t, string name) => Calls(t, typeof(HospitalFluidService), name);

		// sg78: the same IL scan for a method of any owner type (HospitalSg78FixesTests reads it too)
		internal static bool Calls(Type t, Type owner, string name)
		{
			var types = new List<Type>();
			void Add(Type x) { types.Add(x); foreach (var n in x.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) Add(n); }
			Add(t);
			foreach (var ty in types)
				foreach (var m in ty.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					var il = m.GetMethodBody()?.GetILAsByteArray();
					if (il == null) continue;
					for (int i = 0; i + 4 < il.Length; i++)
					{
						if (il[i] != 0x28 && il[i] != 0x6F) continue;   // call, callvirt
						try
						{
							var mb = ty.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), ty.IsGenericType ? ty.GetGenericArguments() : null, m.IsGenericMethod ? m.GetGenericArguments() : null);
							if (mb?.Name == name && mb.DeclaringType == owner) return true;
						}
						catch (ArgumentException) { }
						catch (BadImageFormatException) { }
					}
				}
			return false;
		}
	}
}
