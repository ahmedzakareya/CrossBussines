using System.Globalization;
using ClosedXML.Excel;
using CrossBuy.Models.Context.Crm;
using Rules = CrossBuy.BL.CrmIdentity.CrmDuplicateRules;

namespace CrossBuy.BL.CrmImport
{
	/// <summary>
	/// THE ONE-ROW VISIBILITY RULE of CRM, pure. Every scoped CRM list narrows to
	/// <c>OwnerEmployeeId == null || scope.Contains(owner)</c>; the single-record reads apply the same rule through
	/// <see cref="Sees"/>. scope null = unrestricted (manager with team, marketing, viewer); an EMPTY scope sees nothing;
	/// an unowned row is visible to a permitted reader.
	/// </summary>
	public static class CrmOwnerScope
	{
		public static bool Sees(IReadOnlyCollection<int>? scope, int? owner)
		{
			if (scope == null) return true;
			if (scope.Count == 0) return false;
			return owner is not int o || scope.Contains(o);
		}

		/// The export's second check: the rows a scoped search returned, filtered again by the same rule before a
		/// sheet is written. A file leaves the system for good, so it does not rest on one predicate alone.
		public static List<T> Visible<T>(IEnumerable<T> rows, Func<T, int?> owner, IReadOnlyCollection<int>? scope) =>
			rows.Where(r => Sees(scope, owner(r))).ToList();
	}

	/// A message in both languages. CRM services carry their own Arabic/English pairs (the resx files are not ours).
	public sealed record ImportText(string Ar, string En)
	{
		public string For(bool isAr) => isAr ? Ar : En;
	}

	public sealed record ImportCells(int RowNo, string?[] Cells);

	public sealed class LeadImportRow
	{
		public int RowNo { get; init; }
		public string?[] Cells { get; init; } = Array.Empty<string>();
		public List<ImportText> Issues { get; } = new();
		public bool Ok => Issues.Count == 0;
		public string? Cell(int i) => i < Cells.Length ? LedgerImportService.Clean(Cells[i]) : null;
	}

	/// A record already on file that an imported row could duplicate. Visible = the importer may see it; a hidden one
	/// is reported without its name, so an import never reveals what the lists hide.
	public sealed record ImportExisting(string Kind, int Id, string Name, bool Visible, string? Phone, string? Email);

	public sealed class LeadImportReview
	{
		public List<LeadImportRow> Rows { get; init; } = new();
		public ImportText? Refusal { get; set; }
		public int OkRows => Rows.Count(r => r.Ok);
		public int ErrorRows => Rows.Count(r => !r.Ok);
		public bool CanApply => Refusal == null && ErrorRows == 0 && OkRows > 0;
	}

	/// <summary>
	/// CRM gaps §7 PHASE 1 item 6 — the lead import, pure. The file is read in memory and never stored; every row is
	/// checked and its reasons shown under it; the confirm checks every row again from the start and writes all or
	/// nothing. A duplicate is REFUSED with the record it matches, never merged: the same CrmDuplicateRules the
	/// screens use decide what "the same person" means.
	/// </summary>
	public static class CrmLeadImport
	{
		/// The caps. A file over either is refused as a whole, with the limit in the message.
		public const int MaxRows = 1000;
		public const long MaxBytes = 2_000_000;

		public const int ColName = 0, ColNameEn = 1, ColCompany = 2, ColPhone = 3, ColEmail = 4, ColSource = 5, ColSegment = 6, ColValue = 7, ColNotes = 8;

		/// The template's columns by position, with each one's column width in the table (0 = not text).
		public static readonly IReadOnlyList<(string Ar, string En, int Max)> Columns = new[]
		{
			("الاسم", "Name", 200), ("الاسم بالإنجليزية", "English name", 200), ("الشركة", "Company", 200),
			("الهاتف", "Phone", 60), ("البريد الإلكتروني", "Email", 160), ("المصدر", "Source", 80),
			("الشريحة", "Segment", 80), ("القيمة المتوقعة", "Expected value", 0), ("ملاحظات", "Notes", 1000),
		};

		public const decimal MaxValue = 999_999_999_999m;

