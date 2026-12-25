using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H31 — an imaging order's pictures, with no database: what the bytes really are (never the browser's
	// word), when a picture may be attached or removed, the shared dental chart's words; and the model against its slice.
	// ==========================================================================================
	public class HospitalRadImageTests
	{
		private static byte[] B(params int[] v) => v.Select(x => (byte)x).ToArray();

		[Fact]
		public void The_type_is_read_from_the_bytes_signature()
		{
			Assert.Equal("image/jpeg", HospitalRadImageRules.Sniff(B(0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10)));
			Assert.Equal("image/png", HospitalRadImageRules.Sniff(B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0)));
			Assert.Equal("image/webp", HospitalRadImageRules.Sniff("RIFF\0\0\0\0WEBPVP8 "u8.ToArray()));
		}

		[Fact]
		public void Anything_else_is_not_an_image_whatever_its_name_says()
		{
			Assert.Null(HospitalRadImageRules.Sniff("GIF89a......"u8.ToArray()));
			Assert.Null(HospitalRadImageRules.Sniff("%PDF-1.7 ...."u8.ToArray()));
			Assert.Null(HospitalRadImageRules.Sniff("<svg xmlns="u8.ToArray()));            // a script-capable image is refused
			Assert.Null(HospitalRadImageRules.Sniff("RIFF\0\0\0\0WAVEfmt "u8.ToArray()));   // RIFF, but not WebP
			Assert.Null(HospitalRadImageRules.Sniff(B(0xFF, 0xD8)));                        // too short to be sure
			Assert.Null(HospitalRadImageRules.Sniff(Array.Empty<byte>()));
		}

		[Fact]
		public void A_DICOM_file_is_known_by_its_DICM_mark_after_the_preamble()
		{
			var f = new byte[200]; "DICM"u8.CopyTo(f.AsSpan(128));
			Assert.Equal(HospitalRadImageRules.Dicom, HospitalRadImageRules.Sniff(f));
			Assert.Null(HospitalRadImageRules.Sniff(f.AsSpan(0, 131)));           // too short to hold the mark
			var g = new byte[200]; "DICM"u8.CopyTo(g.AsSpan(0));
			Assert.Null(HospitalRadImageRules.Sniff(g));                          // the mark must sit at 128, not at the start
			Assert.True(new HospitalRadImageRow(1, 1, "a.dcm", null, DateTime.UtcNow, HospitalRadImageRules.Dicom).IsDicom);
			Assert.False(new HospitalRadImageRow(1, 1, "a.jpg", null, DateTime.UtcNow).IsDicom);
		}

		[Theory]
		[InlineData(HospitalRadStatus.Scanning, 1000, "image/jpeg", null)]
		[InlineData(HospitalRadStatus.Reporting, HospitalRadImageRules.MaxBytes, "image/png", null)]
		[InlineData(HospitalRadStatus.Signed, 1000, "image/jpeg", "A signed report's images are locked")]
		[InlineData(HospitalRadStatus.Scanning, 0, "image/jpeg", "An image is up to 15 MB")]
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.MaxBytes + 1, "image/jpeg", "An image is up to 15 MB")]
		[InlineData(HospitalRadStatus.Scanning, 1000, null, "Only JPEG, PNG, WebP, DICOM or STL files are attached")]
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.StlMaxBytes, HospitalRadImageRules.Stl, null)]               // dental P2c: a scan is as large as a study
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.StlMaxBytes + 1, HospitalRadImageRules.Stl, "An STL scan is up to 60 MB")]
		[InlineData(HospitalRadStatus.Scanning, 0, HospitalRadImageRules.Stl, "An STL scan is up to 60 MB")]
		[InlineData(HospitalRadStatus.Signed, 1000, HospitalRadImageRules.Stl, "A signed report's images are locked")]
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.MaxBytes + 1, HospitalRadImageRules.Dicom, null)]          // GAP-1: a study is larger than a picture
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.DicomMaxBytes, HospitalRadImageRules.Dicom, null)]
		[InlineData(HospitalRadStatus.Scanning, HospitalRadImageRules.DicomMaxBytes + 1, HospitalRadImageRules.Dicom, "A DICOM file is up to 60 MB")]
		[InlineData(HospitalRadStatus.Signed, 1000, HospitalRadImageRules.Dicom, "A signed report's images are locked")]
		public void A_picture_is_attached_only_to_an_open_exam_and_only_a_real_image(string status, long size, string? sniffed, string? why) =>
			Assert.Equal(why, HospitalRadImageRules.UploadRefusal(status, size, sniffed));

		// ---------------- GAP-1b: a DICOM file is filed by its series ----------------

		private static byte[] Dicom(string? series, int? instance, string? desc = "Chest CT", string modality = "CT")
		{
			var ds = new FellowOakDicom.DicomDataset(FellowOakDicom.DicomTransferSyntax.ExplicitVRLittleEndian)
			{
				{ FellowOakDicom.DicomTag.SOPClassUID, FellowOakDicom.DicomUID.CTImageStorage },
				{ FellowOakDicom.DicomTag.SOPInstanceUID, FellowOakDicom.DicomUIDGenerator.GenerateDerivedFromUUID() },
				{ FellowOakDicom.DicomTag.Modality, modality },
			};
			if (series != null) ds.Add(FellowOakDicom.DicomTag.SeriesInstanceUID, series);
			if (desc != null) ds.Add(FellowOakDicom.DicomTag.SeriesDescription, desc);
			if (instance != null) ds.Add(FellowOakDicom.DicomTag.InstanceNumber, instance.Value);
			var ms = new MemoryStream(); new FellowOakDicom.DicomFile(ds).Save(ms); return ms.ToArray();
		}

		[Fact]
		public void A_DICOM_header_gives_its_series_place_and_modality()
		{
			var bytes = Dicom("1.2.3.4", 7);
			Assert.Equal(HospitalRadImageRules.Dicom, HospitalRadImageRules.Sniff(bytes));   // a real Part 10 file carries the mark the upload sniffs
			var h = HospitalRadImageRules.ReadHeader(new MemoryStream(bytes))!;
			Assert.Equal("1.2.3.4", h.SeriesUid); Assert.Equal("Chest CT", h.Series); Assert.Equal("CT", h.Modality); Assert.Equal(7, h.Instance); Assert.Equal(1, h.Frames);
			var bare = HospitalRadImageRules.ReadHeader(new MemoryStream(Dicom(null, null, null)))!;
			Assert.Null(bare.SeriesUid); Assert.Null(bare.Instance);                     // a file without them still opens; it is a tile of its own
			Assert.Null(HospitalRadImageRules.ReadHeader(new MemoryStream(new byte[200]))); // 128 zeros and no DICM: not one
			var fake = new byte[400]; "DICM"u8.CopyTo(fake.AsSpan(128)); fake.AsSpan(132).Fill(0xFF);
			Assert.Null(HospitalRadImageRules.ReadHeader(new MemoryStream(fake)));           // the mark, then garbage: refused, not filed
		}

		[Fact]
		public void A_series_is_one_tile_in_its_instance_order_and_a_picture_stays_alone()
		{
			var t = DateTime.UtcNow;
			HospitalRadImageRow R(int id, string type, string? s = null, int? n = null, string? d = null) => new(id, 10, "f" + id, null, t, type, s, d, s == null ? null : "CT", n);
			var rows = new[]
			{
				R(1, "image/jpeg"),
				R(2, HospitalRadImageRules.Dicom, "A", 3, "Axial"), R(3, HospitalRadImageRules.Dicom, "A", 1, "Axial"), R(4, HospitalRadImageRules.Dicom, "A", 2, "Axial"),
				R(5, HospitalRadImageRules.Dicom, "B", null, "Scout"),
				R(6, HospitalRadImageRules.Dicom),                                          // no series: alone
				R(7, HospitalRadImageRules.Dicom, "A", null, "Axial"),                     // no instance number: after the numbered ones
			};
			var g = HospitalRadImageRules.Groups(rows);
			Assert.Equal(new[] { "f:1", "s:A", "s:B", "f:6" }, g.Select(x => x.Key));
			Assert.Equal(new[] { 3, 4, 2, 7 }, g[1].Files.Select(f => f.Id));
			Assert.Equal("Axial", g[1].Title); Assert.Equal(2, g[1].Middle.Id); Assert.True(g[1].IsDicom);
			Assert.False(g[0].IsDicom); Assert.Equal("f1", g[0].Title);
		}

		[Fact]
		public void A_signed_report_keeps_its_pictures()
		{
			Assert.Equal("A signed report's images are locked", HospitalRadImageRules.RemoveRefusal(HospitalRadStatus.Signed));
			Assert.Null(HospitalRadImageRules.RemoveRefusal(HospitalRadStatus.Reporting));
		}

		// ---------------- the shared dental chart's words (H30) ----------------

		[Theory]
		[InlineData(HospitalDentalMark.Condition, "cond")]
		[InlineData(HospitalDentalMark.Planned, "plan")]
		[InlineData(HospitalDentalMark.Completed, "done")]
		[InlineData(HospitalDentalMark.Existing, "exist")]
		public void A_mark_is_the_renderers_word(string status, string key) => Assert.Equal(key, HospitalDentalChartData.MarkKey(status));

		[Theory]
		[InlineData(HospitalToothWork.Crown, "crown")]
		[InlineData(HospitalToothWork.RootCanal, "rct")]
		[InlineData(HospitalToothWork.Implant, "implant")]
		[InlineData(HospitalToothWork.Extraction, "extract")]
		public void A_work_is_the_renderers_word(string work, string key) => Assert.Equal(key, HospitalDentalChartData.WorkKey(work));

		// ---------------- dental P2c: an intraoral scan (STL) ----------------

		/// A binary STL of n triangles: an 80-byte header, the count, then 50 bytes each (12 normal, 36 corners, 2 attribute).
		private static byte[] BinaryStl(int n, string header = "binary scan", int extra = 0)
		{
			var b = new byte[84 + 50 * n + extra];
			System.Text.Encoding.ASCII.GetBytes(header).CopyTo(b, 0);
			BitConverter.GetBytes((uint)n).CopyTo(b, 80);
			return b;
		}
		private const string AsciiCube = "solid cube\n facet normal 0 0 1\n  outer loop\n   vertex 0 0 0\n   vertex 1 0 0\n   vertex 1 1 0\n  endloop\n endfacet\nendsolid cube\n";

		[Fact]
		public void A_binary_scan_is_known_by_its_length_matching_its_triangle_count()
		{
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(BinaryStl(1)));
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(BinaryStl(1200)));
			// many scanners write "solid" into the binary header: the length still decides
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(BinaryStl(3, "solid exported by the scanner")));
		}

		[Fact]
		public void A_binary_file_whose_length_does_not_match_its_count_is_not_a_scan()
		{
			Assert.Null(HospitalRadImageRules.SniffStl(BinaryStl(10, extra: 1)));
			Assert.Null(HospitalRadImageRules.SniffStl(BinaryStl(10)[..^1]));
			Assert.Null(HospitalRadImageRules.SniffStl(BinaryStl(0)));                 // no triangle, no scan
			Assert.Null(HospitalRadImageRules.SniffStl(new byte[83]));
		}

		[Fact]
		public void An_ascii_scan_opens_with_solid_carries_facets_and_closes_with_endsolid()
		{
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(System.Text.Encoding.ASCII.GetBytes(AsciiCube)));
			Assert.Equal(HospitalRadImageRules.Stl, HospitalRadImageRules.SniffStl(System.Text.Encoding.ASCII.GetBytes("\r\n  " + AsciiCube)));
			Assert.Null(HospitalRadImageRules.SniffStl(System.Text.Encoding.ASCII.GetBytes(AsciiCube.Replace("endsolid", "endsoli"))));
			Assert.Null(HospitalRadImageRules.SniffStl(System.Text.Encoding.ASCII.GetBytes("solid but no triangles at all\nendsolid\n")));
			Assert.Null(HospitalRadImageRules.SniffStl(System.Text.Encoding.ASCII.GetBytes("a letter that mentions a solid facet vertex endsolid")));
		}

		[Fact]
		public void Text_with_binary_bytes_after_solid_is_not_an_ascii_scan()
		{
			var b = System.Text.Encoding.ASCII.GetBytes(AsciiCube);
			b[20] = 0;
			Assert.Null(HospitalRadImageRules.SniffStl(b));
		}

		[Fact]
		public void A_picture_is_never_taken_for_a_scan_and_a_scan_is_a_tile_of_its_own()
		{
			Assert.Equal("image/jpeg", HospitalRadImageRules.Sniff(B(0xFF, 0xD8, 0xFF, 0xE0)));   // the picture signature is read first
			Assert.Null(HospitalRadImageRules.Sniff(BinaryStl(2)));                                // and STL has none of them
			var rows = new[]
			{
				new HospitalRadImageRow(1, 9, "upper.stl", null, DateTime.UtcNow, HospitalRadImageRules.Stl),
				new HospitalRadImageRow(2, 9, "lower.stl", null, DateTime.UtcNow, HospitalRadImageRules.Stl),
			};
			var g = HospitalRadImageRules.Groups(rows);
			Assert.Equal(2, g.Count);
			Assert.All(g, x => { Assert.True(x.IsStl); Assert.False(x.IsDicom); });
		}

		[Fact]
		public void The_stl_slice_keeps_every_earlier_type_and_reads_back()
		{
			var s = HospitalSliceParity.Slice("hospital_dental_stl_scans.sql");
			Assert.Contains("N''image/jpeg'', N''image/png'', N''image/webp'', N''application/dicom'', N''model/stl''", s);
			Assert.Contains("THROW 52791", s);
			Assert.DoesNotContain("DROP TABLE", s, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("INSERT", s, StringComparison.OrdinalIgnoreCase);
		}

		// ---------------- the model against its slice ----------------

		private static string Slice() => HospitalSliceParity.Slice("hospital_h31_rad_images.sql");
		private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => HospitalSliceParity.Model(HospitalRadImagesModel.Configure);

		[Fact]
		public void The_model_names_the_table_its_slice_creates() => HospitalSliceParity.NamesItsTable(Model(), Slice(), typeof(HospitalRadImage), "HospitalRadImages");

		[Fact]
		public void Every_column_is_read_in_the_type_its_slice_creates() => HospitalSliceParity.ColumnsMatch(Model(), Slice() + HospitalSliceParity.Slice("hospital_h35_rad_images_on_documents.sql") + HospitalSliceParity.Slice("hospital_gap01b_rad_images_series.sql") + HospitalSliceParity.Slice("hospital_dicom_store.sql") + HospitalSliceParity.Slice("hospital_rad_prior_retrieve.sql") + HospitalSliceParity.Slice("hospital_rad_commit.sql"), typeof(HospitalRadImage), "HospitalRadImages");   // H35 adds DocumentId, GAP-1b the series, SQL-146 the SOP Instance UID, p103 the earlier study, p115 (SQL-166) the SHA-256

		[Fact]
		public void The_slice_checks_its_prerequisite_allows_every_type_and_alters_nothing()
		{
			Assert.Single(HospitalSliceParity.CheckedPrerequisites(Slice()));
			var dicom = HospitalSliceParity.Slice("hospital_gap01_rad_images_dicom.sql");   // GAP-1 widens the type check
			var stl = HospitalSliceParity.Slice("hospital_dental_stl_scans.sql");   // dental P2c widens it again
			foreach (var t in HospitalRadImageRules.Types)
				Assert.Contains($"N'{t}'", t == HospitalRadImageRules.Dicom ? dicom : t == HospitalRadImageRules.Stl ? stl : Slice());
			Assert.Contains("N'image/jpeg', N'image/png', N'image/webp', N'application/dicom'", dicom);   // the rebuilt check keeps every picture type
			Assert.DoesNotContain("ALTER TABLE", Slice(), StringComparison.OrdinalIgnoreCase);
		}
	}
}
