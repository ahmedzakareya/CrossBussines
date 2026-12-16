using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — dental phase 1, ortho progress photos, with no database: what may be attached, how photos fall into
	// sessions, which two sessions are compared, and who may do what to a case's photos.
	// ==========================================================================================
	public class HospitalOrthoPhotoTests
	{
		private static readonly DateTime Today = new(2026, 12, 16);
		private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0 };

		[Fact]
		public void A_photo_is_a_still_image_never_a_dicom_file()
		{
			Assert.Equal("image/jpeg", HospitalOrthoPhotoRules.Sniff(Jpeg));
			Assert.Equal("image/png", HospitalOrthoPhotoRules.Sniff(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
			Assert.Equal("image/webp", HospitalOrthoPhotoRules.Sniff("RIFF\0\0\0\0WEBP"u8));
			var dicom = new byte[132]; dicom[128] = (byte)'D'; dicom[129] = (byte)'I'; dicom[130] = (byte)'C'; dicom[131] = (byte)'M';
			Assert.Null(HospitalOrthoPhotoRules.Sniff(dicom));
			Assert.Null(HospitalOrthoPhotoRules.Sniff("GIF89a"u8));
		}

		[Fact]
		public void Each_refusal_names_its_field()
		{
			string? R(string? v = "IntraFrontal", string? s = "Initial", DateTime? on = null, long size = 1000, string? t = "image/jpeg") =>
				HospitalOrthoPhotoRules.UploadRefusal(v, s, on ?? Today, Today, size, t);
			Assert.Null(R());
			Assert.Equal(HospitalOrthoPhotoRules.ChooseView, R(v: "Selfie"));
			Assert.Equal(HospitalOrthoPhotoRules.ChooseView, R(v: null));
			Assert.Equal(HospitalOrthoPhotoRules.ChooseStage, R(s: "initial"));   // codes are exact
			Assert.Equal(HospitalOrthoPhotoRules.NotFuture, R(on: Today.AddDays(1)));
			Assert.Equal(HospitalOrthoPhotoRules.EnterDay, HospitalOrthoPhotoRules.UploadRefusal("IntraFrontal", "Initial", null, Today, 1000, "image/jpeg"));
			Assert.Equal(HospitalOrthoPhotoRules.ChooseFile, R(size: 0));
			Assert.Equal(HospitalOrthoPhotoRules.PhotoOnly, R(t: null));
			Assert.Equal(HospitalOrthoPhotoRules.TooLarge, R(size: HospitalOrthoPhotoRules.MaxBytes + 1));
			Assert.Null(R(size: HospitalOrthoPhotoRules.MaxBytes));
		}

		private static HospitalOrthoPhotoRow P(int id, string view, string stage, string day, int minute = 0) =>
			new(id, view, stage, DateTime.Parse(day), "f.jpg", null, DateTime.Parse(day).AddHours(10).AddMinutes(minute));

		[Fact]
		public void Photos_fall_into_sessions_by_day_and_stage_and_a_retake_replaces_on_screen()
		{
			var s = HospitalOrthoPhotoRules.Sessions(new[]
			{
				P(5, "IntraFrontal", "Progress", "2026-06-01"),
				P(1, "IntraFrontal", "Initial", "2026-01-10"),
				P(2, "ExtraProfile", "Initial", "2026-01-10"),
				P(3, "IntraFrontal", "Initial", "2026-01-10", 5),   // retaken five minutes later
			});
			Assert.Equal(2, s.Count);
			Assert.Equal("2026-01-10|Initial", s[0].Key);
			Assert.Equal(3, s[0].ByView["IntraFrontal"].Id);
			Assert.Equal(1, s[0].Retaken);
			Assert.Equal(2, s[0].ByView.Count);
			Assert.Equal("2026-06-01|Progress", s[1].Key);
		}

		[Fact]
		public void The_first_and_the_latest_are_compared_unless_two_others_are_named()
		{
			var s = HospitalOrthoPhotoRules.Sessions(new[]
			{
				P(1, "IntraFrontal", "Initial", "2026-01-10"), P(2, "IntraFrontal", "Progress", "2026-06-01"), P(3, "IntraFrontal", "Final", "2026-12-01"),
				P(4, "ExtraSmile", "Final", "2026-12-01"),
			});
			Assert.Null(HospitalOrthoPhotoRules.Compare(s.Take(1).ToList(), null, null));
			var d = HospitalOrthoPhotoRules.Compare(s, null, null)!.Value;
			Assert.Equal(("2026-01-10|Initial", "2026-12-01|Final"), (d.Before.Key, d.After.Key));
			var n = HospitalOrthoPhotoRules.Compare(s, "2026-12-01|Final", "2026-06-01|Progress")!.Value;   // named back to front: put in order
			Assert.Equal(("2026-06-01|Progress", "2026-12-01|Final"), (n.Before.Key, n.After.Key));
			var same = HospitalOrthoPhotoRules.Compare(s, "2026-06-01|Progress", "2026-06-01|Progress")!.Value;   // one session twice: the default
			Assert.Equal("2026-01-10|Initial", same.Before.Key);
			Assert.Equal(new[] { "IntraFrontal" }, HospitalOrthoPhotoRules.SharedViews(d.Before, d.After));
		}

		[Fact]
		public void The_set_is_eight_photos_with_unique_codes_that_fit_their_column()
		{
			Assert.Equal(8, HospitalOrthoPhotoView.All.Count);
			Assert.Equal(8, HospitalOrthoPhotoView.All.Distinct().Count());
			Assert.All(HospitalOrthoPhotoView.All, v => Assert.InRange(v.Length, 1, 16));
		}

		[Theory]
		[InlineData(DocumentAction.View, HospitalActions.ClinicalRead)]
		[InlineData(DocumentAction.Download, HospitalActions.ClinicalRead)]
		[InlineData(DocumentAction.Upload, HospitalActions.Consult)]
		[InlineData(DocumentAction.Replace, HospitalActions.Consult)]
		[InlineData(DocumentAction.Delete, HospitalActions.Consult)]
		[InlineData(DocumentAction.Manage, HospitalActions.Manage)]
		public void Seeing_a_cases_photos_is_clinical_read_and_attaching_is_consult(DocumentAction action, string expected) =>
			Assert.Equal(expected, new HospitalOrthoCaseDocumentOwnerResolver(null!).ModuleActionFor(action));

		[Fact]
		public void An_orthodontic_case_takes_files_only()
		{
			var d = new EntityRegistry(null!).GetDefinition(EntityRegistry.HospitalOrthoCase);
			Assert.True(d.SupportsFiles);
			Assert.False(d.SupportsSearch || d.ListedInRecordPicker || d.SupportsComments || d.SupportsTimeline);
			Assert.Equal(EntityRegistry.ScopeHospital, d.PermissionScope);
			Assert.DoesNotContain(new HospitalOrthoCaseDocumentOwnerResolver(null!).ModuleActionFor(DocumentAction.Submit), HospitalActions.All);
			Assert.True(System.Text.Json.JsonDocument.Parse(HospitalOrthoPhotoService.Metadata).RootElement.ValueKind == System.Text.Json.JsonValueKind.Object);
		}
	}
}