		// ---------------------------------------------------------------- messages
		public static readonly ImportText NotAWorkbook = new("تعذّرت قراءة الملف: استخدم القالب الذي تنزّله من هذه الشاشة", "The file could not be read: use the template downloaded from this screen");
		public static readonly ImportText WrongHeaders = new("عناوين الأعمدة لا تطابق القالب: نزّل القالب واملأه كما هو", "The column headings do not match the template: download the template and fill it as it is");
		public static readonly ImportText NoRows = new("لا توجد في الملف صفوف للاستيراد", "The file has no rows to import");
		public static readonly ImportText ChooseFile = new("اختر ملف Excel بامتداد ‎.xlsx", "Choose an Excel file (.xlsx)");
		public static readonly ImportText RowsChanged = new("لم تعد الصفوف تجتاز الفحص: ارفع الملف من جديد", "The rows no longer pass the checks: upload the file again");
		public static readonly ImportText NoEmployee = new("حسابك غير مرتبط بموظف، فلا يمكن أن تكون مالك العملاء المستوردين", "Your account is not linked to an employee, so you cannot own the imported leads");
		public static ImportText TooBig(long bytes) => new($"حجم الملف {Mb(bytes)} ميجابايت، والحد الأقصى {Mb(MaxBytes)} ميجابايت", $"The file is {Mb(bytes)} MB; the limit is {Mb(MaxBytes)} MB");
		public static ImportText TooManyRows(int n) => new($"عدد صفوف الملف {n}، والحد الأقصى لكل استيراد {MaxRows}: قسّمه إلى أكثر من ملف", $"The file has {n} rows; the limit is {MaxRows} rows per import: split it into several files");
		static string Mb(long b) => (b / 1_000_000m).ToString("0.#", CultureInfo.InvariantCulture);

		static ImportText Missing(int col) => new($"«{Columns[col].Ar}» مطلوب", $"{Columns[col].En} is required");
		static ImportText TooLong(int col) => new($"«{Columns[col].Ar}» يتجاوز الحد الأقصى لعدد الحروف ({Columns[col].Max})", $"{Columns[col].En} is longer than {Columns[col].Max} characters");
		static readonly ImportText BadEmail = new("البريد الإلكتروني غير صحيح", "The email address is not valid");
		static readonly ImportText BadPhone = new("رقم الهاتف غير صحيح: يلزم سبعة أرقام على الأقل", "The phone number is not valid: it needs at least seven digits");
		static readonly ImportText BadValue = new("القيمة المتوقعة ليست رقمًا موجبًا صحيحًا", "The expected value is not a valid positive number");
		static readonly ImportText NoReach = new("يلزم هاتف أو بريد إلكتروني ليُعرف العميل ويُتواصل معه", "A phone or an email is needed to identify and reach the lead");
		static ImportText SameAsRow(int row, bool phone) => phone
			? new($"الهاتف نفسه في الصف {row} من الملف", $"The same phone is on row {row} of the file")
			: new($"البريد الإلكتروني نفسه في الصف {row} من الملف", $"The same email is on row {row} of the file");
		static ImportText OnFile(ImportExisting e) => e.Visible
			? new($"مسجّل من قبل: {KindAr(e.Kind)} «{e.Name}» (رقم {e.Id})", $"Already on file: {KindEn(e.Kind)} \"{e.Name}\" (No. {e.Id})")
			: new($"مسجّل من قبل في {KindAr(e.Kind)} لا تملك صلاحية رؤيته", $"Already on file in a {KindEn(e.Kind).ToLowerInvariant()} you cannot see");
		static string KindAr(string k) => k switch { "Contact" => "جهة اتصال", "Account" => "حساب", _ => "عميل محتمل" };
		static string KindEn(string k) => k switch { "Contact" => "Contact", "Account" => "Account", _ => "Lead" };

		// ---------------------------------------------------------------- the file

