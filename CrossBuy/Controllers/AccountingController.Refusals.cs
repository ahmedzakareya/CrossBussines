using CrossBuy.BL;

namespace CrossBuy.Controllers
{
	// sg58: the one way this controller refuses a form. The message is a SharedResources key with its values apart; each
	// value is isolated (U+2066 ... U+2069) so a number or a date keeps its own order inside an Arabic sentence. The view
	// reads it back with FormRefusal and shows it in red under the field (or at the top of the form), never as a toast.
	public partial class AccountingController
	{
		private async Task RefuseAsync(string form, FieldRefusal r, object? typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			var args = r.Args.Select(a => (object)("⁦" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + "⁩")).ToArray();
			FormRefusal.Write(TempData, form, r.Field, L[r.Message, args].Value, typed);
		}
	}
}
