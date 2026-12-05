namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// REPORT STUDIO — THE LAYOUT GALLERY (owner 2026-12-05, phase 1 of the AI-assisted studio).
	//
	// Opening a new report used to give one look for every dataset: a title, a date and a plain table
	// (ReportVisualLayout.StarterFor). The gallery offers DESIGNED looks instead — an invoice, a receipt, an
	// account statement, a grouped list with subtotals, a summary with KPI cards and a chart — each BUILT
	// from the chosen dataset's own fields, so one family serves every dataset rather than one hand-made
	// layout per report.
	//
	// WHAT IT IS NOT: a second layout format or a privileged path. Every family returns an ordinary
	// ReportVisualLayout that the Studio opens, the validator re-checks, and the author edits, versions and
	// forks like any other. Phase 2's AI "suggest a design" picks a family and its fields and calls THIS —
	// the model never writes a layout itself (a full layout at the local model's speed is minutes; a pick is
	// seconds), and it never sees a row: only field names and types.
	//
	// The fields are read from the definition's metadata by role (a document number, a date, the party, the
	// money columns, a groupable field). A family that needs a role the dataset lacks (grouped needs a
	// groupable field; the summary needs a category) says so through `FellBack` and builds the plain look,
	// never a half-built page. Colours are the brand palette: navy, blue, soft blue; no green, no amber.
	// ============================================================================================
	public static class ReportLayoutGallery
	{
		public const string Plain = "plain", Invoice = "invoice", Receipt = "receipt", Statement = "statement", Grouped = "grouped", Summary = "summary";

		public sealed record Family(string Key, string TitleAr, string TitleEn, string DescriptionAr, string DescriptionEn, string? NeedsAr, string? NeedsEn);

		/// The families in the order the gallery shows them. The plain look stays, last: some authors want the bare table.
		public static readonly IReadOnlyList<Family> Families = new[]
		{
			new Family(Invoice, "فاتورة / مستند", "Invoice / document", "ترويسة بالشعار، بيانات المستند في مربع، جدول الأصناف، والإجماليات مع التوقيع والختم.", "Letterhead with logo, the document's details in a box, the lines table, totals with signature and stamp.", null, null),
			new Family(Receipt, "إيصال حراري", "Thermal receipt", "ورق ٨٠ مم: الشعار، الرقم والتاريخ، الأصناف، والإجمالي بخط كبير.", "80 mm roll: logo, number and date, the lines, the total in large type.", null, null),
			new Family(Statement, "كشف حساب", "Account statement", "ترويسة، صاحب الحساب، الحركات بالتاريخ، وبطاقات الإجماليات في الآخر.", "Letterhead, the account holder, movements by date, total cards at the end.", null, null),
			new Family(Grouped, "قائمة مجمّعة بإجماليات", "Grouped list with subtotals", "الصفوف مقسّمة بمجموعات، لكل مجموعة إجمالي، وإجمالي عام في الآخر.", "Rows split into groups, a subtotal per group and a grand total at the end.", "يحتاج حقلًا يمكن التجميع به", "Needs a field to group by"),
			new Family(Summary, "ملخص برسم بياني", "Summary with chart", "بطاقات أرقام في الأعلى، رسم بياني، ثم التفاصيل.", "KPI cards on top, a chart, then the details.", "يحتاج حقلًا نصيًا للتصنيف", "Needs a text field to categorise by"),
			new Family(Plain, "بسيط", "Plain", "العنوان والتاريخ وجدول واحد، كما كان.", "Title, date and one table, as before.", null, null),
		};

		public static bool IsKnown(string? key) => key != null && Families.Any(f => f.Key == key);

		public sealed record Result(ReportVisualLayout Layout, bool FellBack);

		// ---- palette & type ------------------------------------------------------------------------
		private const string Navy = "#1F2D4D", Blue = "#3A5795", Soft = "#EDF1F8", Ink = "#071437", Muted = "#78829D", Rule = "#DBDFE9", White = "#FFFFFF";

		private static ReportPageSetup A4() => new() { PageSize = ReportPageSize.A4, MarginTopMm = 14, MarginBottomMm = 12, MarginLeftMm = 15, MarginRightMm = 15, ShowHeader = false, ShowFooter = false, ShowPageNumbers = false, RepeatHeaderRow = true };
		private static ReportPageSetup Roll() => new() { PageSize = ReportPageSize.Thermal80, MarginTopMm = 4, MarginBottomMm = 4, MarginLeftMm = 4, MarginRightMm = 4, ShowHeader = false, ShowFooter = false, ShowPageNumbers = false, RepeatHeaderRow = false };

		private static double Need(double pt) => HospitalDeskLayouts.Need(pt);

		private sealed class B
		{
			private int _n;
			public string Id() => "g" + (++_n);

			public static ReportElementStyle S(double pt, bool bold = false, string color = Ink, ReportTextAlign align = ReportTextAlign.Start,
				string? background = null, string? border = null, string? number = null, string? date = null) => new()
			{
				FontSizePt = pt, Bold = bold, Color = color, Align = align, VerticalAlign = ReportVerticalAlign.Middle,
				Background = background, BorderColor = border, BorderStyle = border == null ? ReportBorderStyle.None : ReportBorderStyle.Solid,
				BorderWidthMm = 0.3, PaddingMm = background != null ? 1.2 : 0.5, NumberFormat = number, DateFormat = date,
			};

			public ReportElement Text(string ar, string en, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.Text, Text = ar, TextEn = en, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Field(string key, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.Field, FieldKey = key, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Sys(ReportSystemField f, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.SystemField, SystemField = f, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Sum(string key, ReportAggregate agg, double x, double y, double w, double h, ReportElementStyle s)
				=> new() { Id = Id(), Kind = ReportElementKind.Summary, FieldKey = key, Aggregate = agg, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = s };
			public ReportElement Logo(double x, double y, double w, double h)
				=> new() { Id = Id(), Kind = ReportElementKind.Image, ImageRole = ReportImageRole.CompanyLogo, Fit = ReportImageFit.Contain, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = new ReportElementStyle() };
			public ReportElement Line(double x, double y, double w, string color = Rule, double width = 0.3)
				=> new() { Id = Id(), Kind = ReportElementKind.Line, XMm = x, YMm = y, WidthMm = w, HeightMm = 0, Style = new ReportElementStyle { BorderColor = color, BorderWidthMm = width } };
			public ReportElement Box(double x, double y, double w, double h, string? border, string? fill)
				=> new() { Id = Id(), Kind = ReportElementKind.Rectangle, XMm = x, YMm = y, WidthMm = w, HeightMm = h, Style = new ReportElementStyle { BorderColor = border, BorderStyle = border == null ? ReportBorderStyle.None : ReportBorderStyle.Solid, BorderWidthMm = 0.3, Background = fill } };
			public ReportElement Icon(ReportIcon icon, double x, double y, double size, string color)
				=> new() { Id = Id(), Kind = ReportElementKind.Icon, Icon = icon, XMm = x, YMm = y, WidthMm = size, HeightMm = size, Style = new ReportElementStyle { Color = color } };
		}

		/// AN AMOUNT TO ADD UP: money, or a number the dataset sums - but never a unit price, a rate or a quantity
		/// (an invoice's totals panel printed «السعر 11.00», the sum of two unit prices, which means nothing).
		private static bool IsAmount(ReportColumn c)
			=> (c.Type == ReportFieldType.Money || (c.IsNumeric && c.Aggregate == ReportAggregate.Sum))
			   && !new[] { "Price", "Rate", "Qty", "Quantity", "UnitCost", "Percent", "Pct" }.Any(p => c.Key.Contains(p, StringComparison.OrdinalIgnoreCase));

		// ---- reading the dataset by role -----------------------------------------------------------
		private sealed class Roles
		{
			public required List<ReportColumn> Visible { get; init; }
			public ReportColumn? DocNo, DocDate, Party, Company, MainMoney, Category, Group;
			public List<ReportColumn> Money = new();
			public List<ReportColumn> HeaderExtras = new();

			public static Roles Of(IReadOnlyList<ReportColumn> columns)
			{
				var all = columns.Where(c => !c.Internal).ToList();
				var visible = all.Where(c => c.VisibleByDefault).ToList();
				if (visible.Count == 0) visible = all;
				static bool K(ReportColumn c, params string[] parts) => parts.Any(p => c.Key.Contains(p, StringComparison.OrdinalIgnoreCase));
				bool Texty(ReportColumn c) => c.Type is ReportFieldType.String or ReportFieldType.EntityRef;

				var r = new Roles { Visible = visible };
				r.Company = all.FirstOrDefault(c => c.Key.Equals("CompanyName", StringComparison.OrdinalIgnoreCase));
				// THE DOCUMENT'S number, not a line's: the named keys first, then any "...No" that is not a line,
				// sequence, phone or account number (a line-number column «م» was taken for the invoice number).
				string[] docKeys = { "DocumentNo", "InvoiceNo", "ReceiptNo", "OrderNo", "ReturnNo", "VoucherNo", "EntryNo", "QuotationNo", "Number" };
				r.DocNo = docKeys.Select(k => visible.FirstOrDefault(c => c.Key.Equals(k, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(c => c != null)
					?? visible.FirstOrDefault(c => (c.Type is ReportFieldType.String or ReportFieldType.Integer) && (c.Key.EndsWith("No", StringComparison.OrdinalIgnoreCase) || c.Key.EndsWith("Number", StringComparison.OrdinalIgnoreCase))
						&& !K(c, "Line", "Seq", "Row", "Phone", "Mobile", "Tax", "Iban", "Account"));
				r.DocDate = visible.FirstOrDefault(c => c.Type is ReportFieldType.Date or ReportFieldType.DateTime);
				r.Party = visible.FirstOrDefault(c => Texty(c) && K(c, "Customer", "Supplier", "Vendor", "Party", "Patient", "Employee", "Client", "Account"))
					?? visible.FirstOrDefault(c => Texty(c) && K(c, "Name") && c != r.Company);
				r.Money = visible.Where(IsAmount).ToList();
				string[] preferred = { "GrandTotal", "NetTotal", "Total", "NetAmount", "Amount", "Balance" };
				r.MainMoney = preferred.Select(p => r.Money.FirstOrDefault(m => m.Key.Equals(p, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m != null) ?? r.Money.LastOrDefault();
				r.Group = visible.FirstOrDefault(c => c.Groupable && Texty(c) && c != r.DocNo) ?? all.FirstOrDefault(c => c.Groupable && Texty(c));
				r.Category = r.Group ?? visible.FirstOrDefault(c => Texty(c) && c != r.DocNo && c != r.Company);
				r.HeaderExtras = visible.Where(c => Texty(c) && c != r.DocNo && c != r.Party && c != r.Company && c != r.Group
					&& K(c, "Branch", "Warehouse", "Phone", "Address", "Reference", "Status", "Method", "Cashier", "Doctor", "Department")).Take(4).ToList();
				return r;
			}

			/// The line columns: what the table shows once the header has taken the document's own fields.
			public List<ReportColumn> Lines(bool documentHeader, ReportColumn? exclude = null)
			{
				var used = new HashSet<ReportColumn>();
				if (documentHeader) { foreach (var c in new[] { DocNo, DocDate, Party, Company }) if (c != null) used.Add(c); foreach (var c in HeaderExtras) used.Add(c); }
				if (exclude != null) used.Add(exclude);
				var lines = Visible.Where(c => !used.Contains(c)).ToList();
				return lines.Count > 0 ? lines : Visible.ToList();
			}
		}

		// ---- the table, scaled to the paper (the same arithmetic as StarterFor) -----------------------
		private static ReportElement Table(B b, IReadOnlyList<ReportColumn> cols, double width, double rowMm, bool totals, int maxCols = 9)
		{
			var use = cols.Take(maxCols).ToList();
			double declared = use.Sum(c => c.WidthMm > 0 ? c.WidthMm : 0);
			int unsized = use.Count(c => c.WidthMm <= 0);
			double each = unsized > 0 ? Math.Max(0, width - declared) / unsized : 0;
			if (unsized > 0 && each < 12) each = 12;
			double total = declared + unsized * each, scale = total > 0 ? width / total : 1;
			var t = new ReportElement { Id = b.Id(), Kind = ReportElementKind.Table, XMm = 0, YMm = 0, WidthMm = width, HeightMm = rowMm, Style = B.S(8.5) };
			foreach (var c in use)
				t.Columns.Add(new ReportTableColumn
				{
					FieldKey = c.Key, HeaderText = null, Format = c.Format,
					WidthMm = Math.Clamp((c.WidthMm > 0 ? c.WidthMm : each) * scale, 5, width),
					Align = c.EffectiveAlign == ReportAlign.End ? ReportTextAlign.End : c.EffectiveAlign == ReportAlign.Center ? ReportTextAlign.Center : ReportTextAlign.Start,
					Total = totals && IsAmount(c) ? ReportAggregate.Sum : ReportAggregate.None,
				});
			return t;
		}

		private static ReportBand Band(ReportBandKind kind, double h, string? group = null) => new() { Kind = kind, HeightMm = h, GroupFieldKey = group };

		private static ReportVisualLayout Layout(ReportPageSetup page, params ReportBand[] bands)
		{
			var l = new ReportVisualLayout { Page = page, GridMm = 1, SnapToGrid = false };
			l.Bands.AddRange(bands.Where(x => x.Elements.Count > 0 || x.Kind == ReportBandKind.Detail));
			return l;
		}

		/// The letterhead every A4 family opens with: the logo at the start edge (the company name beside it when the
		/// dataset carries one), the report's own name at the end edge, the print date under it, a navy rule.
		/// The NAME is the ReportName system field, never frozen text, so renaming the report renames the heading.
		private static double Letterhead(B b, ReportBand band, Roles r, double W, double y = 0)
		{
			band.Elements.Add(b.Logo(0, y, 30, 18));
			if (r.Company != null) band.Elements.Add(b.Field(r.Company.Key, 32, y + 4, W * 0.4, Need(10), B.S(10, true, Navy)));
			band.Elements.Add(b.Sys(ReportSystemField.ReportName, W * 0.45, y + 1, W * 0.55, Need(17), B.S(17, true, Navy, ReportTextAlign.End)));
			band.Elements.Add(b.Sys(ReportSystemField.CurrentDateTime, W * 0.45, y + 1 + Need(17), W * 0.55, Need(8), B.S(8, color: Muted, align: ReportTextAlign.End)));
			y += 21;
			band.Elements.Add(b.Line(0, y, W, Navy, 0.6));
			return y + 3;
		}

		private static ReportBand Footer(B b, double W)
		{
			var f = Band(ReportBandKind.PageFooter, 9);
			f.Elements.Add(b.Line(0, 1.5, W));
			f.Elements.Add(b.Sys(ReportSystemField.ReportName, 0, 3, W * 0.6, Need(7.5), B.S(7.5, color: Muted)));
			f.Elements.Add(b.Sys(ReportSystemField.PageXOfY, W * 0.6, 3, W * 0.4, Need(7.5), B.S(7.5, color: Muted, align: ReportTextAlign.End)));
			return f;
		}

		/// Label above value, the way a document's details read; two columns inside a soft box.
		private static double DetailsBox(B b, ReportBand band, IEnumerable<ReportColumn> fields, double W, double y)
		{
			var list = fields.Where(c => c != null).Distinct().Take(8).ToList();
			if (list.Count == 0) return y;
			int rows = (list.Count + 1) / 2; double cell = Need(7.5) + Need(10) + 1, half = (W - 8) / 2;
			band.Elements.Add(b.Box(0, y, W, rows * cell + 4, Rule, Soft));
			for (int i = 0; i < list.Count; i++)
			{
				double x = 4 + (i % 2) * half, yy = y + 2 + (i / 2) * cell; var c = list[i];
				band.Elements.Add(b.Text(c.TitleAr, c.TitleEn, x, yy, half - 2, Need(7.5), B.S(7.5, color: Muted)));
				band.Elements.Add(b.Field(c.Key, x, yy + Need(7.5), half - 2, Need(10), B.S(10, true, Ink, date: c.Type is ReportFieldType.Date ? "yyyy-MM-dd" : c.Type is ReportFieldType.DateTime ? "yyyy-MM-dd HH:mm" : null)));
			}
			return y + rows * cell + 4 + 4;
		}

		// ---- the families --------------------------------------------------------------------------
		public static Result Build(string? family, string title, IReadOnlyList<ReportColumn> columns, ReportPageSetup? page = null)
		{
			var r = Roles.Of(columns);
			switch (family)
			{
				case Invoice: return new(BuildInvoice(r), false);
				case Receipt: return new(BuildReceipt(r), false);
				case Statement: return new(BuildStatement(r), false);
				case Grouped: return r.Group == null ? new(ReportVisualLayout.StarterFor(title, columns, page), true) : new(BuildGrouped(r), false);
				case Summary: return r.Category == null ? new(ReportVisualLayout.StarterFor(title, columns, page), true) : new(BuildSummary(r), false);
				default: return new(ReportVisualLayout.StarterFor(title, columns, page), false);
			}
		}

		private static ReportVisualLayout BuildInvoice(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader, 0);
			double y = Letterhead(b, head, r, W);
			var details = new List<ReportColumn?> { r.DocNo, r.DocDate, r.Party }.Concat(r.HeaderExtras).Where(c => c != null).Cast<ReportColumn>();
			y = DetailsBox(b, head, details, W, y);
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 9);
			detail.Elements.Add(Table(b, r.Lines(true), W, 9, totals: false));

			// totals panel at the END edge; signature and stamp at the START edge
			var foot = Band(ReportBandKind.ReportFooter, 0);
			double fy = 4, panelW = Math.Min(80, W * 0.45), px = W - panelW, rowH = Need(10) + 1;
			var money = r.Money.Where(m => m != r.MainMoney).Take(2).ToList();
			foreach (var m in money)
			{
				foot.Elements.Add(b.Text(m.TitleAr, m.TitleEn, px, fy, panelW * 0.5, rowH, B.S(9, color: Muted)));
				foot.Elements.Add(b.Sum(m.Key, ReportAggregate.Sum, px + panelW * 0.5, fy, panelW * 0.5, rowH, B.S(10, true, Ink, ReportTextAlign.End, number: m.Format)));
				fy += rowH; foot.Elements.Add(b.Line(px, fy, panelW)); fy += 1;
			}
			if (r.MainMoney != null)
			{
				double h = Need(13) + 2;
				foot.Elements.Add(b.Box(px, fy + 1, panelW, h, null, Navy));
				foot.Elements.Add(b.Text("الإجمالي", "Total", px + 2, fy + 1, panelW * 0.45, h, B.S(10, true, White)));
				foot.Elements.Add(b.Sum(r.MainMoney.Key, ReportAggregate.Sum, px + panelW * 0.45, fy + 1, panelW * 0.55 - 2, h, B.S(13, true, White, ReportTextAlign.End, number: r.MainMoney.Format)));
				fy += h + 2;
			}
			double sw = Math.Min(70, W - panelW - 10);
			foot.Elements.Add(b.Text("التوقيع", "Signature", 0, 6, sw, Need(8.5), B.S(8.5, color: Muted)));
			foot.Elements.Add(b.Line(0, 6 + Need(8.5) + 10, sw, Muted));
			foot.Elements.Add(b.Text("الختم", "Stamp", 0, 6 + Need(8.5) + 13, sw, Need(8.5), B.S(8.5, color: Muted)));
			foot.HeightMm = Math.Max(fy, 6 + Need(8.5) * 2 + 15) + 2;
			return Layout(page, head, detail, foot, Footer(b, W));
		}

		private static ReportVisualLayout BuildReceipt(Roles r)
		{
			var b = new B(); var page = Roll(); const double W = 72;
			var head = Band(ReportBandKind.ReportHeader, 0); double y = 0;
			head.Elements.Add(b.Logo((W - 24) / 2, y, 24, 14)); y += 15;
			if (r.Company != null) { head.Elements.Add(b.Field(r.Company.Key, 0, y, W, Need(11), B.S(11, true, Navy, ReportTextAlign.Center))); y += Need(11); }
			head.Elements.Add(b.Sys(ReportSystemField.ReportName, 0, y, W, Need(13), B.S(13, true, Blue, ReportTextAlign.Center))); y += Need(13);
			head.Elements.Add(b.Sys(ReportSystemField.CurrentDateTime, 0, y, W, Need(8), B.S(8, color: Muted, align: ReportTextAlign.Center))); y += Need(8) + 1;
			head.Elements.Add(b.Line(0, y, W)); y += 2;
			foreach (var c in new[] { r.DocNo, r.Party }.Where(c => c != null).Cast<ReportColumn>())
			{
				head.Elements.Add(b.Text(c.TitleAr, c.TitleEn, 0, y, 24, Need(9.5), B.S(8, color: Muted)));
				head.Elements.Add(b.Field(c.Key, 24, y, W - 24, Need(9.5), B.S(9.5, true))); y += Need(9.5);
			}
			if (r.MainMoney != null)
			{
				// THE AMOUNT LARGE, framed, under who and what: a Summary in the report header sums every row. It is here and
				// not in a report footer because the renderer pins a footer to the foot of the page - on a 297 mm roll, the
				// far end of the paper.
				y += 2; double fh = Need(9) + Need(22) + 2;
				head.Elements.Add(b.Box(4, y, W - 8, fh, Navy, null));
				head.Elements.Add(b.Text("الإجمالي", "Total", 4, y + 1, W - 8, Need(9), B.S(9, color: Muted, align: ReportTextAlign.Center)));
				head.Elements.Add(b.Sum(r.MainMoney.Key, ReportAggregate.Sum, 4, y + 1 + Need(9), W - 8, Need(22), B.S(22, true, Navy, ReportTextAlign.Center, number: r.MainMoney.Format)));
				y += fh + 2;
			}
			y += 1; head.Elements.Add(b.Line(0, y, W)); head.HeightMm = y + 2;

			// a roll is narrow: the line's name and its amount, no more than three columns
			var lines = r.Lines(true);
			var texts = lines.Where(c => !c.IsNumeric && c.Type is not (ReportFieldType.Date or ReportFieldType.DateTime)).ToList();
			var cols = texts.Where(c => c.Key.Contains("Description", StringComparison.OrdinalIgnoreCase) || c.Key.Contains("Name", StringComparison.OrdinalIgnoreCase)).Concat(texts).Take(1)
				.Concat(lines.Where(c => c.IsNumeric && c != r.MainMoney && (c.Key.Contains("Qty", StringComparison.OrdinalIgnoreCase) || c.Key.Contains("Quantity", StringComparison.OrdinalIgnoreCase))).Take(1))
				.Concat(r.MainMoney != null && lines.Contains(r.MainMoney) ? new[] { r.MainMoney } : lines.Where(c => c.IsNumeric).Skip(1).Take(1)).ToList();
			if (cols.Count == 0) cols = lines.Take(3).ToList();
			var detail = Band(ReportBandKind.Detail, 7);
			detail.Elements.Add(Table(b, cols, W, 7, totals: false, maxCols: 3));

			return Layout(page, head, detail);
		}

		private static ReportVisualLayout BuildStatement(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader, 0);
			double y = Letterhead(b, head, r, W);
			if (r.Party != null)
			{
				head.Elements.Add(b.Box(0, y, W, Need(13) + Need(7.5) + 3, null, Soft));
				head.Elements.Add(b.Text(r.Party.TitleAr, r.Party.TitleEn, 4, y + 1, W - 8, Need(7.5), B.S(7.5, color: Muted)));
				head.Elements.Add(b.Field(r.Party.Key, 4, y + 1 + Need(7.5), W - 8, Need(13), B.S(13, true, Navy)));
				y += Need(13) + Need(7.5) + 3 + 4;
			}
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 8.5);
			var lines = r.Lines(false, r.Party);
			if (r.DocDate != null && lines.Contains(r.DocDate)) { lines.Remove(r.DocDate); lines.Insert(0, r.DocDate); }
			detail.Elements.Add(Table(b, lines, W, 8.5, totals: true));

			// total cards, one per money column (at most three), across the page
			var foot = Band(ReportBandKind.ReportFooter, 0);
			var cards = r.Money.Take(3).ToList();
			if (cards.Count > 0)
			{
				double gap = 4, cw = (W - gap * (cards.Count - 1)) / cards.Count, ch = Need(8) + Need(14) + 4;
				for (int i = 0; i < cards.Count; i++)
				{
					var m = cards[i]; double x = i * (cw + gap); bool main = m == r.MainMoney;
					foot.Elements.Add(b.Box(x, 5, cw, ch, main ? null : Rule, main ? Navy : Soft));
					foot.Elements.Add(b.Text(m.TitleAr, m.TitleEn, x + 3, 6, cw - 6, Need(8), B.S(8, color: main ? White : Muted)));
					foot.Elements.Add(b.Sum(m.Key, ReportAggregate.Sum, x + 3, 6 + Need(8), cw - 6, Need(14), B.S(14, true, main ? White : Navy, number: m.Format)));
				}
				foot.HeightMm = 5 + ch + 3;
			}
			return Layout(page, head, detail, foot, Footer(b, W));
		}

		private static ReportVisualLayout BuildGrouped(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader, 0);
			head.HeightMm = Letterhead(b, head, r, W);

			var g = r.Group!;
			var gh = Band(ReportBandKind.GroupHeader, Need(11) + 3, g.Key);
			gh.Elements.Add(b.Box(0, 1, W, Need(11) + 1, null, Soft));
			gh.Elements.Add(b.Box(0, 1, 1.2, Need(11) + 1, null, Blue));
			gh.Elements.Add(b.Field(g.Key, 4, 1, W * 0.6, Need(11) + 1, B.S(11, true, Navy)));
			var countOn = r.Lines(false, g).FirstOrDefault();
			if (countOn != null)
			{
				gh.Elements.Add(b.Sum(countOn.Key, ReportAggregate.Count, W * 0.6, 1, W * 0.4 - 18, Need(11) + 1, B.S(9, true, Blue, ReportTextAlign.End, number: "0")));
				gh.Elements.Add(b.Text("صف", "rows", W - 17, 1, 15, Need(11) + 1, B.S(8, color: Muted, align: ReportTextAlign.End)));
			}

			var detail = Band(ReportBandKind.Detail, 8);
			detail.Elements.Add(Table(b, r.Lines(false, g), W, 8, totals: false));

			var gf = Band(ReportBandKind.GroupFooter, 0, g.Key);
			var money = r.Money.Take(3).ToList();
			double cell = money.Count > 0 ? Math.Min(55, (W * 0.7) / money.Count) : 0, fy = 1;
			if (money.Count > 0)
			{
				gf.Elements.Add(b.Text("إجمالي المجموعة", "Group total", 0, fy, W - cell * money.Count, Need(9.5), B.S(9, true, Muted)));
				for (int i = 0; i < money.Count; i++)
					gf.Elements.Add(b.Sum(money[i].Key, ReportAggregate.Sum, W - cell * (money.Count - i), fy, cell, Need(9.5), B.S(9.5, true, Navy, ReportTextAlign.End, number: money[i].Format)));
				fy += Need(9.5); gf.Elements.Add(b.Line(0, fy, W, Blue, 0.4)); gf.HeightMm = fy + 3;
			}

			var foot = Band(ReportBandKind.ReportFooter, 0);
			if (money.Count > 0)
			{
				double h = Need(11) + 2;
				foot.Elements.Add(b.Box(0, 3, W, h, null, Navy));
				foot.Elements.Add(b.Text("الإجمالي العام", "Grand total", 3, 3, W - cell * money.Count - 3, h, B.S(10, true, White)));
				for (int i = 0; i < money.Count; i++)
					foot.Elements.Add(b.Sum(money[i].Key, ReportAggregate.Sum, W - cell * (money.Count - i), 3, cell - 1, h, B.S(11, true, White, ReportTextAlign.End, number: money[i].Format)));
				foot.HeightMm = h + 6;
			}
			return Layout(page, head, gh, detail, gf, foot, Footer(b, W));
		}

		private static ReportVisualLayout BuildSummary(Roles r)
		{
			var b = new B(); var page = A4(); double W = ReportPaper.ContentWidthMm(page);
			var head = Band(ReportBandKind.ReportHeader, 0);
			double y = Letterhead(b, head, r, W);

			// KPI cards: the money columns (up to three), else the row count
			var cardsFrom = r.Money.Take(3).Select(m => (col: m, agg: ReportAggregate.Sum, icon: ReportIcon.Money)).ToList();
			if (cardsFrom.Count == 0) cardsFrom.Add((r.Visible[0], ReportAggregate.Count, ReportIcon.Invoice));
			double gap = 4, cw = (W - gap * (cardsFrom.Count - 1)) / cardsFrom.Count, ch = Need(8) + Need(16) + 5;
			for (int i = 0; i < cardsFrom.Count; i++)
			{
				var (col, agg, icon) = cardsFrom[i]; double x = i * (cw + gap);
				head.Elements.Add(b.Box(x, y, cw, ch, Rule, Soft));
				head.Elements.Add(b.Icon(icon, x + cw - 11, y + 3, 8, Blue));
				head.Elements.Add(b.Text(agg == ReportAggregate.Count ? "عدد الصفوف" : col.TitleAr, agg == ReportAggregate.Count ? "Rows" : col.TitleEn, x + 3, y + 2, cw - 16, Need(8), B.S(8, color: Muted)));
				head.Elements.Add(b.Sum(col.Key, agg, x + 3, y + 2 + Need(8), cw - 16, Need(16), B.S(16, true, Navy, number: agg == ReportAggregate.Count ? "0" : col.Format)));
			}
			y += ch + 5;

			// the chart: the main measure by the category (a bar chart survives long Arabic labels)
			var measure = r.MainMoney;
			head.Elements.Add(new ReportElement
			{
				Id = b.Id(), Kind = ReportElementKind.Chart, ChartKind = ReportChartKind.Bar,
				FieldKey = (measure ?? r.Visible[0]).Key, Aggregate = measure != null ? ReportAggregate.Sum : ReportAggregate.Count,
				CategoryFieldKey = r.Category!.Key, MaxCategories = 10, ShowValues = true,
				XMm = 0, YMm = y, WidthMm = W, HeightMm = 75, Style = new ReportElementStyle { FontSizePt = 8, Color = Blue },
			});
			y += 75 + 4;
			head.Elements.Add(b.Text("التفاصيل", "Details", 0, y, W, Need(11), B.S(11, true, Navy))); y += Need(11);
			head.Elements.Add(b.Line(0, y, W, Navy, 0.4)); y += 2;
			head.HeightMm = y;

			var detail = Band(ReportBandKind.Detail, 8);
			detail.Elements.Add(Table(b, r.Lines(false), W, 8, totals: true));
			return Layout(page, head, detail, Footer(b, W));
		}
	}
}
