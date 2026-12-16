using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Platform.Ai.Pages
{
	// =================================================================================================
	// MOVE STOCK FROM ONE WAREHOUSE TO ANOTHER — the one instruction a store gives all day.
	//
	// WHY THIS ACT AND NOT THE OTHERS. A write-off destroys value and needs a reason somebody signs
	// their name to; a stock count is a sheet of counted quantities, not a sentence; opening stock is
	// a migration. A transfer is different in kind: both ends are known, nothing is created or
	// destroyed, and the whole instruction genuinely fits in one line — "move 20 of X from A to B" is
	// how the job is actually described out loud, and typing it into a four-field form with a line
	// grid is the part people put off.
	//
	// IT GOES THROUGH THE SCREEN'S OWN WRITER AND THE SCREEN'S OWN RULE. StockService.TransferAsync
	// is the sole stock writer and handles FEFO, the period guard, costing and the inter-branch GL.
	// None of that is re-implemented here.
	//
	// *** THE APPROVAL LIMIT IS NOT OPTIONAL. *** CreateTransfer estimates the value and, above the
	// company's threshold, SUBMITS FOR APPROVAL instead of posting. An assistant that called
	// TransferAsync directly would be a way to move fifty thousand dinars of stock without the
	// signature the form requires — the control would still exist and simply have a door beside it.
	// So the act asks the same question in the same order, routes to the same queue, and SAYS SO IN
	// THE PLAN: the person confirming sees "this goes for approval", not "done".
	//
	// THE AUTHORITY IS "doc", the same InvPerm the form's POST carries — never "read". Somebody who
	// may look at the store may not move it.
	// =================================================================================================
	public sealed class InventoryTransferAction : IPageAction, IPageMoneyAct
	{
		private readonly IServiceProvider _sp;

		public InventoryTransferAction(IServiceProvider sp) => _sp = sp ?? throw new ArgumentNullException(nameof(sp));

		public string Page => InventoryPage.PageKey;
		public string Module => EntityRegistry.ScopeInventory;
		/// The same authority CreateTransfer carries. See the file header.
		public string Action => InventoryPageActions.Doc;
		public string Key => "inventory.transfer";

		/// <summary>The SUBJECT of a transfer is the stock, not a person. The quantity and the two
		/// warehouses are already read off the sentence by shape — a number is a number and the two
		/// stores are named by «من» and «إلى» — and only the item has to be told from everything
		/// else in the sentence by meaning.</summary>
		public IReadOnlyList<PageField> Reads => PageSubject.ItemOnly;

		/// <summary>Stock moved between warehouses. The correction is the opposite movement, posted - the balance is restored and both movements stay on the record.</summary>
		public PageUndo Undo => PageUndo.Correctable;
		public AskText Title => AskText.Of("تحويل بين المخازن", "Transfer between warehouses");
		public AskText Example => AskText.Of(
			"حوّل 20 من البن من المخزن الرئيسي إلى مخزن الفرع",
			"Move 20 coffee from the main store to the branch store");

		/// The same job done by hand. Read by the procedure layer, which supplies the screen
		/// and the permission from the declarations rather than repeating them here.
		/// <remarks>
		/// The opening step's path is read from the menu — see PurchasingActions. This one named
		/// «التحويلات المخزنية» / "Stock transfers", a third name for the screen that appears
		/// nowhere in the product: the sidebar calls it «التحويلات بين المخازن» / "Transfers".
		/// </remarks>
		private static readonly Screen Transfers = Screen.At("Inventory", "StockTransfers");

		public IReadOnlyList<AskText> Steps => new[]
		{
			AskText.Of($"افتح {Transfers.Where.Ar} ثم «تحويل جديد».", $"Open {Transfers.Where.En}, then “New transfer”."),
			AskText.Of("اختر المخزن المُرسِل والمخزن المستقبِل — لا بد أن يكونا مختلفين.", "Choose the sending and receiving warehouses — they must be different."),
			AskText.Of("أضف سطرًا لكل صنف بالكمية المطلوبة؛ المتاح في المخزن المُرسِل هو الحد.", "Add a line per item with its quantity; what is on hand at the source is the limit."),
			AskText.Of("احفظ. إن تجاوزت القيمة حدّ الاعتماد فلن تُرحَّل الآن، بل تذهب لطابور الاعتماد.", "Save. Above the approval limit it does not post now — it goes to the approval queue."),
		};
		public IReadOnlyCollection<string> Keywords => new[]
		{
			"حول", "حوّل", "تحويل", "انقل", "نقل", "ارسل", "ابعت", "اصرف الى", "سلم",
			"transfer", "move", "send", "ship", "relocate",
		};

		private static bool IsAr => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);
		private static string M(decimal v) => v.ToString("#,##0.00", CultureInfo.InvariantCulture);

		// ---- the plan ------------------------------------------------------------------------------

		/// <summary>Without a reading — exactly what this act did before the reader existed.</summary>
		public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			=> PlanAsync(question, PageReading.Nothing, scope, ct);

		public async Task<PagePlan> PlanAsync(string question, PageReading reading, AskScope scope,
			CancellationToken ct = default)
		{
			var board = await InventoryPage.Svc(_sp).BoardAsync(scope.CompanyId, DateTime.UtcNow, ct);
			var text = question ?? "";

			// ---- the two warehouses --------------------------------------------------------------
			var (from, to, whProblem) = Warehouses(text, board);
			if (whProblem != null)
				return Blocked(AskText.Of("المخزن", "Warehouse"), whProblem, Offer(board));

			// ---- the item --------------------------------------------------------------------------
			// Searched among what the SOURCE warehouse actually holds. An item that is not in the
			// warehouse the goods are leaving cannot be the item meant, and offering it only to
			// refuse the quantity afterwards wastes the person's turn.
			var inSource = board.Rows.Where(r => r.WarehouseId == from!.Id && r.OnHand > 0).ToList();
			var pressed = System.Text.RegularExpressions.Regex.Match(text, @"#(\d{1,9})");
			List<InvStockRow> hits;
			reading ??= PageReading.Nothing;
			string typed = Subject(text, board);

			if (pressed.Success && int.TryParse(pressed.Groups[1].Value, out var pressedId))
				hits = inSource.Where(r => r.ItemId == pressedId).ToList();
			else if (typed.Length < 2)
				return Blocked(AskText.Of("الصنف", "Item"),
					AskText.Of("أيّ صنف؟ اذكر اسمه أو كوده في الجملة.", "Which item? Name it, or give its code, in the sentence."),
					ItemChoices(inSource, text), FromField(from!), ToField(to!));
			else
				hits = Match(typed, inSource);
				// Consulted only where the words alone found none or several — PageSubject.Narrow.
				hits = PageSubject.Narrow(hits, reading.Said(PageSubject.ItemKey),
					s => Subject(s, board), s => Match(s, inSource));

			if (hits.Count == 0)
			{
				// THE USEFUL REFUSAL: the item exists, it is simply not in the warehouse the goods
				// would be leaving. "No such item" would send somebody looking for a typo.
				var elsewhere = Match(typed, board.Rows.Where(r => r.OnHand > 0).ToList());
				if (elsewhere.Count > 0)
				{
					var where = string.Join("، ", elsewhere.Select(InventoryPage.WhLabel).Distinct().Take(3));
					return Blocked(AskText.Of("الصنف", "Item"), AskText.Of(
						$"{InventoryPage.ItemLabel(elsewhere[0])} ليس في {from!.Name} — المتاح منه في: {where}.",
						$"{elsewhere[0].NameEn} is not in {from!.NameEn} — it is in: {string.Join(", ", elsewhere.Select(r => r.WarehouseEn).Distinct().Take(3))}."),
						null, FromField(from!), ToField(to!));
				}
				return Blocked(AskText.Of("الصنف", "Item"), AskText.Of(
					$"لا صنف متاح في {from!.Name} يطابق «{typed}».",
					$"Nothing available in {from!.NameEn} matches “{typed}”."),
					ItemChoices(inSource, text), FromField(from!), ToField(to!));
			}
			if (hits.Count > 1)
				return Blocked(AskText.Of("الصنف", "Item"), AskText.Of(
					$"أكثر من صنف يطابق «{typed}». اختر الصنف:", $"More than one item matches “{typed}”. Choose which:"),
					ItemChoices(hits, text), FromField(from!), ToField(to!));

			var row = hits[0];

			// ---- the quantity ----------------------------------------------------------------------
			var qty = Quantity(text, row);
			if (qty == null)
				return Blocked(AskText.Of("الكمية", "Quantity"), AskText.Of(
					$"كم تريد تحويله من {InventoryPage.ItemLabel(row)}؟ المتاح {Q(row.OnHand)}.",
					$"How much of {row.NameEn} do you want to move? {Q(row.OnHand)} available."),
					null, FromField(from!), ToField(to!), ItemField(row));

			if (qty <= 0)
				return Blocked(AskText.Of("الكمية", "Quantity"),
					AskText.Of("الكمية يجب أن تكون أكبر من صفر.", "The quantity must be greater than zero."),
					null, FromField(from!), ToField(to!), ItemField(row));

			if (qty > row.OnHand)
				return Blocked(AskText.Of("الكمية", "Quantity"), AskText.Of(
					$"المتاح من {InventoryPage.ItemLabel(row)} في {from!.Name} هو {Q(row.OnHand)} فقط.",
					$"Only {Q(row.OnHand)} of {row.NameEn} is available in {from!.NameEn}."),
					null, FromField(from!), ToField(to!), ItemField(row));

			// ---- can this item move AT ALL? ----------------------------------------------------------
			// Asked here rather than discovered by the writer after the person pressed confirm. The
			// first real transfer this act ever planned said "ready" and then came back with
			// "stock not linked to any batch" — true, knowable beforehand, and far too late.
			var unbatched = await InventoryPage.Svc(_sp).UnbatchedAsync(scope.CompanyId, row.ItemId, from!.Id, ct);
			if (unbatched > 0)
				return Blocked(AskText.Of("الصنف", "Item"), AskText.Of(
					$"{InventoryPage.ItemLabel(row)} يُتابَع بالصلاحية، ومنه {Q(unbatched)} في {from!.Name} غير مسجَّل على أي تشغيلة — لا يمكن صرفه قبل إدخال التشغيلات.",
					$"{row.NameEn} is tracked by expiry, and {Q(unbatched)} of it in {from!.NameEn} is not recorded against any batch — it cannot be issued until the batches are entered."),
					null, FromField(from!), ToField(to!), ItemField(row));

			// ---- what it is worth, and therefore where it goes ---------------------------------------
			var stock = _sp.GetRequiredService<IStockService>();
			var (_, _, avg) = await stock.GetBalanceAsync(scope.CompanyId, row.ItemId, from!.Id);
			decimal value = qty.Value * avg;
			bool needsApproval = await _sp.GetRequiredService<IInventoryApprovalService>().RequiresApprovalAsync(value);

			var fields = new List<PagePlanField>
			{
				ItemField(row),
				FromField(from!),
				ToField(to!),
				new("qty", AskText.Of("الكمية", "Quantity"), Q(qty.Value),
					Detail: IsAr ? $"المتاح {Q(row.OnHand)}" : $"{Q(row.OnHand)} available"),
				new("value", AskText.Of("القيمة بالتكلفة", "Value at cost"), M(value),
					Detail: IsAr ? $"متوسط التكلفة {M(avg)}" : $"average cost {M(avg)}"),
			};

			// A WARNING, NOT A PROBLEM. Going for approval is a legitimate outcome of a legitimate
			// instruction — it must be READ before confirming, and it must not be a veto, because
			// refusing here would leave the person unable to start a transfer they are entitled to
			// start. (The Warning tier exists for exactly this; see PagePlanField.)
			if (needsApproval)
				fields.Add(new PagePlanField("approval", AskText.Of("الاعتماد", "Approval"), null,
					Warning: AskText.Of(
						$"القيمة تتجاوز حدّ الاعتماد ({M(board.ApprovalThreshold)}), فلن يُرحَّل التحويل الآن — سيُرسَل للاعتماد ويُنفَّذ بعد الموافقة.",
						$"The value is over the approval limit ({M(board.ApprovalThreshold)}), so this will NOT post now — it goes for approval and runs once approved.")));

			return new PagePlan
			{
				Page = Page,
				ActionKey = Key,
				ActionTitle = Title,
				Summary = needsApproval
					? AskText.Of(
						$"سيُرسَل للاعتماد تحويل {Q(qty.Value)} من {InventoryPage.ItemLabel(row)} من {from!.Name} إلى {to!.Name} بقيمة {M(value)}.",
						$"A transfer of {Q(qty.Value)} {row.NameEn} from {from!.NameEn} to {to!.NameEn}, worth {M(value)}, will be sent for approval.")
					: AskText.Of(
						$"سيُرحَّل تحويل {Q(qty.Value)} من {InventoryPage.ItemLabel(row)} من {from!.Name} إلى {to!.Name} بقيمة {M(value)}.",
						$"{Q(qty.Value)} {row.NameEn} will be moved from {from!.NameEn} to {to!.NameEn}, worth {M(value)}."),
				Fields = fields,
				Parameters = new Dictionary<string, string?>
				{
					["itemId"] = row.ItemId.ToString(CultureInfo.InvariantCulture),
					["from"] = from!.Id.ToString(CultureInfo.InvariantCulture),
					["to"] = to!.Id.ToString(CultureInfo.InvariantCulture),
					["qty"] = qty.Value.ToString(CultureInfo.InvariantCulture),
					// THE NAMES ARE RESOLVED TO THE READER'S LANGUAGE HERE, not left as the Arabic
					// column. The first posted transfer reported "Moved 2 Sterile gauze from
					// المخزن الرئيسي to فرع 2" on an English screen — the right warehouses, named in
					// a language the reader had not asked for, which is the exact shape of the
					// bilingual bug DisplayName exists to stop.
					["label"] = InventoryPage.ItemLabel(row),
					["fromName"] = IsAr ? from!.Name : from!.NameEn,
					["toName"] = IsAr ? to!.Name : to!.NameEn,
				},
			};
		}

		// ---- the run -------------------------------------------------------------------------------

		public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> RunAsync(plan, scope, forceApproval: false);

		// ---- AI-4: the money it moves, and the approval it files into ----------------------------------

		/// The transfer's worth at the CURRENT average cost of the source warehouse — the same figure the act
		/// compares with the inventory approval limit — in the functional currency stock is valued in.
		public async Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("itemId"), out var itemId)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("from"), out var fromId)
				|| !decimal.TryParse(plan.Parameters.GetValueOrDefault("qty"), NumberStyles.Any, CultureInfo.InvariantCulture, out var qty))
				return null;
			var (_, _, avg) = await _sp.GetRequiredService<IStockService>().GetBalanceAsync(scope.CompanyId, itemId, fromId);
			return new MoneyAmount(qty * avg);
		}

		/// Above the assistant's limit the transfer is SUBMITTED to inventory approval — the workflow this act
		/// already uses above the inventory threshold.
		public bool Files => true;

		public Task<PageDone> FileAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			=> RunAsync(plan, scope, forceApproval: true);

		private async Task<PageDone> RunAsync(PagePlan plan, AskScope scope, bool forceApproval)
		{
			if (!int.TryParse(plan.Parameters.GetValueOrDefault("itemId"), out var itemId)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("from"), out var fromId)
				|| !int.TryParse(plan.Parameters.GetValueOrDefault("to"), out var toId)
				|| !decimal.TryParse(plan.Parameters.GetValueOrDefault("qty"), NumberStyles.Any, CultureInfo.InvariantCulture, out var qty))
				return new PageDone(false, AskText.Of("خطة غير صالحة.", "Invalid plan."), "bad_plan");

			var label = plan.Parameters.GetValueOrDefault("label") ?? "";
			var fromName = plan.Parameters.GetValueOrDefault("fromName") ?? "";
			var toName = plan.Parameters.GetValueOrDefault("toName") ?? "";

			var stock = _sp.GetRequiredService<IStockService>();
			var approvals = _sp.GetRequiredService<IInventoryApprovalService>();
			var lines = new List<TransferLineInput> { new() { ItemId = itemId, Qty = qty } };
			var today = DateTime.Today;

			// THE THRESHOLD IS RE-ASKED HERE, not trusted from the plan. The plan was made at a
			// moment; the limit is a setting an administrator can change between the question and
			// the confirmation, and the value is recomputed from the CURRENT average cost. Carrying
			// the plan's own answer forward would let a stale "no approval needed" post a transfer
			// that now needs one — the same reason the authority itself is re-derived on both phases.
			var (_, _, avg) = await stock.GetBalanceAsync(scope.CompanyId, itemId, fromId);
			decimal value = qty * avg;

			if (forceApproval || await approvals.RequiresApprovalAsync(value))
			{
				var payload = new TransferApprovalPayload
				{
					FromWarehouseId = fromId,
					ToWarehouseId = toId,
					Date = today,
					Notes = IsAr ? "أُنشئ من مساعد المخزون" : "Raised from the inventory assistant",
					Lines = lines,
				};
				var requestedBy = _sp.GetRequiredService<IInventoryAccessService>().CurrentEmployeeId();
				var id = await approvals.SubmitAsync("StockTransfer", value, payload, requestedBy);
				return new PageDone(true, forceApproval
					? AskText.Of(
						$"التحويل فوق حدّ المساعد، فأُرسل للاعتماد: {Q(qty)} من {label} من {fromName} إلى {toName}.",
						$"Above the assistant's limit, so it was sent for approval: {Q(qty)} {label} from {fromName} to {toName}.")
					: AskText.Of(
						$"تجاوز التحويل حدّ الاعتماد، فأُرسل للاعتماد: {Q(qty)} من {label} من {fromName} إلى {toName}.",
						$"Over the approval limit, so it was sent for approval: {Q(qty)} {label} from {fromName} to {toName}."),
					forceApproval ? "filed_for_approval" : "pending_approval", id, "/Inventory/Approvals");
			}

			var (ok, err, tr) = await stock.TransferAsync(scope.CompanyId, fromId, toId, today,
				IsAr ? "أُنشئ من مساعد المخزون" : "Raised from the inventory assistant", lines, null);

			return ok
				? new PageDone(true, AskText.Of(
					$"تم تحويل {Q(qty)} من {label} من {fromName} إلى {toName} ({tr?.TransferNo}).",
					$"Moved {Q(qty)} {label} from {fromName} to {toName} ({tr?.TransferNo})."),
					null, tr?.ID, "/Inventory/StockTransfers")
				: new PageDone(false, AskText.Of($"لم يُرحَّل التحويل: {err}", $"Not transferred: {err}"), err);
		}

		// ---- reading the sentence --------------------------------------------------------------------

		private sealed record Wh(int Id, string Name, string NameEn);

		/// <summary>The two warehouses named, and which end each one is.</summary>
		/// <remarks>
		/// DIRECTION IS READ FROM «إلى» / "to", never from the order the names appear in. "Move 20 to
		/// the branch from the main store" is an ordinary sentence and reversing it would send the
		/// goods the wrong way — a mistake that posts, balances, and is then found by somebody
		/// looking for stock that is not where they left it.
		///
		/// «من» IS NOT USED AS THE SOURCE MARKER, because it is also how a quantity is said: in «حوّل
		/// 20 من البن» the word belongs to the coffee, not to a warehouse. So the destination is
		/// identified and the other named warehouse is the source.
		/// </remarks>
		private (Wh? from, Wh? to, AskText? problem) Warehouses(string text, InvBoard board)
		{
			var all = board.Rows.Select(r => new Wh(r.WarehouseId, r.Warehouse, r.WarehouseEn))
				.GroupBy(w => w.Id).Select(g => g.First()).ToList();
			foreach (var kv in board.WarehouseNames)
				if (all.All(w => w.Id != kv.Key)) all.Add(new Wh(kv.Key, kv.Value, kv.Value));

			var folded = ArabicText.Fold(text);
			var named = all.Where(w => Mentions(folded, w.Name) || Mentions(folded, w.NameEn)).ToList();

			if (named.Count == 0)
				return (null, null, AskText.Of("من أي مخزن وإلى أي مخزن؟ اذكر المخزنين بالاسم.",
					"From which warehouse, and to which? Name both."));
			if (named.Count == 1)
				return (null, null, AskText.Of(
					$"ذكرت {named[0].Name} فقط — اذكر الطرف الآخر أيضًا.",
					$"You named only {named[0].NameEn} — name the other end as well."));
			if (named.Count > 2)
				return (null, null, AskText.Of("ذكرت أكثر من مخزنين. اذكر مخزنًا واحدًا لكل طرف.",
					"You named more than two warehouses. Name one at each end."));

			int toMark = DestinationMark(folded);
			if (toMark < 0)
				return (null, null, AskText.Of(
					$"إلى أي المخزنين؟ اكتب «إلى {named[1].Name}» أو «إلى {named[0].Name}».",
					$"Which one is the destination? Write “to {named[1].NameEn}” or “to {named[0].NameEn}”."));

			// Whichever name begins AFTER the destination marker is the destination.
			int p0 = FirstIndex(folded, named[0]), p1 = FirstIndex(folded, named[1]);
			var dest = p0 > toMark && (p1 < toMark || p0 < p1) ? named[0]
					 : p1 > toMark ? named[1] : null;
			if (dest == null)
				return (null, null, AskText.Of(
					"لم أتبيّن أي المخزنين هو الوجهة. اكتب «من ... إلى ...».",
					"I could not tell which warehouse is the destination. Write “from … to …”."));

			var src = dest.Id == named[0].Id ? named[1] : named[0];
			if (src.Id == dest.Id)
				return (null, null, AskText.Of("المخزنان واحد — اختر مخزنين مختلفين.",
					"Both ends are the same warehouse — choose two different ones."));
			return (src, dest, null);
		}

		/// <summary>Where "to" starts, in the folded sentence.</summary>
		/// <remarks>
		/// THE MARKERS ARE FOLDED HERE RATHER THAN SPELLED FOLDED, and that is not tidiness. Fold
		/// maps ى to ي, so «إلى» and «الى» both become «الي» — a hand-written " الى " can never
		/// match the folded text it is searched in, and the whole act silently refused every
		/// correct sentence with "which one is the destination?". Writing the word normally and
		/// folding it with the same function the haystack went through is the only version that
		/// cannot drift.
		///
		/// Matched WITH ITS GAPS so «إليه» does not count and «الىكذا» is not a word.
		/// </remarks>
		private static readonly string[] ToMarkers =
			new[] { "الى", "إلى", "لـ", "to", "into" }
				.Select(m => " " + ArabicText.Fold(m) + " ").Distinct().ToArray();

		private static int DestinationMark(string folded)
		{
			var hay = " " + folded + " ";
			int best = -1;
			foreach (var m in ToMarkers)
			{
				int i = hay.IndexOf(m, StringComparison.Ordinal);
				if (i >= 0 && (best < 0 || i < best)) best = i;
			}
			// The index is into the padded string; the caller compares it against positions in the
			// unpadded one, so take the pad back off.
			return best < 0 ? -1 : best - 1;
		}

		private static int FirstIndex(string folded, Wh w)
		{
			int a = folded.IndexOf(ArabicText.Fold(w.Name), StringComparison.Ordinal);
			int b = folded.IndexOf(ArabicText.Fold(w.NameEn), StringComparison.Ordinal);
			return a >= 0 && b >= 0 ? Math.Min(a, b) : Math.Max(a, b);
		}

		private static bool Mentions(string folded, string? name)
		{
			var n = ArabicText.Fold(name);
			return n.Length >= 2 && folded.Contains(n, StringComparison.Ordinal);
		}

		/// <summary>The number being moved.</summary>
		/// <remarks>
		/// THE ITEM'S OWN CODE IS NOT A QUANTITY. «حوّل 20 من ITM-0031» carries two numbers and the
		/// wrong one is the bigger; the code's digits are removed from the sentence before any number
		/// is read out of it. Same for a pressed «#id».
		/// </remarks>
		private static decimal? Quantity(string text, InvStockRow row)
		{
			var cleaned = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"#\d{1,9}", " ");
			var code = ArabicText.Code(row.Code);
			if (code.Length >= 3)
				foreach (var token in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
					if (ArabicText.Code(token) == code) cleaned = cleaned.Replace(token, " ");

			var m = System.Text.RegularExpressions.Regex.Match(cleaned, @"\d+(?:[.,]\d+)?");
			if (!m.Success) return null;
			return decimal.TryParse(m.Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var q)
				? q : (decimal?)null;
		}

		/// What is left of the sentence once the verb, the warehouses, the numbers and the joining
		/// words are taken out of it — which is what the person called the item.
		private string Subject(string text, InvBoard board)
		{
			var drop = AskVocabulary.NotANameStems(AskVocabulary.StockLow, AskVocabulary.StockValue);
			foreach (var k in Keywords)
				foreach (var s in ArabicLexicon.NameSafeStems(k)) drop.Add(s);
			foreach (var w in board.WarehouseNames.Values)
				foreach (var s in ArabicLexicon.NameSafeStems(w)) drop.Add(s);
			foreach (var r in board.Rows)
				foreach (var s in ArabicLexicon.NameSafeStems(r.Warehouse + " " + r.WarehouseEn)) drop.Add(s);
			// The words that join the two ends together are never part of an item's name.
			foreach (var s in ArabicLexicon.NameSafeStems("من الى إلى مخزن المخزن مستودع from to into store warehouse"))
				drop.Add(s);

			var kept = new List<string>();
			foreach (var raw in ArabicText.Fold(text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				var stem = ArabicLexicon.NameSafeStem(raw);
				if (stem.Length == 0 || drop.Contains(stem)) continue;
				if (raw.All(c => char.IsDigit(c) || c == '.' || c == ',')) continue;
				kept.Add(raw);
			}
			return string.Join(" ", kept).Trim();
		}

		/// <summary>Items whose code or name the sentence names.</summary>
		/// <remarks>
		/// A CODE IS MATCHED AS A CODE. «ITM-0031», «itm 0031» and «ITM0031» are one thing, which is
		/// what ArabicText.SaysCode is for — the pharmacy learned this the hard way when the folder
		/// turned RX-000001 into two words and the screen offered a prescription it then denied.
		/// A NAME is matched by WORDS, all of them, so «بن» does not select «بنّ أخضر» and «بنّ محمص»
		/// at once while «بن محمص» selects exactly one.
		/// </remarks>
		private static List<InvStockRow> Match(string typed, List<InvStockRow> rows)
		{
			var byCode = rows.Where(r => ArabicText.SaysCode(typed, r.Code)).ToList();
			if (byCode.Count > 0) return byCode;

			var want = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
				.Select(ArabicLexicon.NameSafeStem).Where(w => w.Length > 0).ToList();
			if (want.Count == 0) return new List<InvStockRow>();

			return rows.Where(r =>
			{
				var have = (ArabicText.Fold(r.Name) + " " + ArabicText.Fold(r.NameEn))
					.Split(' ', StringSplitOptions.RemoveEmptyEntries)
					.Select(ArabicLexicon.NameSafeStem).ToHashSet(StringComparer.Ordinal);
				return want.All(have.Contains);
			}).ToList();
		}

		// ---- the pieces a plan is drawn from ----------------------------------------------------------

		private static PagePlanField ItemField(InvStockRow r) => new(
			"item", AskText.Of("الصنف", "Item"), InventoryPage.ItemLabel(r),
			Detail: r.Code + " · " + (IsAr ? $"المتاح {Q(r.OnHand)}" : $"{Q(r.OnHand)} on hand"));

		private static PagePlanField FromField(Wh w) =>
			new("from", AskText.Of("من مخزن", "From warehouse"), IsAr ? w.Name : w.NameEn);

		private static PagePlanField ToField(Wh w) =>
			new("to", AskText.Of("إلى مخزن", "To warehouse"), IsAr ? w.Name : w.NameEn);

		private IReadOnlyList<PageChoice> ItemChoices(IEnumerable<InvStockRow> rows, string asked) =>
			rows.OrderByDescending(r => r.OnHand).Take(12).Select(r => new PageChoice(
				Label: InventoryPage.ItemLabel(r),
				Detail: r.Code + " · " + (IsAr ? $"المتاح {Q(r.OnHand)}" : $"{Q(r.OnHand)} on hand"),
				Photo: null,
				Question: (string.IsNullOrWhiteSpace(asked) ? Keywords.First() : asked.Trim())
					+ " #" + r.ItemId.ToString(CultureInfo.InvariantCulture),
				Initials: null)).ToList();

		private static IReadOnlyList<PageChoice> Offer(InvBoard board) =>
			board.WarehouseNames.Take(12).Select(kv => new PageChoice(
				Label: kv.Value, Detail: null, Photo: null,
				Question: IsAr ? $"حوّل من {kv.Value} إلى " : $"transfer from {kv.Value} to ",
				Initials: null)).ToList();

		/// <summary>A plan that cannot run, with the reason UNDER the field it belongs to.</summary>
		/// <remarks>
		/// THE PROBLEM JOINS THE FIELD IT IS ABOUT rather than being appended beside it. Refusing a
		/// transfer of an item that is already shown produced two rows both labelled «الصنف» — one
		/// with the laptop's name and one with a dash and the reason — which reads as a rendering
		/// fault, and makes the reader look for a second item that does not exist. When a field with
		/// this label is already on the plan, the problem is attached to THAT row; only an otherwise
		/// unmentioned subject gets a row of its own.
		/// </remarks>
		private PagePlan Blocked(AskText label, AskText problem, IReadOnlyList<PageChoice>? choices = null,
			params PagePlanField[] before)
		{
			var fields = new List<PagePlanField>();
			bool attached = false;
			foreach (var f in before)
			{
				if (!attached && f.Label.Ar == label.Ar)
				{
					fields.Add(f with { Problem = problem });
					attached = true;
				}
				else fields.Add(f);
			}
			if (!attached) fields.Add(new PagePlanField("blocked", label, null, problem));

			return new PagePlan
			{
				Page = Page,
				ActionKey = Key,
				ActionTitle = Title,
				Fields = fields,
				Choices = choices ?? Array.Empty<PageChoice>(),
			};
		}
	}
}
