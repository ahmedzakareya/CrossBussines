namespace CrossBuy.BL
{
	// SYSTEM-GAPS-MASTER §11 0.1 (owner's yes, 2026-12-16): the statement a multi-tender pay runs INSIDE its transaction
	// before it re-reads the order's status. UPDLOCK makes a second pay of the same order wait until the first commits
	// (then it reads Paid and posts nothing); ROWLOCK keeps the wait to that one order, so other lanes never queue.
	public static class PosPayLock
	{
		public static FormattableString ClaimSql(int orderId) =>
			$"SELECT ID FROM dbo.PosOrders WITH (UPDLOCK, ROWLOCK) WHERE ID = {orderId}";

		// HyperPayTokens.Token is NVARCHAR(64). The lane sends a GUID; anything blank or longer is not a token this
		// table can hold, so the pay goes ahead WITHOUT replay protection (the row lock still stops a double post)
		// instead of failing the whole sale on a truncation error after the invoice was built.
		public const int TokenMaxLength = 64;
		public static string? TokenOf(string? payToken)
		{
			var t = payToken?.Trim();
			return string.IsNullOrEmpty(t) || t.Length > TokenMaxLength ? null : t;
		}
	}
}
