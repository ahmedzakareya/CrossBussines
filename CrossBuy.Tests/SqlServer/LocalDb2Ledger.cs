using System.Data.Common;
using CrossBuy.BL;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Tests.SqlServer;

// Shared by the tests that run on the developer's own local CrossBuyDB2 inside a transaction that is always rolled back
// (LocalDb2Collection): a context on that transaction, the open periods of 2026, a scalar read, and a stand-in journal
// writer. Moved here from the item 22 lease test so the item 17b document test uses the same code, not a copy.
internal static class LocalDb2
{
    public static CrossDbContext Ctx(DbConnection conn, DbTransaction tx, int company)
    {
        var holder = new CrossBuy.BL.Platform.CompanyScopeHolder();
        holder.Set(company, null);
        var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
            .UseSqlServer(conn)
            .AddInterceptors(new AccountingAuditInterceptor(new HttpContextAccessor()))
            .Options, holder);
        db.Database.UseTransaction(tx);
        return db;
    }

    public static async Task<Dictionary<(int, int), int>> PeriodIdsAsync(SqlConnection c, int company)
    {
        var map = new Dictionary<(int, int), int>();
        await using var cmd = new SqlCommand($@"SELECT p.ID, p.StartDate FROM dbo.FiscalPeriods p JOIN dbo.FiscalYears y ON y.ID = p.FiscalYearId
            WHERE y.CompanyID = {company} AND p.Status = N'Open' AND p.StartDate >= '2026-01-01' AND p.StartDate < '2027-01-01'", c);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) map[(r.GetDateTime(1).Year, r.GetDateTime(1).Month)] = r.GetInt32(0);
        return map;
    }

    public static async Task<object?> Scalar(SqlConnection c, SqlTransaction? t, string sql)
    {
        await using var cmd = new SqlCommand(sql, c, t);
        return await cmd.ExecuteScalarAsync();
    }
}

/// Writes the entry it is handed as real rows on the test's transaction (a draft, then posted when asked), the header branch on
/// every line that carries none, as JournalEntryService does; a reversal is a posted mirror entry and the original turns
/// Reversed. JournalEntryService itself is not under test here: the callers are.
internal sealed class LedgerRows : IJournalEntryService
{
    private readonly CrossDbContext _db; private readonly IReadOnlyDictionary<(int, int), int> _periods;
    public LedgerRows(CrossDbContext db, IReadOnlyDictionary<(int, int), int> periods) { _db = db; _periods = periods; }

    private async Task<(bool ok, string? error, JournalEntry? entry)> WriteAsync(JournalEntryInput i, string status)
    {
        if (!_periods.TryGetValue((i.EntryDate.Year, i.EntryDate.Month), out var period)) return (false, "no open period", null);
        var currency = await _db.JournalEntries.AsNoTracking().Where(e => e.CompanyID == i.CompanyID).OrderByDescending(e => e.ID).Select(e => e.CurrencyId).FirstAsync();
        var e = new JournalEntry
        {
            CompanyID = i.CompanyID, EntryDate = i.EntryDate, FiscalPeriodId = period, JournalType = i.JournalType, CurrencyId = currency,
            SourceType = i.SourceType, SourceId = i.SourceId, Description = i.Description, DescriptionEn = i.DescriptionEn,
            BranchId = i.BranchId, Status = "Draft",
        };
        var n = 1;
        foreach (var l in i.Lines)
            e.Lines.Add(new JournalEntryLine { LineNo = n++, AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, CostCenterId = l.CostCenterId, ProjectId = l.ProjectId, BranchId = l.BranchId ?? i.BranchId });
        _db.JournalEntries.Add(e);
        await _db.SaveChangesAsync();
        // posted afterwards, as the real writer does: TR_JournalEntryLines_PostedImmutable refuses a line on a posted entry
        if (status == "Posted")
        {
            e.Status = "Posted"; e.EntryNo = "TLD-" + Guid.NewGuid().ToString("N")[..10]; e.PostedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        return (true, null, e);
    }

    public Task<(bool ok, string? error, JournalEntry? entry)> CreateDraftAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Draft");
    public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Posted");
    public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostNoTxAsync(JournalEntryInput input, int? userId) => WriteAsync(input, "Posted");
    public async Task<(bool ok, string? error, int? reversalId)> ReverseAsync(int entryId, int? userId, string? reason)
    {
        var o = await _db.JournalEntries.Include(e => e.Lines).FirstAsync(e => e.ID == entryId);
        var (ok, err, mirror) = await WriteAsync(new JournalEntryInput
        {
            // as JournalEntryService.ReverseAsync stamps it: the mirror is a "Reversal" of the original, never a second document entry
            CompanyID = o.CompanyID, EntryDate = o.EntryDate, JournalType = "Reversing", SourceType = "Reversal", SourceId = o.ID,
            Description = "Reversal: " + o.Description, DescriptionEn = "Reversal: " + o.DescriptionEn, BranchId = o.BranchId,
            Lines = o.Lines.Select(l => new JournalLineInput { AccountId = l.AccountId, Debit = l.Credit, Credit = l.Debit, CostCenterId = l.CostCenterId, ProjectId = l.ProjectId, BranchId = l.BranchId }).ToList(),
        }, "Posted");
        if (!ok) return (false, err, null);
        o.Status = "Reversed";
        await _db.SaveChangesAsync();
        return (true, null, mirror!.ID);
    }
    public Task<(bool ok, string? error)> PostAsync(int entryId, int? userId) => throw new InvalidOperationException("not used by these tests");
    public Task<(bool ok, string? error)> UpdateDraftAsync(int entryId, int companyId, JournalEntryInput input, int? userId) => throw new InvalidOperationException("not used by these tests");
    public Task<(bool ok, string? error)> DeleteDraftAsync(int entryId, int companyId, int? userId) => throw new InvalidOperationException("not used by these tests");
}
