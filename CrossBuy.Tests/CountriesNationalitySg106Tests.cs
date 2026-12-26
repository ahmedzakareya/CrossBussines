using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg106 - CountriesLookup held each nationality in the other column (NationalityName English, NationalityNameEn
	// Arabic) on every row but Kuwait, so the employee profile read them crossed and the patient screen guessed by
	// script. The slice countries_nationality_order.sql puts every row in the documented order (NationalityName
	// Arabic, NationalityNameEn English) and two checks keep it; the readers read the columns straight.
	// ==========================================================================================
	public class CountriesNationalitySg106Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Slice => Src("deploy", "sql", "countries_nationality_order.sql");

		// ---------------- the readers ----------------

		[Fact]
		public void Employee_profile_reads_the_columns_straight()
		{
			var s = Src("Controllers", "AdminController.EmployeeProfile.cs");
			Assert.Contains("NatAr = x.Country.NationalityName, NatEn = x.Country.NationalityNameEn", s);
			Assert.DoesNotContain("NatAr = x.Country.NationalityNameEn", s);
		}

		[Fact]
		public void Patient_screen_reads_the_columns_straight_with_no_script_guess()
		{
			var s = Src("Controllers", "HospitalController.Patients.cs");
			Assert.Contains("DisplayName.Or(c.NationalityName, c.CountryNameAr)", s);
			Assert.Contains("DisplayName.Or(c.NationalityNameEn, c.CountryName)", s);
			Assert.DoesNotContain("DisplayName.Or(c.NationalityNameEn, c.CountryNameAr)", s);
			Assert.DoesNotContain("static bool Arabic(", s);
		}

		// Every reader of the nationality columns is one of the two above: a new one must be read against this order
		// (and added here) before it lands, so no screen quietly keeps the old crossed reading.
		[Fact]
		public void Only_the_two_reviewed_readers_touch_the_nationality_columns()
		{
			// the source folders (Migrations, bin, obj and wwwroot's libraries are not readers; wwwroot/js is)
			var root = Path.Combine(Root, "CrossBuy");
			var dirs = new[] { "AiSkills", "BL", "Controllers", "Hubs", "Infrastructure", "Models", "ViewComponents", "ViewModel", "Views", Path.Combine("wwwroot", "js") };
			var readers = dirs.Select(d => Path.Combine(root, d)).Where(Directory.Exists)
				.SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
				.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
				         || f.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
				.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
				.Where(f => f != "Models/Context/Admin/CountriesLookup.cs")
				.Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("NationalityName"))
				.OrderBy(f => f, StringComparer.Ordinal).ToArray();
			Assert.Equal(new[] { "Controllers/AdminController.EmployeeProfile.cs", "Controllers/HospitalController.Patients.cs" }, readers);
		}

		// ---------------- the slice ----------------

		[Fact]
		public void Slice_swaps_by_content_never_by_id()
		{
			var s = Slice;
			Assert.Contains("SET NationalityName = NationalityNameEn, NationalityNameEn = NationalityName", s);
			Assert.Contains("WHERE NationalityName   COLLATE Latin1_General_BIN2 NOT LIKE @block", s);
			Assert.Contains("AND NationalityNameEn COLLATE Latin1_General_BIN2 LIKE @letter", s);
			Assert.Contains("WHERE CountryName = N'Kuwait' AND NationalityNameEn = N'Kuwaity'", s);
			Assert.DoesNotMatch(@"(?i)UPDATE[^;]*WHERE\s+ID\s*=", s);
		}

		[Fact]
		public void Slice_adds_two_trusted_checks_and_reads_them_back()
		{
			var s = Slice;
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_CountriesLookup_NationalityAr", s);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_CountriesLookup_NationalityEn", s);
			Assert.Contains("name = 'CK_CountriesLookup_NationalityAr' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup')", s);
			Assert.Contains("name = 'CK_CountriesLookup_NationalityEn' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup')", s);
			Assert.Contains("is_not_trusted = 0 AND is_disabled = 0", s);
			Assert.Contains("THROW 53711", s);
			Assert.Contains("THROW 53712", s);
		}

		// The Arabic ranges are built with NCHAR, so the file is plain ASCII and runs the same whatever code page
		// sqlcmd reads it with.
		[Fact]
		public void Slice_is_plain_ascii()
		{
			var bytes = File.ReadAllBytes(Path.Combine(Root, "CrossBuy", "deploy", "sql", "countries_nationality_order.sql"));
			Assert.DoesNotContain(bytes, b => b > 0x7F);
			Assert.Contains("NCHAR(1569)", Slice);
			Assert.Contains("NCHAR(1610)", Slice);
		}

		[Fact]
		public void Slice_is_registered_once()
		{
			var reg = File.ReadAllText(Path.Combine(Root, "governance", "registry", "sql-slices.json"));
			Assert.Equal(1, reg.Split("\"slice\": \"countries_nationality_order.sql\"").Length - 1);
		}
	}
}