		/// The rows of the first sheet. Refuses a file that is not a workbook, whose heading row is not the template's
		/// (in either language), or that holds more rows than the cap: the whole file, with the reason.
		public static (List<ImportCells>? Rows, ImportText? Refusal) Parse(Stream file)
		{
			try
			{
				using var wb = new XLWorkbook(file);
				var ws = wb.Worksheets.First();
				var head = ws.Row(1);
				for (int c = 0; c < Columns.Count; c++)
				{
					var h = LedgerImportService.Clean(head.Cell(c + 1).GetFormattedString());
					if (h != Columns[c].Ar && !string.Equals(h, Columns[c].En, StringComparison.OrdinalIgnoreCase)) return (null, WrongHeaders);
				}
				var rows = new List<ImportCells>();
				foreach (var row in ws.RowsUsed().Where(r => r.RowNumber() > 1))
				{
					var cells = new string?[Columns.Count];
					for (int c = 0; c < Columns.Count; c++)
					{
						var v = row.Cell(c + 1).Value;
						cells[c] = v.IsNumber ? ((decimal)v.GetNumber()).ToString("0.##########", CultureInfo.InvariantCulture)
							: LedgerImportService.Clean(row.Cell(c + 1).GetFormattedString());
					}
					if (cells.All(x => x == null)) continue;
					rows.Add(new ImportCells(row.RowNumber(), cells));
					if (rows.Count > MaxRows) return (null, TooManyRows(ws.RowsUsed().Count(r => r.RowNumber() > 1)));
				}
				if (rows.Count == 0) return (null, NoRows);
				return (rows, null);
			}
			catch (Exception ex) when (ex is not OperationCanceledException) { return (null, NotAWorkbook); }
		}

