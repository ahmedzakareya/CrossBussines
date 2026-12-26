using System.Net;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H46/H47 — the patient portal's three emails, written once: the account invitation (set your password),
	// the reset link, and the notice of a change. The portal's "forgot password" and the desk's portal-accounts screen
	// send the same words through the same mailer (sent at once, stored nowhere).
	// ==========================================================================================
	public static class HospitalPortalMails
	{
		private static string E(string s) => WebUtility.HtmlEncode(s);
		/// The email's frame, in the direction of the language it is written in: an Arabic email reads right to left.
		private static string Box => "<div dir=\"" + Dir + "\" style=\"font-family:Arial,sans-serif;font-size:15px;color:#1e2129;text-align:" + (Rtl ? "right" : "left") + "\">";
		private static bool Rtl => System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;
		private static string Dir => Rtl ? "rtl" : "ltr";
		/// A user name inside a sentence: kept left to right whatever the sentence around it.
		private static string Name(string s) => "<b dir=\"ltr\" style=\"unicode-bidi:isolate\">" + E(s) + "</b>";
		private static string Button(string link, string text) =>
			"<p><a href=\"" + E(link) + "\" style=\"display:inline-block;background:#3A5795;color:#ffffff;padding:12px 22px;border-radius:6px;text-decoration:none\">" + E(text) + "</a></p>";

		public static (string Subject, string Html) Reset(IStringLocalizer t, string link, string userName) =>
			(t["Reset your patient portal password"].Value,
			 Box + "<p>" + E(t["We were asked to reset the password of your patient portal account"].Value) + " " + Name(userName) + ".</p>" + Button(link, t["Set a new password"].Value) +
			 "<p style=\"color:#6b7280\">" + E(t["The link works for {0}, once. If you did not ask for it, ignore this email: your password stays as it is.", HospitalUi.Minutes(HospitalPortalPasswordRules.LinkMinutes, k => t[k].Value)].Value) + "</p></div>");

		/// SQL-127: the two-step sign-in code.
		public static (string Subject, string Html) SignInCode(IStringLocalizer t, string code) =>
			(t["Your patient portal sign-in code"].Value,
			 Box + "<p>" + E(t["Your sign-in code is"].Value) + "</p><p style=\"font-size:28px;font-weight:bold;letter-spacing:6px;direction:ltr\">" + E(code) + "</p>" +
			 "<p style=\"color:#6b7280\">" + E(t["The code works for {0}, once. If you did not try to sign in, change your password: someone knows it.", HospitalUi.Minutes(HospitalPortalCodeRules.Minutes, k => t[k].Value)].Value) + "</p></div>");

		/// The sign-in code by text message (when an SMS provider is connected): short, the code first, no link.
		public static string SignInCodeText(IStringLocalizer t, string code) =>
			t.GetString("Your sign-in code is {0}. It works for {1}, once. Do not give it to anyone.", code, HospitalUi.Minutes(HospitalPortalCodeRules.Minutes, k => t[k].Value)).Value;

		/// The consultant portal's sign-in code: the same words, the consultant portal's subject.
		public static (string Subject, string Html) ConsultSignInCode(IStringLocalizer t, string code) =>
			(t["Your consultant portal sign-in code"].Value,
			 Box + "<p>" + E(t["Your sign-in code is"].Value) + "</p><p style=\"font-size:28px;font-weight:bold;letter-spacing:6px;direction:ltr\">" + E(code) + "</p>" +
			 "<p style=\"color:#6b7280\">" + E(t["The code works for {0}, once. If you did not try to sign in, change your password: someone knows it.", HospitalUi.Minutes(HospitalPortalCodeRules.Minutes, k => t[k].Value)].Value) + "</p></div>");

		public static (string Subject, string Html) Invite(IStringLocalizer t, string link, string userName) =>
			(t["Your patient portal account is ready"].Value,
			 Box + "<p>" + E(t["The hospital opened a patient portal account for you. Your user name is"].Value) + " " + Name(userName) + ".</p>" + Button(link, t["Set your password"].Value) +
			 "<p style=\"color:#6b7280\">" + E(t["The link works for {0} hours, once.", HospitalPortalPasswordRules.InviteHours].Value) + "</p></div>");

		/// H48: an earlier time with the same doctor, held for this patient for a few minutes; taken or declined from the link.
		public static (string Subject, string Html) Offer(IStringLocalizer t, string link, HospitalWaitlistOfferMail m)
		{
			static string When(DateTime d) => d.ToString("yyyy-MM-dd  HH:mm", System.Globalization.CultureInfo.InvariantCulture);
			return (t["An earlier appointment is free"].Value,
			 Box + "<p>" + E(t["An earlier time with {0} has freed up for {1}.", m.DoctorName, m.PatientName].Value) + "</p>" +
			 "<table style=\"border-collapse:collapse;margin:8px 0 4px\"><tr><td style=\"color:#6b7280;padding:4px 12px 4px 0\">" + E(t["The earlier time"].Value) + "</td><td style=\"padding:4px 0\"><b dir=\"ltr\">" + E(When(m.NewStart)) + "</b></td></tr>" +
			 "<tr><td style=\"color:#6b7280;padding:4px 12px 4px 0\">" + E(t["Your appointment now"].Value) + "</td><td style=\"padding:4px 0\" dir=\"ltr\">" + E(When(m.OldStart)) + "</td></tr></table>" +
			 Button(link, t["See the offer"].Value) +
			 "<p style=\"color:#6b7280\">" + E(t["It is held for you for {0}. If you take it, your later appointment is released by itself; if you do not answer, it goes to the next patient waiting.", HospitalUi.Minutes(Convert.ToInt32(m.Minutes), k => t[k].Value)].Value) + "</p></div>");
		}

		public static (string Subject, string Html) Changed(IStringLocalizer t, string userName) =>
			(t["Your patient portal password was changed"].Value,
			 Box + "<p>" + E(t["The password of your patient portal account was just changed, and every other device was signed out."].Value) + " " + Name(userName) + "</p>" +
			 "<p style=\"color:#6b7280\">" + E(t["Wasn't you? Call the hospital at once."].Value) + "</p></div>");

		/// sg109: the hospital turned the account's authenticator app off (a lost phone). The key is never in it.
		public static (string Subject, string Html) AuthenticatorReset(IStringLocalizer t, string userName) =>
			(t["The authenticator app of your patient portal was turned off"].Value,
			 Box + "<p>" + E(t["The hospital turned off the authenticator app of your patient portal account. Until you set it up again, your sign-in code comes by email."].Value) + " " + Name(userName) + "</p>" +
			 "<p style=\"color:#6b7280\">" + E(t["Wasn't you? Call the hospital at once."].Value) + "</p></div>");
	}
}
