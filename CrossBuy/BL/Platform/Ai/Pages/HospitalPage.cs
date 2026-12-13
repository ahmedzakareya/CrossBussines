using System;
using System.Threading;
using System.Threading.Tasks;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// THE ASSISTANT ON EVERY HOSPITAL SCREEN.
	//
	// The hospital publishes 121 screens across 15 groups. Writing an IPageAi for each would be
	// months of work and most of it would be the same work twice, so this is the one every hospital
	// screen gets: the hospital's own state, and the acts a person needs wherever they are standing.
	//
	// WHY THAT IS WORTH HAVING ON A WARD SCREEN. The questions a nurse asks at 2pm are not about the
	// screen in front of them — «مين مستني؟», «في حاجة محتاجة مني؟», «سجل وصول فلان» — and until
	// now the answer was "walk to the front desk". The acts are gated exactly as they are at the
	// desk (hospital:book), so being able to reach them from the ward widens nobody's permission;
	// it only saves the walk.
	//
	// IT DELEGATES RATHER THAN COPIES. FrontDeskPage already reads the board through the desk's own
	// service and computes the derived answers; a second implementation of that would drift from it
	// within a week. This is the same answers under a different key and title — which is the whole
	// of what a generic page should be.
	//
	// WHAT COMES NEXT, AND WHY IT IS NOT HERE YET. A screen with its own figures deserves its own
	// IPageAi — the pharmacy's queue, the lab's unverified results, the ward's free beds. Each one
	// is a small class beside this one, and each one takes over for its own screen by key. This is
	// the floor, not the ceiling.
	// =================================================================================================
	public sealed class HospitalPage : IPageAi
	{
		public const string PageKey = "hospital.any";

		private readonly FrontDeskPage _desk;

		public HospitalPage(FrontDeskPage desk) => _desk = desk ?? throw new ArgumentNullException(nameof(desk));

		public string Page => PageKey;
		public string Module => EntityRegistry.ScopeHospital;
		public string Action => HospitalActions.Read;
		public AskText Title => AskText.Of("المستشفى", "Hospital");

		/// <summary>Where this screen is in the menu, and the way to it.</summary>
		/// <remarks>
		/// THIRTEEN HOSPITAL SCREENS DECLARED NEITHER OF THESE, and the seven screens outside
		/// the hospital declared both. So every how-to answer about the hospital named no
		/// place and offered no link: the layer worked and had nothing to say. Taken from
		/// MainMenu.Hospital() rather than written from memory — a path somebody cannot find
		/// is worse than no path, because they go looking and blame themselves.
		/// </remarks>
		// DECLARED, NOT COPIED: the path and the URL are read from the menu and the routing
		// table, so a screen that moves takes its own answer with it. See ScreenDirectory.
		private static readonly Screen Me = Screen.At("Hospital", "Dashboard");
		public AskText Where => Me.Where;
		public string Url => Me.Url;

		/// The hospital as it stands: who is waiting, who is with a doctor, who is admitted, and
		/// what needs a hand. Read under the same permission a hospital screen already needs.
		public Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default)
			=> _desk.ReportAsync(scope, ct);

		/// The cross-cutting questions — today's board, the doctors, anything needing attention.
		/// A screen that answers its own questions better will claim them by registering its own
		/// IPageAi under its own key; this answers what no single screen owns.
		public Task<PageAnswer?> AnswerAsync(string question, AskScope scope, CancellationToken ct = default)
			=> _desk.AnswerAsync(question, scope, ct);
	}
}
