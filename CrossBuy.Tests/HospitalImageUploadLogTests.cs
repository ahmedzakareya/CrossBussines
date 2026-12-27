using Xunit;

namespace CrossBuy.Tests
{
	// p142: a dental sensor's station or an intraoral scanner that uploads pictures over HTTPS left no line in its
	// interface's message log, so a device that stopped sending showed nothing there. Each upload now writes one line,
	// as the DICOM store writes one per picture: AA "Picture filed (id)" or AR with the reason, under the accession.
	// A worklist read is deliberately not logged: a broker polls every minute or so, and opening the interface already
	// marks it used. Pure: no database.
	public class HospitalImageUploadLogTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		private static string Body(string s, string start)
		{
			int a = s.IndexOf(start, StringComparison.Ordinal);
			Assert.True(a > 0, start);
			return s[a..s.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
		}

		[Fact]
		public void An_uploaded_picture_leaves_one_log_line_after_it_is_filed_or_refused()
		{
			var images = Body(Src("Controllers", "HospitalInterfaceApiController.cs"), "public async Task<IActionResult> Images(");
			int file = images.IndexOf("await HospitalImagingInbound.FileAsync(", StringComparison.Ordinal);
			int log = images.IndexOf("await HospitalInterfaceInbound.LoggedAsync(HttpContext.RequestServices, open.Value.I, HospitalInterfaceChannel.Https, acc ?? accession ?? \"\",", StringComparison.Ordinal);
			int answer = images.IndexOf("return ok ? Json(", StringComparison.Ordinal);
			Assert.True(file > 0 && log > file && answer > log, "filed, then logged, then answered");
			Assert.Contains("ok ? \"AA\" : \"AR\", ok ? \"Picture filed\" + (image is int id ? \" (\" + id + \")\" : \"\") : error, ct);", images);
			// the same words the DICOM store logs for each picture
			Assert.Contains("ok ? \"AA\" : \"AR\", ok ? \"Picture filed\" + (image is int id ? \" (\" + id + \")\" : \"\") : error, ct);", Src("BL", "Hospital", "HospitalDicomStore.cs"));
			// a key that opens nothing is still answered 401 before anything is read or logged
			Assert.True(images.IndexOf("if (open == null) return Unauthorized();", StringComparison.Ordinal) < file);
		}

		[Fact]
		public void A_worklist_read_is_not_logged()
		{
			var worklist = Body(Src("Controllers", "HospitalInterfaceApiController.cs"), "public async Task<IActionResult> Worklist(");
			Assert.DoesNotContain("LoggedAsync", worklist);
		}
	}
}
