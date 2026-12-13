namespace CrossBuy.Models
{
	/// <summary>
	/// What Views/Shared/_PageAi.cshtml needs to stand on a screen.
	/// </summary>
	/// <remarks>
	/// THE PANEL IS GENERIC AND THE ENDPOINTS ARE NOT, and that split is the point. The assistant's
	/// behaviour — report, plan, confirm, run — is the same on every screen, so it is written once.
	/// The URLs are the module's own, carrying the module's own permission attribute where the
	/// authorization analyzer can see it. A second screen joins by registering its IPageAi and
	/// IPageAction and passing four URLs; it writes no panel of its own.
	/// </remarks>
	public sealed record PageAiPanel(
		string Page,
		string Title,
		string ReportUrl,
		string ActionsUrl,
		string PlanUrl,
		string RunUrl,
		/// The streamed conversation. Empty leaves the panel with its report and its acts only —
		/// a screen can join before it has a model behind it.
		string ChatUrl = "",
		/// The microphone. Its speech service (Ai/Hear) sits behind the EMPLOYEE session, so a screen
		/// for another audience — the client portal — turns it off rather than show a button that
		/// can only fail for the person pressing it.
		bool Voice = true);
}
