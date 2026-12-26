namespace CrossBuy.Models
{
	/// p127: the one file picker (Views/Shared/_FilePick.cshtml). Accept is the input's accept list; Hook the data- attribute
	/// a screen's script finds the input by ("data-dv-file", or "data-op=file"); Name the form field's name when the screen
	/// posts a form; Multiple lets several files be chosen; Required stops the form's submit with a red line under the
	/// picker when no file is chosen (a hidden input cannot use the browser's own required).
	public sealed record FilePick(string Accept, string Hook, string? Name = null, bool Multiple = false, bool Required = false);
}