		/// The template: the heading row in the reader's language, and a second sheet explaining each column.
		public static byte[] Template(bool isAr)
		{
			using var wb = new XLWorkbook();
			var ws = wb.AddWorksheet(isAr ? "العملاء المحتملون" : "Leads");
			ws.RightToLeft = isAr;
			for (int c = 0; c < Columns.Count; c++) ws.Cell(1, c + 1).Value = isAr ? Columns[c].Ar : Columns[c].En;
			ws.Row(1).Style.Font.Bold = true;
			ws.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E7F0FF");
			ws.SheetView.FreezeRows(1);
			ws.Column(ColPhone + 1).Style.NumberFormat.Format = "@";   // a phone is text: "0096599..." keeps its zeros
			foreach (var col in ws.Columns(1, Columns.Count)) col.Width = 22;
			var help = wb.AddWorksheet(isAr ? "طريقة التعبئة" : "How to fill");
			help.RightToLeft = isAr;
			var lines = isAr
				? new[] { "صف لكل عميل محتمل، ابتداءً من الصف الثاني. لا تغيّر عناوين الأعمدة.", "الاسم مطلوب، ومعه هاتف أو بريد إلكتروني.", $"الحد الأقصى لعدد الصفوف {MaxRows}، ولحجم الملف {Mb(MaxBytes)} ميجابايت.", "يُرفض الصف إذا كان هاتفه أو بريده مسجّلًا من قبل، أو مكررًا في الملف نفسه.", "أنت مالك العملاء المستوردين، وحالتهم «جديد». لا تُسجَّل لهم موافقة على المراسلة." }
				: new[] { "One lead per row, from row 2. Do not change the headings.", "The name is required, with a phone or an email.", $"At most {MaxRows} rows and {Mb(MaxBytes)} MB per file.", "A row is refused when its phone or email is already on file, or repeated in the same file.", "You own the imported leads and their status is New. No messaging consent is recorded for them." };
			for (int i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = lines[i];
			help.Column(1).Width = 100;
			using var ms = new MemoryStream();
			wb.SaveAs(ms);
			return ms.ToArray();
		}

		// ---------------------------------------------------------------- the checks

		/// Every row checked: its own fields first, then duplicates in the file and against what is on file.
		public static List<LeadImportRow> Check(IReadOnlyList<ImportCells> cells, IReadOnlyList<ImportExisting> existing)
		{
			var rows = cells.Select(c => new LeadImportRow { RowNo = c.RowNo, Cells = c.Cells }).ToList();
			foreach (var r in rows) CheckFields(r);
			Dedupe(rows, existing);
			return rows;
		}

		public static void CheckFields(LeadImportRow r)
		{
			if (r.Cell(ColName) == null) r.Issues.Add(Missing(ColName));
			for (int c = 0; c < Columns.Count; c++)
				if (Columns[c].Max > 0 && r.Cell(c) is { } v && v.Length > Columns[c].Max) r.Issues.Add(TooLong(c));
			var phone = r.Cell(ColPhone); var email = r.Cell(ColEmail);
			if (phone == null && email == null) r.Issues.Add(NoReach);
			if (phone != null && Rules.PhoneKey(phone) == null) r.Issues.Add(BadPhone);
			if (email != null && !IsEmail(email)) r.Issues.Add(BadEmail);
			var (ok, value) = LedgerImportService.ParseAmount(r.Cell(ColValue));
			if (!ok || value < 0 || value > MaxValue) r.Issues.Add(BadValue);
		}

		static bool IsEmail(string e) => Rules.EmailKey(e) != null && !e.Contains(' ') && e.IndexOf('@') == e.LastIndexOf('@')
			&& e[(e.IndexOf('@') + 1)..].Contains('.');

		/// A row whose phone or email is already on file — a lead, a contact or an account — or that repeats an earlier
		/// row of the same file is refused, naming the record it matches. "The same" is CrmDuplicateRules' decision: an
		/// identifier that belongs to one party (SharesIdentifier). A name alone never refuses a row: two people share names.
		public static void Dedupe(IReadOnlyList<LeadImportRow> rows, IReadOnlyList<ImportExisting> existing)
		{
			// BLOCKED like FindPairs: only records sharing a phone or e-mail key are compared, so a thousand rows against
			// ten thousand records cost a few thousand comparisons, not ten million. The rules still decide each pair.
			var byKey = new Dictionary<string, List<ImportExisting>>();
			void Index(string? key, ImportExisting e) { if (key == null) return; if (!byKey.TryGetValue(key, out var l)) byKey[key] = l = new(); l.Add(e); }
			foreach (var e in existing) { Index(Rules.PhoneKey(e.Phone) is { } p ? "p:" + p : null, e); Index(Rules.EmailKey(e.Email) is { } m ? "e:" + m : null, e); }

			var seenPhone = new Dictionary<string, int>(); var seenEmail = new Dictionary<string, int>();
			foreach (var r in rows)
			{
				var phone = r.Cell(ColPhone); var email = r.Cell(ColEmail);
				var pk = Rules.PhoneKey(phone); var ek = Rules.EmailKey(email);
				if (pk != null) { if (seenPhone.TryGetValue(pk, out var at)) r.Issues.Add(SameAsRow(at, true)); else seenPhone[pk] = r.RowNo; }
				if (ek != null) { if (seenEmail.TryGetValue(ek, out var at)) r.Issues.Add(SameAsRow(at, false)); else seenEmail[ek] = r.RowNo; }
				var near = (pk != null && byKey.TryGetValue("p:" + pk, out var lp) ? lp : Enumerable.Empty<ImportExisting>())
					.Concat(ek != null && byKey.TryGetValue("e:" + ek, out var le) ? le : Enumerable.Empty<ImportExisting>());
				var probe = new Rules.Candidate(-1, "", null, phone, email);
				var hit = near.FirstOrDefault(e => Rules.Evidence(probe, new Rules.Candidate(e.Id, "", null, e.Phone, e.Email)) is { } m && Rules.SharesIdentifier(m));
				if (hit != null) r.Issues.Add(OnFile(hit));
			}
		}

		/// The lead a checked row becomes. Status New, owned by the importer, no consent.
		public static Lead ToLead(LeadImportRow r, int ownerEmployeeId) => new()
		{
			Name = r.Cell(ColName)!, NameEn = r.Cell(ColNameEn), Company = r.Cell(ColCompany), Phone = r.Cell(ColPhone),
			Email = r.Cell(ColEmail), Source = r.Cell(ColSource), Segment = r.Cell(ColSegment),
			EstimatedValue = LedgerImportService.ParseAmount(r.Cell(ColValue)).Value, Notes = r.Cell(ColNotes),
			Status = "New", OwnerEmployeeId = ownerEmployeeId,
		};
	}
}
