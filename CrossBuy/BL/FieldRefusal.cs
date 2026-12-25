using System.Text.Json;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace CrossBuy.BL
{
	/// A refusal of one field: Message is a SharedResources key (English); Args fill its {0}, {1}. An empty Field
	/// means the whole form (shown at the top of the form, still in red, never a toast).
	public sealed record FieldRefusal(string Field, string Message, params object[] Args);

	/// <summary>
	/// sg58: the one carrier of a form refusal across a redirect (owner rule: a refusal is red under its field, never a
	/// toast). The controller writes it after localizing the message; the view reads it back with what was typed and
	/// reopens the form. TempData "FormErr" = "&lt;form&gt;|&lt;field&gt;|&lt;message&gt;" and "FormTyped" = the typed
	/// values as JSON. The form name tells two forms on one page apart (asset | category | revalue | impair | …).
	/// </summary>
	public sealed class FormRefusal
	{
		public const string ErrKey = "FormErr";
		public const string TypedKey = "FormTyped";

		private static readonly FormRefusal None = new(null, "", "", null, null);
		private readonly string _field, _message;
		private readonly JsonElement? _typed;
		private readonly string? _typedJson;

		private FormRefusal(string? form, string field, string message, JsonElement? typed, string? typedJson)
		{
			Form = form; _field = field; _message = message; _typed = typed; _typedJson = typedJson;
		}

		/// The form the refusal belongs to, or null when there is none.
		public string? Form { get; }

		public static void Write(ITempDataDictionary tempData, string form, string field, string message, object? typed)
		{
			tempData[ErrKey] = form + "|" + field + "|" + message;
			if (typed != null) tempData[TypedKey] = JsonSerializer.Serialize(typed);
		}

		public static FormRefusal From(ITempDataDictionary tempData)
		{
			var parts = (tempData[ErrKey] as string)?.Split('|', 3);
			if (parts is not { Length: 3 }) return None;
			var json = tempData[TypedKey] as string;
			JsonElement? typed = null;
			if (!string.IsNullOrEmpty(json))
			{
				try { typed = JsonDocument.Parse(json).RootElement; } catch (JsonException) { json = null; }
			}
			return new FormRefusal(parts[0], parts[1], parts[2], typed, json);
		}

		/// The refusal is this form's: the view reopens it.
		public bool Is(string form) => Form != null && Form == form;

		/// The message under one field of the form, or null.
		public string? For(string form, string field) =>
			Is(form) && _field.Length > 0 && string.Equals(_field, field, StringComparison.OrdinalIgnoreCase) ? _message : null;

		/// The message for the form as a whole (no field), or null.
		public string? FormLevel(string form) => Is(form) && _field.Length == 0 ? _message : null;

		public string Invalid(string form, string field) => For(form, field) != null ? "is-invalid" : "";

		/// What was typed into one field of the form, as text, or null.
		public string? Typed(string form, string key)
		{
			if (!Is(form) || _typed is not JsonElement t || t.ValueKind != JsonValueKind.Object || !t.TryGetProperty(key, out var v)) return null;
			return v.ValueKind switch
			{
				JsonValueKind.String => v.GetString(),
				JsonValueKind.Number => v.ToString(),
				JsonValueKind.True => "true",
				JsonValueKind.False => "false",
				_ => null,
			};
		}

		/// Everything typed into the form, as the JSON the controller kept (for a form that refills itself in script).
		public string? TypedJson(string form) => Is(form) ? _typedJson : null;
	}
}
