using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// One live photo of a case's set.
	public sealed record HospitalOrthoPhotoRow(int Id, string View, string Stage, DateTime TakenOn, string FileName, string? Caption, DateTime CreatedAt);

	/// The photos taken on one day at one stage: the latest photo of each view of the set (a retake replaces the earlier
	/// one on screen; Retaken counts those set aside).
	public sealed record HospitalOrthoPhotoSession(DateTime TakenOn, string Stage, IReadOnlyDictionary<string, HospitalOrthoPhotoRow> ByView, int Retaken)
	{
		public string Key => TakenOn.ToString("yyyy-MM-dd") + "|" + Stage;
	}

	// ==========================================================================================
	// DENTAL PHASE 1 — ortho progress photos. The set is HospitalOrthoPhotoView.All (8 views). A photo is a JPEG, PNG or
	// WebP of at most 15 MB, taken on a day not in the future, at a stage of the case. Sessions group the live photos by day
	// and stage, oldest first; the comparison puts two sessions side by side, view by view (by default the first and the
	// latest).
	// ==========================================================================================
	public static class HospitalOrthoPhotoRules
	{
		public const int MaxBytes = 15 * 1024 * 1024;
		public const string ChooseView = "Choose which photo of the set this is";
		public const string ChooseStage = "Choose the stage of the case";
		public const string EnterDay = "Enter the day the photo was taken";
		public const string NotFuture = "The photo cannot be taken in the future";
		public const string PhotoOnly = "Only JPEG, PNG or WebP photos are attached";
		public const string TooLarge = "A photo is up to 15 MB";
		public const string ChooseFile = "Choose the photo to attach";

		/// The photo's type from its first bytes, or null: a still photo only (never a DICOM file).
		public static string? Sniff(ReadOnlySpan<byte> head)
		{
			var t = HospitalRadImageRules.Sniff(head);
			return t is "image/jpeg" or "image/png" or "image/webp" ? t : null;
		}

		/// Why this photo cannot be attached, or null. The message names the field it belongs under.
		public static string? UploadRefusal(string? view, string? stage, DateTime? takenOn, DateTime today, long size, string? sniffed)
		{
			if (view == null || !HospitalOrthoPhotoView.All.Contains(view)) return ChooseView;
			if (stage == null || !HospitalCephStage.All.Contains(stage)) return ChooseStage;
			if (takenOn is not DateTime on) return EnterDay;
			if (on.Date > today.Date) return NotFuture;
			if (size <= 0) return ChooseFile;
			if (sniffed == null) return PhotoOnly;
			if (size > MaxBytes) return TooLarge;
			return null;
		}

		public static IReadOnlyList<HospitalOrthoPhotoSession> Sessions(IEnumerable<HospitalOrthoPhotoRow> live) =>
			live.GroupBy(r => (r.TakenOn.Date, r.Stage))
				.OrderBy(g => g.Key.Date).ThenBy(g => HospitalCephStage.All.ToList().IndexOf(g.Key.Stage))
				.Select(g =>
				{
					var byView = g.GroupBy(r => r.View).ToDictionary(v => v.Key, v => v.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First());
					return new HospitalOrthoPhotoSession(g.Key.Date, g.Key.Stage, byView, g.Count() - byView.Count);
				}).ToList();

		/// The two sessions to put side by side: the ones named (by Key) when both exist and differ, otherwise the first and
		/// the latest; null when there are fewer than two.
		public static (HospitalOrthoPhotoSession Before, HospitalOrthoPhotoSession After)? Compare(IReadOnlyList<HospitalOrthoPhotoSession> sessions, string? before, string? after)
		{
			if (sessions.Count < 2) return null;
			var b = sessions.FirstOrDefault(s => s.Key == before);
			var a = sessions.FirstOrDefault(s => s.Key == after);
			if (b == null || a == null || b == a) { b = sessions[0]; a = sessions[^1]; }
			if (b.TakenOn > a.TakenOn) (b, a) = (a, b);
			return (b, a);
		}

		/// The views present in both sessions, in the set's order.
		public static IReadOnlyList<string> SharedViews(HospitalOrthoPhotoSession a, HospitalOrthoPhotoSession b) =>
			HospitalOrthoPhotoView.All.Where(v => a.ByView.ContainsKey(v) && b.ByView.ContainsKey(v)).ToList();
	}
}
