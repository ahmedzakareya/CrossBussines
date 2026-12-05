namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// REPORT STUDIO — THE LAYOUT GALLERY (owner 2026-12-05).
	//
	// Opening a new report used to give one look for every dataset (title, date, plain table). The gallery
	// offers DESIGNED looks instead — a tax invoice, an 80 mm receipt, an account statement, a grouped list
	// with each group's share, a one-page executive summary — each BUILT from the chosen dataset's own fields,
	// so one family serves every dataset. The shapes follow the approved mock (owner: «كدا تمام اوي نفذ»),
	// which itself follows the research: the amount due is the largest figure; Arabic leads and English
	// follows; light dividers instead of heavy borders; totals in one block; a statement shows its balance in
	// seconds and its ageing as a band; a summary is one page of few KPIs.
	//
	// FULL FLEXIBILITY IS THE CONTRACT: every family returns an ordinary ReportVisualLayout of ordinary
	// elements. The author moves, deletes, restyles and rebinds any of it in the Studio, the validator
	// re-checks it, versions and forks work as for anything else. Nothing here is privileged.
	//
	// Fields are read by ROLE from the definition's metadata (document number, date, due date, party,
	// amounts, a groupable field, a debt-age bucket…). A role the dataset lacks is simply left out of the
	// page; a family that cannot stand without one (grouped needs a groupable field; the summary needs a
	// category) builds the plain look and says so (`FellBack`). Colours: navy, blue, soft blue; no green, no amber.
	// ============================================================================================
	public static class ReportLayoutGallery
	{
		public const string Plain = "plain", Invoice = "invoice", Receipt = "receipt", Statement = "statement", Grouped = "grouped", Summary = "summary", Medical = "medical";
		private const string Alert = "#C62A3E";

		public sealed record Family(string Key, string TitleAr, string TitleEn, string DescriptionAr, string DescriptionEn, string? NeedsAr, string? NeedsEn);

		public static readonly IReadOnlyList<Family> Families = new[]
		{
			new Family(Invoice, "فاتورة ضريبية / مستند", "Tax invoice / document", "ترويسة بالشعار، شريط بيانات المستند، بطاقتا «من» و«إلى»، جدول الأصناف، كتلة الإجماليات والمستحق بخط كبير، المبلغ بالحروف، السداد والختم.", "Letterhead, the document's facts strip, From and Bill-to cards, the lines, the totals block with the amount due large, amount in words, payment and stamp.", null, null),
			new Family(Receipt, "إيصال حراري 80 مم", "80 mm receipt", "فاتورة مبسطة: بيانات المحل والإيصال، الأصناف، الإجمالي بخط كبير، ورمز QR.", "Simplified invoice: shop and receipt details, the lines, the total large, a QR code.", null, null),
			new Family(Statement, "كشف حساب", "Account statement", "صاحب الحساب وتاريخ الكشف، بطاقات الأرصدة، شريط أعمار الديون، والحركات بالتاريخ.", "Account holder and statement date, balance cards, the ageing band, movements by date.", null, null),
			new Family(Grouped, "قائمة مجمّعة بإجماليات", "Grouped list with subtotals", "كل مجموعة بعنوانها ونسبتها من الإجمالي، إجمالي لكل مجموعة تحت أعمدته، وإجمالي عام.", "Each group with its heading and share of the total, a subtotal under its columns, a grand total.", "يحتاج حقلًا يمكن التجميع به", "Needs a field to group by"),
			new Family(Summary, "ملخص الإدارة (صفحة واحدة)", "Executive summary (one page)", "بطاقات المؤشرات، رسم شهري، التوزيع حسب التصنيف، ثم التفاصيل.", "KPI cards, a monthly chart, the split by category, then the details.", "يحتاج حقلًا نصيًا للتصنيف", "Needs a text field to categorise by"),
			new Family(Medical, "مستند طبي", "Medical document", "شريط المريض والطبيب، التواريخ، قسم لكل بيان سريري (الشكوى، التشخيص، الخطة، الأدوية، التعليمات) والحساسية بالأحمر، ثم توقيع الطبيب والختم.", "Patient and doctor band, the dates, a section per clinical field (complaint, diagnosis, plan, medicines, instructions) with allergies in red, then the doctor's signature and stamp.", null, null),
			new Family(Plain, "بسيط", "Plain", "العنوان والتاريخ وجدول واحد، كما كان.", "Title, date and one table, as before.", null, null),
		};

		public static bool IsKnown(string? key) => key != null && Families.Any(f => f.Key == key);

		public sealed record Result(ReportVisualLayout Layout, bool FellBack);

		// ---- palette ---------------------------------------------------------------------------------
		private const string Navy = "#1F2D4D", Blue = "#3A5795", Soft = "#EDF1F8", Soft2 = "#F6F8FC", Ink = "#071437", Body = "#4B5675", Muted = "#78829D", Rule = "#DBDFE9", White = "#FFFFFF", SoftText = "#B9C3DA";

		private static ReportPageSetup A4() => new() { PageSize = ReportPageSize.A4, MarginTopMm = 13, MarginBottomMm = 12, MarginLeftMm = 14, MarginRightMm = 14, ShowHeader = false, ShowFooter = false, ShowPageNumbers = false, RepeatHeaderRow = true };
		private static ReportPageSetup Roll() => new() { PageSize = ReportPageSize.Thermal80, MarginTopMm = 4, MarginBottomMm = 4, MarginLeftMm = 4, MarginRightMm = 4, ShowHeader = false, ShowFooter = false, ShowPageNumbers = false, RepeatHeaderRow = false };
		private static double Need(double pt) => HospitalDeskLayouts.Need(pt);

		// ---- element helpers -------------------------------------------------------------------------
		private sealed class B
		{
			private int _n;
			public string Id() => "g" + (++_n);

			public static ReportElementStyle S(double pt, bool bold = false, string color = Ink, ReportTextAlign align = ReportTextAlign.Start,
				string? background = null, string? border = null, string? number = null, string? date = null, ReportVerticalAlign v = ReportVerticalAlign.Middle) => new()
			{
				FontSizePt = pt, Bold = bold, Color = color, Align = align, VerticalAlign = v,
				Background = background, BorderColor = border, BorderStyle = border == null ? ReportBorderStyle.None : ReportBorderStyle.Solid,
				BorderWidthMm = 0.3, PaddingMm = background != null ? 1.2 : 0.5, NumberFormat = number, DateFormat = date,
			};

			public ReportElement Text(string ar, string en, double x, double y, double w, double h, ReportElementStyle s, bool bilingual = false)
				=> new() { Id = Id(), Kind = ReportElementKind.Text, Text = ar, TextEn = en, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s, Bilingual = bilingual };
			public ReportElement Label(ReportColumn c, double x, double y, double w)
				=> Text(c.TitleAr, c.TitleEn, x, y, w, Need(7.5) + Need(6), S(7.5, true, Muted, v: ReportVerticalAlign.Top), bilingual: true);
			public ReportElement Field(string key, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.Field, FieldKey = key, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Sys(ReportSystemField f, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.SystemField, SystemField = f, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Sum(string key, ReportAggregate agg, double x, double y, double w, double h, ReportElementStyle s, bool share = false)
				=> new() { Id = Id(), Kind = ReportElementKind.Summary, FieldKey = key, Aggregate = agg, ShareOfTotal = share, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Words(string key, string? currency, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.AmountWords, FieldKey = key, Aggregate = ReportAggregate.Sum, Text = currency, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Logo(double x, double y, double w, double h)
				=> new() { Id = Id(), Kind = ReportElementKind.Image, ImageRole = ReportImageRole.CompanyLogo, Fit = ReportImageFit.Contain, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = new ReportElementStyle() };
			public ReportElement Line(double x, double y, double w, string color = Rule, double width = 0.3, ReportBorderStyle style = ReportBorderStyle.None)
				=> new() { Id = Id(), Kind = ReportElementKind.Line, XMm = x, YMm = y, WidthMm = w, HeightMm = 0, Style = new ReportElementStyle { BorderColor = color, BorderWidthMm = width, BorderStyle = style } };
			// a VERTICAL rule is a 0.3 mm filled rectangle: the Line element draws a top border only
			public ReportElement VLine(double x, double y, double h, string color = Rule)
				=> new() { Id = Id(), Kind = ReportElementKind.Rectangle, XMm = x, YMm = y, WidthMm = 0.3, HeightMm = h, Style = new ReportElementStyle { Background = color, PaddingMm = 0 } };
			public ReportElement Box(double x, double y, double w, double h, string? border, string? fill, ReportBorderStyle style = ReportBorderStyle.Solid)
				=> new() { Id = Id(), Kind = ReportElementKind.Rectangle, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = new ReportElementStyle { BorderColor = border, BorderStyle = border == null ? ReportBorderStyle.None : style, BorderWidthMm = 0.3, Background = fill } };
			public ReportElement Qr(string key, double x, double y, double size)
				=> new() { Id = Id(), Kind = ReportElementKind.QrCode, FieldKey = key, XMm = x, YMm = y, WidthMm = size, HeightMm = size, Style = new ReportElementStyle() };
			public ReportElement Icon(ReportIcon icon, double x, double y, double size, string color)
				=> new() { Id = Id(), Kind = ReportElementKind.Icon, Icon = icon, XMm = x, YMm = y, WidthMm = size, HeightMm = size, Style = new ReportElementStyle { Color = color } };
		}

		// ---- reading the dataset by role ---------------------------------------------------------------
		private static bool K(ReportColumn c, params string[] parts) => parts.Any(p => c.Key.Contains(p, StringComparison.OrdinalIgnoreCase));
		private static bool Texty(ReportColumn c) => c.Type is ReportFieldType.String or ReportFieldType.EntityRef;
		private static string? DateFmt(ReportColumn c) => c.Type is ReportFieldType.Date ? "yyyy-MM-dd" : c.Type is ReportFieldType.DateTime ? "yyyy-MM-dd HH:mm" : null;

		/// AN AMOUNT TO ADD UP: money, or a number the dataset sums - never a unit price, a rate, a quantity, or a
		/// running balance (summing a balance column adds every row's balance together, which means nothing).
		private static bool IsAmount(ReportColumn c)
			=> (c.Type == ReportFieldType.Money || (c.IsNumeric && c.Aggregate == ReportAggregate.Sum))
			   && !K(c, "Price", "Rate", "Qty", "Quantity", "UnitCost", "Percent", "Pct", "Balance");

		private sealed class Roles
		{
			public required List<ReportColumn> All { get; init; }
			public required List<ReportColumn> Visible { get; init; }
			public string Title { get; set; } = "";
			public ReportColumn? DocNo, DocDate, DueDate, Reference, Status, Party, Company, CompanyAddress, CompanyPhone, CompanyTax, Branch, MainMoney, Category, Group, AgeBucket, Description, Quantity;
			// the people on a medical document, and a document's STORED totals (header fields, repeated on every line)
			public ReportColumn? Payer, Policy, Doctor, DoctorTitle, DoctorLicense, Due, Allergies, SignedBy, SignedAt;
			public List<ReportColumn> HeaderTotals = new(), AfterDue = new(), Clinical = new(), ClinicalFacts = new();
			public List<ReportColumn> Money = new(), PartyExtras = new();

			public static Roles Of(IReadOnlyList<ReportColumn> columns)
			{
				var all = columns.Where(c => !c.Internal).ToList();
				var visible = all.Where(c => c.VisibleByDefault).ToList();
				if (visible.Count == 0) visible = all;
				ReportColumn? Key(params string[] keys) => keys.Select(k => all.FirstOrDefault(c => c.Key.Equals(k, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(c => c != null);

				var r = new Roles { All = all, Visible = visible };
				r.Company = Key("CompanyName");
				r.CompanyAddress = Key("CompanyAddress");
				r.CompanyPhone = Key("CompanyPhone");
				r.CompanyTax = Key("CompanyTaxNo", "CompanyVatNo", "CompanyTaxNumber", "TaxRegistrationNo");
				r.Branch = Key("BranchName", "Branch");
				// THE DOCUMENT'S number, not a line's (a line-number column «م» was once taken for the invoice number)
				r.DocNo = Key("DocumentNo", "InvoiceNo", "ReceiptNo", "OrderNo", "ReturnNo", "VoucherNo", "EntryNo", "QuotationNo", "Number")
					?? visible.FirstOrDefault(c => (c.Type is ReportFieldType.String or ReportFieldType.Integer) && (c.Key.EndsWith("No", StringComparison.OrdinalIgnoreCase) || c.Key.EndsWith("Number", StringComparison.OrdinalIgnoreCase))
						&& !K(c, "Line", "Seq", "Row", "Phone", "Mobile", "Tax", "Iban", "Account"));
				r.DueDate = all.FirstOrDefault(c => c.Type is ReportFieldType.Date or ReportFieldType.DateTime && K(c, "Due"));
				r.DocDate = Key("DocumentDate", "InvoiceDate", "Date") ?? visible.FirstOrDefault(c => c.Type is ReportFieldType.Date or ReportFieldType.DateTime && c != r.DueDate);
				r.Reference = all.FirstOrDefault(c => Texty(c) && K(c, "Reference", "PoNo", "PurchaseOrder", "RefNo") && c != r.DocNo);
				r.Status = Key("Status", "StatusName", "State");
				r.Party = all.FirstOrDefault(c => Texty(c) && K(c, "Customer", "Supplier", "Vendor", "Party", "Patient", "Client") && K(c, "Name"))
					?? all.FirstOrDefault(c => Texty(c) && K(c, "Customer", "Supplier", "Vendor", "Party", "Patient", "Client", "Employee"))
					?? visible.FirstOrDefault(c => Texty(c) && K(c, "Name") && c != r.Company && c != r.Branch);
				r.PartyExtras = all.Where(c => c != r.Party && (Texty(c) || c.IsNumeric) && K(c, "Customer", "Supplier", "Vendor", "Party", "Patient", "Client")
					&& K(c, "Phone", "Mobile", "Address", "Tax", "Vat", "Code", "Mrn", "File", "Age", "Sex")).Take(4).ToList();
				r.Payer = Key("Payer", "PayerName", "Insurer", "InsurerName");
				r.Policy = Key("PolicyNo", "PolicyNumber", "MembershipNo");
				r.Doctor = Key("Attending", "DoctorName", "Doctor", "PhysicianName");   // the attending doctor of a stay before the visit doctor
				r.DoctorTitle = Key("DoctorTitle", "Specialty", "DoctorSpecialty");
				r.DoctorLicense = Key("DoctorLicense", "LicenseNo");
				r.Allergies = Key("Allergies", "Allergy");
				r.SignedBy = Key("SignedBy"); r.SignedAt = Key("SignedAt");
				// A DOCUMENT'S TOTALS ARE ITS STORED FIELDS, not a sum of its lines (a header discount is not on any line):
				// the subtotal-type lines, the amount due, and what follows it (paid, waived, remaining).
				r.HeaderTotals = new[] { "SubTotal", "TotalGross", "Discount", "TotalDiscount", "TaxTotal", "TotalVat", "TotalInsurer", "TotalPatient" }
					.Select(k => Key(k)).Where(c => c != null).Cast<ReportColumn>().ToList();
				r.Due = Key("NetDue", "GrandTotal", "AmountDue", "TotalAmount");
				if (r.Due != null) r.HeaderTotals.Remove(r.Due);
				r.AfterDue = new[] { "Paid", "Remaining" }.Select(k => Key(k)).Where(c => c != null).Cast<ReportColumn>().ToList();
				// CLINICAL SECTIONS: the long texts a medical document is made of, in the order a reader expects them
				string[] clinicalOrder = { "ChiefComplaint", "AdmissionReason", "Reason", "MedicalCondition", "History", "Findings", "Examination", "Diagnosis", "FinalDiagnosis", "Diagnoses",
					"Impression", "Course", "HospitalCourse", "TreatmentPlan", "Procedures", "Medicines", "Medications", "Instructions", "Recommendation", "Recommendations", "FollowUp", "Summary",
					"DischargeCondition", "ConditionAtDischarge", "Condition", "Notes" };
				r.Clinical = clinicalOrder.Select(k => Key(k)).Where(c => c != null && Texty(c!)).Cast<ReportColumn>().Distinct().ToList();
				r.ClinicalFacts = all.Where(c => (c.Type is ReportFieldType.Date or ReportFieldType.DateTime && c != r.DocDate && c != r.SignedAt)
					|| K(c, "StayDays", "Ward", "Bed", "Attending", "FollowUpWith", "Room", "Clinic", "Department")).Where(c => c != r.Doctor).Take(6).ToList();
				r.Money = visible.Where(IsAmount).ToList();
				string[] preferred = { "GrandTotal", "NetTotal", "Total", "TotalAmount", "NetAmount", "Amount" };
				r.MainMoney = preferred.Select(p => r.Money.FirstOrDefault(m => m.Key.Equals(p, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m != null) ?? r.Money.LastOrDefault();
				r.AgeBucket = all.FirstOrDefault(c => Texty(c) && K(c, "Bucket", "Aging", "Ageing", "AgeBand"));
				r.Group = visible.FirstOrDefault(c => c.Groupable && Texty(c) && c != r.DocNo && c != r.AgeBucket) ?? all.FirstOrDefault(c => c.Groupable && Texty(c));
				r.Category = r.Group ?? visible.FirstOrDefault(c => Texty(c) && c != r.DocNo && c != r.Company && c != r.Status);
				r.Description = all.FirstOrDefault(c => Texty(c) && K(c, "Description", "ItemName", "ServiceName")) ?? visible.FirstOrDefault(c => Texty(c) && K(c, "Name") && c != r.Party && c != r.Company && c != r.Branch);
				r.Quantity = visible.FirstOrDefault(c => c.IsNumeric && K(c, "Qty", "Quantity"));
				return r;
			}

			/// The line columns once the header has taken the document's own fields (they repeat on every line).
			public List<ReportColumn> Lines(bool documentHeader, params ReportColumn?[] exclude)
			{
				var used = new HashSet<ReportColumn>(exclude.Where(c => c != null).Cast<ReportColumn>());
				if (documentHeader)
					foreach (var c in new[] { DocNo, DocDate, DueDate, Reference, Status, Party, Company, CompanyAddress, CompanyPhone, CompanyTax, Branch,
						Payer, Policy, Doctor, DoctorTitle, DoctorLicense, Due, SignedBy, SignedAt }.Concat(PartyExtras).Concat(HeaderTotals).Concat(AfterDue))
						if (c != null) used.Add(c);
				var lines = Visible.Where(c => !used.Contains(c) && !K(c, "Company", "Currency")).ToList();
				return lines.Count > 0 ? lines : Visible.ToList();
			}
		}

		// ---- the table, scaled to the paper; returns where each column sits so totals can align under it --
		private sealed record Col(string Key, double X, double W);

		private static (ReportElement Table, List<Col> Cols) Table(B b, IReadOnlyList<ReportColumn> cols, double width, double rowMm, bool totals, int maxCols = 9, bool bilingual = true)
		{
			var use = cols.Take(maxCols).ToList();
			double declared = use.Sum(c => c.WidthMm > 0 ? c.WidthMm : 0);
			int unsized = use.Count(c => c.WidthMm <= 0);
			double each = unsized > 0 ? Math.Max(0, width - declared) / unsized : 0;
			if (unsized > 0 && each < 12) each = 12;
			double total = declared + unsized * each, scale = total > 0 ? width / total : 1;
			var t = new ReportElement { Id = b.Id(), Kind = ReportElementKind.Table, XMm = 0, YMm = 0, WidthMm = width, HeightMm = rowMm, Style = B.S(8.5), Striped = true, Bilingual = bilingual };
			var pos = new List<Col>(); double x = 0;
			foreach (var c in use)
			{
				double w = Math.Clamp((c.WidthMm > 0 ? c.WidthMm : each) * scale, 5, width);
				t.Columns.Add(new ReportTableColumn
				{
					FieldKey = c.Key, HeaderText = null, Format = c.Format, WidthMm = w,
					Align = c.EffectiveAlign == ReportAlign.End ? ReportTextAlign.End : c.EffectiveAlign == ReportAlign.Center ? ReportTextAlign.Center : ReportTextAlign.Start,
					Total = totals && IsAmount(c) ? ReportAggregate.Sum : ReportAggregate.None,
				});
				pos.Add(new Col(c.Key, x, w)); x += w;
			}
			return (t, pos);
		}

		private static ReportBand Band(ReportBandKind kind, double h = 0, string? group = null) => new() { Kind = kind, HeightMm = h, GroupFieldKey = group };

		private static ReportVisualLayout Layout(ReportPageSetup page, params ReportBand[] bands)
		{
			var l = new ReportVisualLayout { Page = page, GridMm = 1, SnapToGrid = false };
			l.Bands.AddRange(bands.Where(x => x.Elements.Count > 0 || x.Kind == ReportBandKind.Detail));
			return l;
		}

		/// THE LETTERHEAD: logo and company at the start edge (name, then address/phone/tax lines when the dataset
		/// carries them), the report's own name large at the end edge with the status chip (or the print time), then
		/// a navy rule. The heading is the ReportName system field, never frozen text, so renaming the report renames it.
		private static double Letterhead(B b, ReportBand band, Roles r, double W, bool document = false, string? title = null)
		{
			band.Elements.Add(b.Logo(0, 0, 16, 16));
			double tx = 19, ty = 1;
			if (r.Company != null) { band.Elements.Add(b.Field(r.Company.Key, tx, ty, W * 0.5, Need(13), B.S(13, true, Navy))); ty += Need(13); }
			var meta = new[] { r.CompanyAddress, r.CompanyPhone, r.CompanyTax, r.Branch }.Where(c => c != null).Cast<ReportColumn>().Take(2).ToList();
			foreach (var m in meta) { band.Elements.Add(b.Field(m.Key, tx, ty, W * 0.5, Need(7.5), B.S(7.5, color: Muted))); ty += Need(7.5); }
			// A LONG NAME takes two lines at a smaller size rather than overrunning its box.
			bool longName = (title ?? "").Length > 24;
			double tpt = longName ? 15 : 19, th = longName ? Need(15) * 2 - 1 : Need(19);
			band.Elements.Add(b.Sys(ReportSystemField.ReportName, W * 0.4, 0, W * 0.6, th, B.S(tpt, true, Navy, ReportTextAlign.End, v: ReportVerticalAlign.Top)));
			double ey = th;
			if (document && r.Status != null) { band.Elements.Add(b.Field(r.Status.Key, W - 34, ey + 1, 34, Need(8) + 1, B.S(7.5, true, Blue, ReportTextAlign.Center, background: Soft))); ey += Need(8) + 2; }
			else { band.Elements.Add(b.Sys(ReportSystemField.CurrentDateTime, W * 0.45, ey, W * 0.55, Need(7.5), B.S(7.5, color: Muted, align: ReportTextAlign.End))); ey += Need(7.5); }
			double y = Math.Max(Math.Max(ty, ey), 17) + 2;
			band.Elements.Add(b.Line(0, y, W, Navy, 0.7));
			return y + 4;
		}

		private static ReportBand PageFoot(B b, double W, string ar, string en)
		{
			var f = Band(ReportBandKind.PageFooter, 9);
			f.Elements.Add(b.Line(0, 1.5, W));
			f.Elements.Add(b.Text(ar, en, 0, 3, W * 0.6, Need(7), B.S(7, color: Muted)));
			f.Elements.Add(b.Sys(ReportSystemField.PageXOfY, W * 0.6, 3, W * 0.4, Need(7), B.S(7, color: Muted, align: ReportTextAlign.End)));
			return f;
		}

		/// A strip of facts: label (Arabic over English) above the value, cells divided by thin rules; `highlight` tints
		/// one cell soft blue - the due date on an invoice.
		private static double Facts(B b, ReportBand band, IList<ReportColumn> cells, double W, double y, ReportColumn? highlight = null)
		{
			if (cells.Count == 0) return y;
			double h = Need(7.5) + Need(6) + Need(10.5) + 2, cw = W / cells.Count;
			for (int i = 0; i < cells.Count; i++)
				if (cells[i] == highlight) band.Elements.Add(b.Box(i * cw, y, cw, h, null, Soft));
			band.Elements.Add(b.Box(0, y, W, h, Rule, null));
			for (int i = 0; i < cells.Count; i++)
			{
				double x = i * cw; var c = cells[i];
				if (i > 0) band.Elements.Add(b.VLine(x, y, h));
				band.Elements.Add(b.Label(c, x + 3, y + 1.2, cw - 6));
				bool tight = cells.Count >= 5;
				band.Elements.Add(b.Field(c.Key, x + 3, y + 1.2 + Need(7.5) + Need(6), cw - 6, Need(10.5), B.S(tight ? 9 : 10.5, true, c == highlight ? Navy : Ink,
					date: tight && c.Type is ReportFieldType.DateTime ? "yyyy-MM-dd" : DateFmt(c))));
			}
			return y + h + 4;
		}

		/// A card: a small blue heading («من · From»), the name large, up to three detail lines.
		private static void Card(B b, ReportBand band, string ar, string en, ReportColumn? name, IEnumerable<ReportColumn> lines, double x, double y, double w, double h)
		{
			band.Elements.Add(b.Box(x, y, w, h, Rule, Soft2));
			band.Elements.Add(b.Text(ar + " · " + en, en + " · " + ar, x + 3.5, y + 2, w - 7, Need(8), B.S(8, true, Blue)));
			double yy = y + 2 + Need(8);
			if (name != null) { band.Elements.Add(b.Field(name.Key, x + 3.5, yy, w - 7, Need(11), B.S(11, true, Ink))); yy += Need(11); }
			foreach (var l in lines.Take(2)) { band.Elements.Add(b.Field(l.Key, x + 3.5, yy, w - 7, Need(8), B.S(8, color: Body))); yy += Need(8); }
		}

		// =============================================================================================
		public static Result Build(string? family, string title, IReadOnlyList<ReportColumn> columns, ReportPageSetup? page = null, string? currency = null)
		{
			var r = Roles.Of(columns);
			r.Title = title;
			switch (family)
			{
				case Invoice: return new(BuildInvoice(r, currency), false);
				case Receipt: return new(BuildReceipt(r), false);
				case Statement: return new(BuildStatement(r), false);
				case Grouped: return r.Group == null ? new(ReportVisualLayout.StarterFor(title, columns, page), true) : new(BuildGrouped(r), false);
				case Summary: return r.Category == null ? new(ReportVisualLayout.StarterFor(title, columns, page), true) : new(BuildSummary(r), false);
				case Medical: return new(BuildMedical(r), false);
				default: return new(ReportVisualLayout.StarterFor(title, columns, page), false);
			}
		}

		// ---- 1. TAX INVOICE ----------------------------------------------------------------------------
		private static ReportVisualLayout BuildInvoice(Roles r, string? currency)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader);
			double y = Letterhead(b, head, r, W, document: true, title: r.Title);

			var facts = new[] { r.DocNo, r.DocDate, r.Reference, r.DueDate }.Where(c => c != null).Cast<ReportColumn>().ToList();
			y = Facts(b, head, facts, W, y, r.DueDate);

			// From / Bill-to. Without the company's own fields the seller card has nothing to say, so Bill-to takes the row.
			var seller = new[] { r.Branch, r.CompanyTax, r.CompanyAddress }.Where(c => c != null).Cast<ReportColumn>().ToList();
			double ph = Need(8) + Need(11) + Need(8) * Math.Min(2, Math.Max(1, Math.Max(r.Company != null ? seller.Count : 0, r.PartyExtras.Count))) + 3;
			if (r.Party != null && r.Payer != null)
			{
				// A PATIENT BILL: who was treated, and who pays (the insurer and the policy)
				double half = (W - 5) / 2;
				Card(b, head, "المريض", "Patient", r.Party, r.PartyExtras, 0, y, half, ph);
				Card(b, head, "جهة الدفع", "Payer", r.Payer, new[] { r.Policy, r.Doctor }.Where(c => c != null).Cast<ReportColumn>(), half + 5, y, half, ph);
				y += ph + 4;
			}
			else if (r.Party != null)
			{
				if (r.Company != null)
				{
					double half = (W - 5) / 2;
					Card(b, head, "من", "From", r.Company, seller, 0, y, half, ph);
					Card(b, head, "إلى", "Bill to", r.Party, r.PartyExtras, half + 5, y, half, ph);
				}
				else Card(b, head, "إلى", "Bill to", r.Party, r.PartyExtras, 0, y, W, ph);
				y += ph + 4;
			}
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 9);
			detail.Elements.Add(Table(b, r.Lines(true), W, 9, totals: false).Table);

			// ---- the closing block: payment/terms/QR at the start edge, totals at the end edge ----
			var foot = Band(ReportBandKind.ReportFooter);
			double tw = 72, tx = W - tw, fy = 3, rowH = Need(8) + 0.5;
			// THE STORED TOTALS when the document has them (a Field reads the first row: one document, one value) - else the
			// lines' amounts summed. The due line is the largest figure on the page; paid/remaining follow it.
			bool stored = r.Due != null;
			var lineTotals = stored ? r.HeaderTotals.Take(5).ToList() : r.Money.Where(m => m != r.MainMoney).Take(4).ToList();
			var due = stored ? r.Due : r.MainMoney;
			ReportElement Amount(ReportColumn c, double x, double y0, double w, double h, ReportElementStyle st)
				=> stored ? b.Field(c.Key, x, y0, w, h, st) : b.Sum(c.Key, ReportAggregate.Sum, x, y0, w, h, st);
			double yy = fy;
			if (lineTotals.Count > 0) foot.Elements.Add(b.Box(tx, fy, tw, lineTotals.Count * rowH, Rule, null));
			foreach (var m in lineTotals)
			{
				foot.Elements.Add(b.Text(m.TitleAr, m.TitleEn, tx + 3, yy, tw * 0.55, rowH, B.S(8, color: Body)));
				var st = B.S(8.5, true, Ink, ReportTextAlign.End, number: m.Format ?? "N2"); st.NumberFormat = m.Format ?? "N2";
				foot.Elements.Add(Amount(m, tx + tw * 0.5, yy, tw * 0.5 - 3, rowH, st));
				yy += rowH; foot.Elements.Add(b.Line(tx, yy, tw, "#E6E9F1", 0.25));
			}
			if (due != null)
			{
				double gh = Need(15) + 3;
				foot.Elements.Add(b.Box(tx, yy, tw, gh, null, Navy));
				foot.Elements.Add(b.Text("المستحق", "Amount due" + (currency != null ? " · " + currency : ""), tx + 3, yy + 1, tw * 0.42, gh - 2, B.S(9.5, true, White), bilingual: true));
				foot.Elements.Add(Amount(due, tx + tw * 0.4, yy, tw * 0.6 - 3, gh, B.S(15, true, White, ReportTextAlign.End, number: due.Format ?? "N2")));
				yy += gh;
				foreach (var a in stored ? r.AfterDue : new List<ReportColumn>())
				{
					foot.Elements.Add(b.Text(a.TitleAr, a.TitleEn, tx + 3, yy, tw * 0.55, rowH, B.S(8, color: Body)));
					foot.Elements.Add(b.Field(a.Key, tx + tw * 0.5, yy, tw * 0.5 - 3, rowH, B.S(8.5, true, a.Key.Contains("Remaining") ? Navy : Ink, ReportTextAlign.End, number: a.Format ?? "N2")));
					yy += rowH; foot.Elements.Add(b.Line(tx, yy, tw, "#E6E9F1", 0.25));
				}
				yy += 3;
				double wh = Need(8) * 2 + 3;
				foot.Elements.Add(b.Box(tx, yy, tw, wh, null, Soft2));
				foot.Elements.Add(b.Box(tx, yy, 1, wh, null, Blue));
				// the words of a STORED due read it once (Max of a value repeated on every line); of summed lines, the sum
				var words = b.Words(due.Key, currency, tx + 3, yy + 0.5, tw - 5, wh - 1, B.S(8, color: Body));
				if (stored) words.Aggregate = ReportAggregate.Max;
				foot.Elements.Add(words);
				yy += wh + 7;
			}
			foot.Elements.Add(b.Line(tx, yy, tw * 0.45, "#99A1B7"));
			foot.Elements.Add(b.Line(tx + tw * 0.55, yy, tw * 0.45, "#99A1B7"));
			foot.Elements.Add(b.Text("المستلم", "Received by", tx, yy + 1, tw * 0.45, Need(7.5), B.S(7.5, color: Muted)));
			foot.Elements.Add(b.Text("الختم", "Stamp", tx + tw * 0.55, yy + 1, tw * 0.45, Need(7.5), B.S(7.5, color: Muted)));
			yy += Need(7.5) + 2;

			double lw = W - tw - 6, ly = fy, payH = Need(8) + Need(8) * 3 + 4;
			var notes = r.All.FirstOrDefault(c => Texty(c) && c.Key.Equals("Notes", StringComparison.OrdinalIgnoreCase));
			if (r.Payer != null)
			{
				// A PATIENT BILL carries its own notes and how it was paid - a trade invoice's warranty terms mean nothing here
				foot.Elements.Add(b.Box(0, ly, lw, payH, Rule, null, ReportBorderStyle.Dashed));
				foot.Elements.Add(b.Text("ملاحظات · Notes", "Notes · ملاحظات", 3, ly + 1.5, lw - 6, Need(8), B.S(8, true, Blue)));
				if (notes != null) foot.Elements.Add(b.Field(notes.Key, 3, ly + 1.5 + Need(8), lw - 6, Need(8) * 3, B.S(8, color: Body, v: ReportVerticalAlign.Top)));
				ly += payH + 3;
				foreach (var c in r.All.Where(c => K(c, "PaymentMethod", "ReceiptNo")).Take(2))
				{
					foot.Elements.Add(b.Text(c.TitleAr, c.TitleEn, 0, ly, 30, Need(8), B.S(8, color: Muted)));
					foot.Elements.Add(b.Field(c.Key, 30, ly, lw - 30, Need(8), B.S(8.5, true, Ink))); ly += Need(8);
				}
				ly += 2;
				if (r.DocNo != null) { foot.Elements.Add(b.Qr(r.DocNo.Key, 0, ly, 22)); ly += 23; }
				foot.HeightMm = Math.Max(yy, ly) + 2;
				return Layout(page, head, detail, foot, PageFoot(b, W, "نتمنى لكم دوام الصحة", "Wishing you good health"));
			}
			foot.Elements.Add(b.Box(0, ly, lw, payH, Rule, null, ReportBorderStyle.Dashed));
			foot.Elements.Add(b.Text("طريقة السداد · Payment", "Payment · طريقة السداد", 3, ly + 1.5, lw - 6, Need(8), B.S(8, true, Blue)));
			foot.Elements.Add(b.Text("تحويل بنكي — اكتب هنا اسم البنك ورقم الحساب (IBAN). يرجى ذكر رقم الفاتورة في التحويل.",
				"Bank transfer — write the bank name and IBAN here. Please quote the invoice number.", 3, ly + 1.5 + Need(8), lw - 6, Need(8) * 3, B.S(8, color: Body, v: ReportVerticalAlign.Top)));
			ly += payH + 3;
			foot.Elements.Add(b.Text("الشروط · Terms", "Terms · الشروط", 0, ly, lw, Need(8), B.S(8, true, Blue)));
			foot.Elements.Add(b.Text("السداد خلال 30 يومًا من تاريخ الإصدار. تُطبَّق شروط الضمان حسب الشركة المصنعة.",
				"Payment within 30 days of issue. Manufacturer warranty terms apply.", 0, ly + Need(8), lw, Need(7.5) * 2, B.S(7.5, color: Body, v: ReportVerticalAlign.Top)));
			ly += Need(8) + Need(7.5) * 2 + 3;
			if (r.DocNo != null)
			{
				foot.Elements.Add(b.Qr(r.DocNo.Key, 0, ly, 24));
				foot.Elements.Add(b.Text("رمز الفاتورة", "Scan to verify", 27, ly + 7, lw - 27, Need(7.5) + Need(6), B.S(7.5, true, Muted, v: ReportVerticalAlign.Top), bilingual: true));
				ly += 25;
			}
			foot.HeightMm = Math.Max(yy, ly) + 2;
			return Layout(page, head, detail, foot, PageFoot(b, W, "شكرًا لتعاملكم معنا", "Thank you for your business"));
		}

		// ---- 6. MEDICAL DOCUMENT -------------------------------------------------------------------------
		// The research's shape for a clinical letter (discharge summary, prescription, medical report): patient identity
		// first, then the dates, then structured sections in the order a reader expects - never one free-text block -
		// allergies in red where the eye lands, and the responsible doctor with the signature and stamp at the foot.
		private static ReportVisualLayout BuildMedical(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader);
			double y = Letterhead(b, head, r, W, document: true, title: r.Title);

			// the patient band: the name large on soft blue, identity facts beside it, the doctor at the end edge
			double bandH = Need(12) + Need(7.5) + Need(9.5) + 4;
			head.Elements.Add(b.Box(0, y, W, bandH, null, Soft));
			head.Elements.Add(b.Box(0, y, 1.2, bandH, null, Blue));
			if (r.Party != null)
			{
				head.Elements.Add(b.Text(r.Party.TitleAr, r.Party.TitleEn, 4, y + 1.5, W * 0.5, Need(7.5), B.S(7.5, true, Muted)));
				head.Elements.Add(b.Field(r.Party.Key, 4, y + 1.5 + Need(7.5), W * 0.55, Need(12), B.S(12, true, Navy)));
			}
			double fx = 4, fyy = y + 1.5 + Need(7.5) + Need(12);
			foreach (var c in new[] { r.DocNo }.Concat(r.PartyExtras).Where(c => c != null).Cast<ReportColumn>().Take(5))
			{
				head.Elements.Add(b.Text(c.TitleAr, c.TitleEn, fx, fyy, 18, Need(8), B.S(7.5, color: Muted)));
				head.Elements.Add(b.Field(c.Key, fx + 18, fyy, 20, Need(8), B.S(8.5, true, Ink)));
				fx += 39; if (fx > W * 0.6) break;
			}
			if (r.Doctor != null)
			{
				double dx = W * 0.62, dw = W - dx - 3;
				head.Elements.Add(b.Text("الطبيب · Doctor", "Doctor · الطبيب", dx, y + 1.5, dw, Need(7.5), B.S(7.5, true, Muted, ReportTextAlign.End)));
				head.Elements.Add(b.Field(r.Doctor.Key, dx, y + 1.5 + Need(7.5), dw, Need(10.5), B.S(10.5, true, Ink, ReportTextAlign.End)));
				if (r.DoctorTitle != null) head.Elements.Add(b.Field(r.DoctorTitle.Key, dx, y + 1.5 + Need(7.5) + Need(10.5), dw, Need(8), B.S(8, color: Body, align: ReportTextAlign.End)));
			}
			y += bandH + 4;

			// the dates and places of the episode (admitted, discharged, follow-up, ward, length of stay…)
			var facts = new[] { r.DocDate }.Concat(r.ClinicalFacts).Where(c => c != null).Cast<ReportColumn>().Take(5).ToList();
			if (facts.Count > 1) y = Facts(b, head, facts, W, y);

			// allergies: a red band where the eye lands, before any section
			if (r.Allergies != null)
			{
				double ah = Need(9) + 3;
				head.Elements.Add(b.Box(0, y, W, ah, Alert, "#FDECEE"));
				head.Elements.Add(b.Text("الحساسية · Allergies", "Allergies · الحساسية", 3, y + 1, 40, ah - 2, B.S(8.5, true, Alert)));
				head.Elements.Add(b.Field(r.Allergies.Key, 44, y + 1, W - 47, ah - 2, B.S(9, true, Alert)));
				y += ah + 4;
			}

			// one section per clinical field: a blue heading over a rule, the text below it (starts at the top of its box).
			// SHORT fields (reason, diagnosis, procedures, condition…) sit two to a row; LONG ones (medicines, instructions,
			// plan, summary) take the full width and three lines. Each text GROWS to fit (CanGrow): a short summary stays on
			// one page, and a long course of treatment pushes what follows down and carries on to the next page.
			var leftover = r.Lines(true).Where(c => Texty(c) && !r.Clinical.Contains(c) && !r.ClinicalFacts.Contains(c) && c != r.Allergies
				&& !K(c, "Drug", "Medicine", "Dose", "Frequency", "Duration", "Test", "Result", "Service", "Code")).Take(2);
			var sections = r.Clinical.Where(c => c != r.Allergies).Concat(leftover).Distinct().ToList();
			bool Long(ReportColumn c) => K(c, "Medicines", "Medications", "Instructions", "Summary", "TreatmentPlan", "Findings", "History", "Course");
			void Section(ReportColumn c, double x, double w, int lines)
			{
				head.Elements.Add(b.Text(c.TitleAr + " · " + c.TitleEn, c.TitleEn + " · " + c.TitleAr, x, y, w, Need(8.5), B.S(8.5, true, Blue)));
				head.Elements.Add(b.Line(x, y + Need(8.5), w));
				var body = b.Field(c.Key, x, y + Need(8.5) + 0.8, w, Need(8.5) * lines - 2, B.S(8.5, color: Ink, v: ReportVerticalAlign.Top));
				body.CanGrow = true;   // a long text grows and continues on the next page; it is never cut at the box
				head.Elements.Add(body);
			}
			double secH(int lines) => Need(8.5) + 0.8 + Need(8.5) * lines - 2 + 2;
			var shorts = sections.Where(c => !Long(c)).ToList();
			for (int i = 0; i < shorts.Count; i += 2)
			{
				double half2 = (W - 6) / 2;
				Section(shorts[i], 0, i + 1 < shorts.Count ? half2 : W, 2);
				if (i + 1 < shorts.Count) Section(shorts[i + 1], half2 + 6, half2, 2);
				y += secH(2);
			}
			foreach (var c in sections.Where(Long)) { Section(c, 0, W, 3); y += secH(3); }
			head.HeightMm = y;

			// a line-based document (a prescription's medicines) gets its table; a single-record letter has none
			var lines = r.Lines(true).Where(c => !r.Clinical.Contains(c) && !r.ClinicalFacts.Contains(c) && c != r.Allergies).ToList();
			var detail = Band(ReportBandKind.Detail, 9);
			// only a document made of LINES gets a table (a prescription's medicines, a request's tests, a bill's services);
			// a one-record letter's leftover fields are not a table
			bool lineBased = lines.Any(c => K(c, "Drug", "Medicine", "Dose", "Frequency", "Duration", "Test", "Result", "Quantity", "Qty", "Service"));
			if (lineBased) detail.Elements.Add(Table(b, lines, W, 9, totals: false).Table);

			// the responsible doctor: name, specialty, licence; signature and stamp; who signed and when, if recorded
			var foot = Band(ReportBandKind.ReportFooter);
			double half = (W - 6) / 2, bh = Need(8) + Need(10.5) + Need(8) + 3;
			foot.Elements.Add(b.Box(0, 4, half, bh, Rule, Soft2));
			foot.Elements.Add(b.Text("الطبيب المسؤول · Responsible doctor", "Responsible doctor · الطبيب المسؤول", 3.5, 6, half - 7, Need(8), B.S(8, true, Blue)));
			double dy = 6 + Need(8);
			if (r.Doctor != null) { foot.Elements.Add(b.Field(r.Doctor.Key, 3.5, dy, half - 7, Need(10.5), B.S(10.5, true, Ink))); dy += Need(10.5); }
			foreach (var c in new[] { r.DoctorTitle, r.DoctorLicense, r.SignedAt }.Where(c => c != null).Cast<ReportColumn>().Take(1))
			{ foot.Elements.Add(b.Field(c.Key, 3.5, dy, half - 7, Need(8), B.S(8, color: Body, date: DateFmt(c)))); dy += Need(8); }
			foot.Elements.Add(b.Box(half + 6, 4, half, bh, Rule, null, ReportBorderStyle.Dashed));
			foot.Elements.Add(b.Text("التوقيع والختم · Signature and stamp", "Signature and stamp · التوقيع والختم", half + 9.5, 6, half - 7, Need(8), B.S(8, true, Muted)));
			if (r.DocNo != null) foot.Elements.Add(b.Qr(r.DocNo.Key, W - bh + 2, 5, bh - 2));
			foot.HeightMm = 4 + bh + 2;
			return Layout(page, head, detail, foot, PageFoot(b, W, "مستند طبي سري — لا يُسلَّم إلا لصاحبه", "Confidential medical document"));
		}

		// ---- 2. 80 mm RECEIPT --------------------------------------------------------------------------
		private static ReportVisualLayout BuildReceipt(Roles r)
		{
			var b = new B(); var page = Roll(); const double W = 72;
			var head = Band(ReportBandKind.ReportHeader); double y = 0;
			head.Elements.Add(b.Logo((W - 13) / 2, y, 13, 13)); y += 14;
			if (r.Company != null) { head.Elements.Add(b.Field(r.Company.Key, 0, y, W, Need(11), B.S(11, true, Navy, ReportTextAlign.Center))); y += Need(11); }
			foreach (var m in new[] { r.Branch, r.CompanyPhone, r.CompanyTax }.Where(c => c != null).Cast<ReportColumn>())
			{ head.Elements.Add(b.Field(m.Key, 0, y, W, Need(7.5), B.S(7.5, color: Muted, align: ReportTextAlign.Center))); y += Need(7.5); }
			y += 1;
			head.Elements.Add(b.Sys(ReportSystemField.ReportName, 12, y, W - 24, Need(8) + 1, B.S(7.5, true, Blue, ReportTextAlign.Center, background: Soft))); y += Need(8) + 3;
			head.Elements.Add(b.Line(0, y, W, "#99A1B7", 0.35, ReportBorderStyle.Dashed)); y += 2;
			var kv = new[] { r.DocNo, r.DocDate, r.Party }.Concat(r.All.Where(c => Texty(c) && K(c, "Table", "OrderType", "Cashier", "Waiter", "Server")).Take(3))
				.Where(c => c != null).Cast<ReportColumn>().Distinct().ToList();
			foreach (var c in kv)
			{
				head.Elements.Add(b.Text(c.TitleAr, c.TitleEn, 0, y, 26, Need(8.5), B.S(8, color: Muted)));
				head.Elements.Add(b.Field(c.Key, 26, y, W - 26, Need(8.5), B.S(8.5, c == r.DocNo, Ink, ReportTextAlign.End, date: DateFmt(c)))); y += Need(8.5);
			}
			y += 1; head.Elements.Add(b.Line(0, y, W, "#99A1B7", 0.35, ReportBorderStyle.Dashed)); head.HeightMm = y + 2;

			// a roll is narrow: the line's description, its quantity, its amount
			var lines = r.Lines(true);
			var cols = new[] { r.Description, r.Quantity, r.MainMoney }.Where(c => c != null && lines.Contains(c)).Cast<ReportColumn>().ToList();
			if (cols.Count < 2) cols = lines.Take(3).ToList();
			var detail = Band(ReportBandKind.Detail, 7);
			detail.Elements.Add(Table(b, cols, W, 7, totals: false, maxCols: 3, bilingual: false).Table);

			// the closing block FOLLOWS the lines on a roll (the renderer does not pin a roll's footer to a page bottom)
			var foot = Band(ReportBandKind.ReportFooter); double fy = 1;
			foreach (var m in r.Money.Where(m => m != r.MainMoney).Take(3))
			{
				foot.Elements.Add(b.Text(m.TitleAr, m.TitleEn, 0, fy, W * 0.55, Need(8.5), B.S(8, color: Muted)));
				foot.Elements.Add(b.Sum(m.Key, ReportAggregate.Sum, W * 0.5, fy, W * 0.5, Need(8.5), B.S(8.5, false, Ink, ReportTextAlign.End, number: m.Format))); fy += Need(8.5);
			}
			if (r.MainMoney != null)
			{
				double th = Need(16) + 2; fy += 1;
				foot.Elements.Add(b.Box(0, fy, W, th, null, Navy));
				foot.Elements.Add(b.Text("الإجمالي", "Total", 3, fy, W * 0.4, th, B.S(9, true, White)));
				foot.Elements.Add(b.Sum(r.MainMoney.Key, ReportAggregate.Sum, W * 0.35, fy, W * 0.65 - 3, th, B.S(16, true, White, ReportTextAlign.End, number: r.MainMoney.Format))); fy += th + 2;
			}
			foot.Elements.Add(b.Line(0, fy, W, "#99A1B7", 0.35, ReportBorderStyle.Dashed)); fy += 2;
			if (r.DocNo != null) { foot.Elements.Add(b.Qr(r.DocNo.Key, (W - 22) / 2, fy, 22)); fy += 23; }
			foot.Elements.Add(b.Text("شكرًا لزيارتكم", "Thank you for your visit", 0, fy, W, Need(9), B.S(9, true, Navy, ReportTextAlign.Center))); fy += Need(9);
			foot.HeightMm = fy + 2;
			return Layout(page, head, detail, foot);
		}

		// ---- 3. ACCOUNT STATEMENT ----------------------------------------------------------------------
		private static ReportVisualLayout BuildStatement(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader);
			double y = Letterhead(b, head, r, W, title: r.Title);

			double ph = Need(8) + Need(11) + Need(8) * Math.Max(1, Math.Min(2, r.PartyExtras.Count)) + 4, half = (W - 5) / 2;
			double sx = 0, sw = W;
			if (r.Party != null) { Card(b, head, "صاحب الحساب", "Account holder", r.Party, r.PartyExtras, 0, y, half, ph); sx = half + 5; sw = half; }
			head.Elements.Add(b.Box(sx, y, sw, ph, Rule, Soft2));
			head.Elements.Add(b.Text("تاريخ الكشف · Statement date", "Statement date · تاريخ الكشف", sx + 3.5, y + 2, sw - 7, Need(8), B.S(8, true, Blue)));
			head.Elements.Add(b.Sys(ReportSystemField.CurrentDate, sx + 3.5, y + 2 + Need(8), sw - 7, Need(11), B.S(11, true, Ink)));
			head.Elements.Add(b.Text("كل الأعمار محسوبة حتى هذا التاريخ", "All ageing is as of this date", sx + 3.5, y + 2 + Need(8) + Need(11), sw - 7, Need(8), B.S(8, color: Body)));
			y += ph + 4;

			// balance cards across the page; the main amount is the navy one
			var cards = r.Money.Take(4).ToList();
			if (cards.Count > 0)
			{
				double gap = 3, cw = (W - gap * (cards.Count - 1)) / cards.Count, ch = Need(7.5) + Need(6) + Need(13) + 3;
				for (int i = 0; i < cards.Count; i++)
				{
					var m = cards[i]; double x = i * (cw + gap); bool main = m == r.MainMoney;
					head.Elements.Add(b.Box(x, y, cw, ch, main ? Navy : Rule, main ? Navy : White));
					head.Elements.Add(b.Text(m.TitleAr, m.TitleEn, x + 3, y + 1.5, cw - 6, Need(7.5) + Need(6), B.S(7.5, true, main ? SoftText : Muted, v: ReportVerticalAlign.Top), bilingual: true));
					head.Elements.Add(b.Sum(m.Key, ReportAggregate.Sum, x + 3, y + 1.5 + Need(7.5) + Need(6), cw - 6, Need(13), B.S(13, true, main ? White : Navy, number: m.Format)));
				}
				y += ch + 4;
			}

			// the ageing band, when the data carries an age bucket
			if (r.AgeBucket != null && r.MainMoney != null)
			{
				double ah = 26, top = Need(7.5) + Need(6);
				head.Elements.Add(b.Box(0, y, W, ah, Rule, null));
				head.Elements.Add(b.Text("أعمار الديون في تاريخ الكشف", "Ageing at statement date", 4, y + 1.5, W - 8, top, B.S(7.5, true, Muted, v: ReportVerticalAlign.Top), bilingual: true));
				head.Elements.Add(new ReportElement
				{
					Id = b.Id(), Kind = ReportElementKind.Chart, ChartKind = ReportChartKind.Stacked, FieldKey = r.MainMoney.Key, Aggregate = ReportAggregate.Sum,
					CategoryFieldKey = r.AgeBucket.Key, MaxCategories = 6, ShowValues = true,
					XMm = 4, YMm = y + 2 + top, WidthMm = W - 8, HeightMm = ah - 4 - top, Style = new ReportElementStyle { FontSizePt = 8, Color = Navy },
				});
				y += ah + 4;
			}
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 8.5);
			var lines = r.Lines(false, r.Party, r.Company, r.Branch, r.AgeBucket);
			if (r.DocDate != null && lines.Contains(r.DocDate)) { lines.Remove(r.DocDate); lines.Insert(0, r.DocDate); }
			detail.Elements.Add(Table(b, lines, W, 8.5, totals: true).Table);

			var foot = Band(ReportBandKind.ReportFooter); double half2 = (W - 5) / 2, bh = Need(8) + Need(8) * 3 + 4;
			foot.Elements.Add(b.Box(0, 4, half2, bh, Rule, null, ReportBorderStyle.Dashed));
			foot.Elements.Add(b.Text("للسداد · How to pay", "How to pay · للسداد", 3, 5.5, half2 - 6, Need(8), B.S(8, true, Blue)));
			foot.Elements.Add(b.Text("اكتب هنا اسم البنك ورقم الحساب (IBAN)، أو السداد نقدًا/شيك في خزينة الفرع.", "Write the bank and IBAN here, or pay in cash/cheque at the branch.", 3, 5.5 + Need(8), half2 - 6, Need(8) * 3, B.S(8, color: Body, v: ReportVerticalAlign.Top)));
			foot.Elements.Add(b.Box(half2 + 5, 4, half2, bh, Rule, null, ReportBorderStyle.Dashed));
			foot.Elements.Add(b.Text("ملاحظة · Note", "Note · ملاحظة", half2 + 8, 5.5, half2 - 6, Need(8), B.S(8, true, Blue)));
			foot.Elements.Add(b.Text("إذا كان لديكم أي اختلاف على هذا الكشف يرجى إبلاغنا خلال 15 يومًا من تاريخه، وإلا اعتُبر الرصيد صحيحًا.", "Please report any difference within 15 days; otherwise the balance is taken as agreed.", half2 + 8, 5.5 + Need(8), half2 - 6, Need(8) * 3, B.S(8, color: Body, v: ReportVerticalAlign.Top)));
			foot.HeightMm = 4 + bh + 2;
			return Layout(page, head, detail, foot, PageFoot(b, W, "كشف حساب", "Statement of account"));
		}

		// ---- 4. GROUPED LIST ---------------------------------------------------------------------------
		private static ReportVisualLayout BuildGrouped(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader);
			double y = Letterhead(b, head, r, W, title: r.Title);
			head.Elements.Add(b.Text("طُبع", "Printed", 0, y, 14, Need(7.5) + 1, B.S(7.5, false, Body, ReportTextAlign.Center, background: Soft2, border: Rule)));
			head.Elements.Add(b.Sys(ReportSystemField.CurrentDateTime, 15, y, 34, Need(7.5) + 1, B.S(7.5, color: Body, align: ReportTextAlign.Center, background: Soft2, border: Rule)));
			head.HeightMm = y + Need(7.5) + 4;

			var g = r.Group!;
			var (table, pos) = Table(b, r.Lines(false, g), W, 8, totals: false);
			var gh = Band(ReportBandKind.GroupHeader, Need(11) + 4, g.Key);
			gh.Elements.Add(b.Box(0, 1.5, W, Need(11) + 1, null, Soft));
			gh.Elements.Add(b.Box(0, 1.5, 1.2, Need(11) + 1, null, Blue));
			gh.Elements.Add(b.Field(g.Key, 4, 1.5, W * 0.55, Need(11) + 1, B.S(11, true, Navy)));
			if (r.MainMoney != null)
				gh.Elements.Add(b.Sum(r.MainMoney.Key, ReportAggregate.Sum, W * 0.62, 1.5, W * 0.38 - 4, Need(11) + 1, B.S(8, true, Body), share: true));

			var detail = Band(ReportBandKind.Detail, 8);
			detail.Elements.Add(table);

			// the subtotal row sits UNDER its columns: each sum takes its column's x and width
			var sums = pos.Where(p => r.Money.Any(m => m.Key == p.Key)).ToList();
			if (sums.Count == 0) return Layout(page, head, gh, detail, PageFoot(b, W, "تقرير تحليلي", "Analytical report"));

			double first = sums.Min(p => p.X), h = Need(9) + 1;
			string? Fmt(string key) => r.Money.First(m => m.Key == key).Format;
			var gf = Band(ReportBandKind.GroupFooter, h + 4, g.Key);
			gf.Elements.Add(b.Line(0, 0.5, W, Blue, 0.4));
			gf.Elements.Add(b.Text("إجمالي المجموعة", "Group total", 1, 1, Math.Max(20, first - 2), h, B.S(9, true, Navy)));
			foreach (var p in sums) gf.Elements.Add(b.Sum(p.Key, ReportAggregate.Sum, p.X, 1, p.W, h, B.S(9, true, Navy, ReportTextAlign.End, number: Fmt(p.Key))));

			var foot = Band(ReportBandKind.ReportFooter); double fh = Need(10.5) + 3;
			foot.Elements.Add(b.Box(0, 4, W, fh, null, Navy));
			foot.Elements.Add(b.Text("الإجمالي العام", "Grand total", 3, 4, Math.Max(20, first - 4), fh, B.S(10, true, White)));
			foreach (var p in sums) foot.Elements.Add(b.Sum(p.Key, ReportAggregate.Sum, p.X, 4, p.W, fh, B.S(10.5, true, White, ReportTextAlign.End, number: Fmt(p.Key))));
			foot.HeightMm = fh + 6;
			return Layout(page, head, gh, detail, gf, foot, PageFoot(b, W, "تقرير تحليلي", "Analytical report"));
		}

		// ---- 5. EXECUTIVE SUMMARY ----------------------------------------------------------------------
		private static ReportVisualLayout BuildSummary(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader);
			double y = Letterhead(b, head, r, W, title: r.Title);

			// KPI cards: the amounts (up to three) and the record count
			var cards = r.Money.Take(3).Select(m => (col: m, agg: ReportAggregate.Sum, icon: ReportIcon.Money)).ToList();
			cards.Add((r.DocNo ?? r.Visible[0], ReportAggregate.Count, ReportIcon.Invoice));
			double gap = 3, cw = (W - gap * (cards.Count - 1)) / cards.Count, ch = Need(7.5) + Need(15) + 5;
			for (int i = 0; i < cards.Count; i++)
			{
				var (col, agg, icon) = cards[i]; double x = i * (cw + gap);
				head.Elements.Add(b.Box(x, y, cw, ch, Rule, White));
				head.Elements.Add(b.Icon(icon, x + cw - 9, y + 2.5, 6, Blue));
				head.Elements.Add(b.Text(agg == ReportAggregate.Count ? "عدد السجلات" : col.TitleAr, agg == ReportAggregate.Count ? "Records" : col.TitleEn, x + 3, y + 2, cw - 13, Need(7.5), B.S(7.5, true, Muted)));
				head.Elements.Add(b.Sum(col.Key, agg, x + 3, y + 2 + Need(7.5), cw - 6, Need(15), B.S(15, true, Navy, number: agg == ReportAggregate.Count ? "0" : col.Format)));
			}
			y += ch + 4;

			// the trend over time (months), and the split by category beside it
			var measure = r.MainMoney;
			double panelH = 62, sideW = 64, mainW = W - sideW - 4;
			if (r.DocDate != null)
			{
				head.Elements.Add(b.Box(0, y, mainW, panelH, Rule, null));
				head.Elements.Add(b.Text("الحركة الشهرية", "By month", 4, y + 2, mainW - 8, Need(9.5), B.S(9.5, true, Navy)));
				head.Elements.Add(new ReportElement
				{
					Id = b.Id(), Kind = ReportElementKind.Chart, ChartKind = ReportChartKind.Column, FieldKey = (measure ?? r.Visible[0]).Key,
					Aggregate = measure != null ? ReportAggregate.Sum : ReportAggregate.Count, CategoryFieldKey = r.DocDate.Key, MaxCategories = 12, ShowValues = false,
					XMm = 4, YMm = y + 3 + Need(9.5), WidthMm = mainW - 8, HeightMm = panelH - 6 - Need(9.5), Style = new ReportElementStyle { FontSizePt = 7, Color = Navy, DateFormat = "yyyy-MM" },
				});
			}
			double sx = r.DocDate != null ? mainW + 4 : 0, sw = r.DocDate != null ? sideW : W;
			head.Elements.Add(b.Box(sx, y, sw, panelH, Rule, null));
			head.Elements.Add(b.Text("حسب " + r.Category!.TitleAr, "By " + r.Category.TitleEn, sx + 4, y + 2, sw - 8, Need(9.5), B.S(9.5, true, Navy)));
			head.Elements.Add(new ReportElement
			{
				Id = b.Id(), Kind = ReportElementKind.Chart, ChartKind = ReportChartKind.Bar, FieldKey = (measure ?? r.Visible[0]).Key,
				Aggregate = measure != null ? ReportAggregate.Sum : ReportAggregate.Count, CategoryFieldKey = r.Category.Key, MaxCategories = 6, ShowValues = true,
				XMm = sx + 3, YMm = y + 3 + Need(9.5), WidthMm = sw - 6, HeightMm = panelH - 6 - Need(9.5), Style = new ReportElementStyle { FontSizePt = 7, Color = Blue },
			});
			y += panelH + 5;
			head.Elements.Add(b.Text("التفاصيل", "Details", 0, y, W, Need(10.5), B.S(10.5, true, Navy))); y += Need(10.5) + 1;
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 8);
			detail.Elements.Add(Table(b, r.Lines(false, r.Company, r.Branch), W, 8, totals: true).Table);
			return Layout(page, head, detail, PageFoot(b, W, "ملخص الإدارة", "Executive summary"));
		}
	}
}
