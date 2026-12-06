using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Accounting;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class LedgerCsvImportTests
{
    [Fact]
    public async Task Ledger_csv_update_with_blank_optional_fields_preserves_opening_balance()
    {
        var (db, accounting, importer) = await CreateAsync();
        await accounting.EnsureBootstrapAsync();

        var loans = await db.AccountGroups.FirstAsync(g => g.GroupCode == SystemGroupCodes.Loans);
        var ledger = await accounting.UpsertLedgerAsync(new Ledger
        {
            LedgerCode = "LOAN-DIR",
            LedgerName = "Director loan",
            AccountGroupId = loans.Id,
            OpeningBalance = 500000m,
            OpeningBalanceType = BalanceSide.Credit,
            Gstin = "27AAPFU0939F1ZV",
            Pan = "AAPFU0939F",
            IsBankLedger = true,
            IsActive = true
        });

        var csv = """
            LedgerCode,LedgerName,GroupCode,OpeningBalance,OpeningBalanceType,Gstin,Pan,IsCashLedger,IsBankLedger
            LOAN-DIR,Director loan (renamed),LOANS,,,,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var reloaded = await db.Ledgers.AsNoTracking().FirstAsync(l => l.Id == ledger.Id);
        Assert.Equal("Director loan (renamed)", reloaded.LedgerName);
        Assert.Equal(500000m, reloaded.OpeningBalance);
        Assert.Equal(BalanceSide.Credit, reloaded.OpeningBalanceType);
        Assert.Equal("27AAPFU0939F1ZV", reloaded.Gstin);
        Assert.Equal("AAPFU0939F", reloaded.Pan);
        Assert.True(reloaded.IsBankLedger);
    }

    [Fact]
    public async Task Ledger_csv_update_with_explicit_zero_clears_opening_balance()
    {
        var (db, accounting, importer) = await CreateAsync();
        await accounting.EnsureBootstrapAsync();

        var loans = await db.AccountGroups.FirstAsync(g => g.GroupCode == SystemGroupCodes.Loans);
        var ledger = await accounting.UpsertLedgerAsync(new Ledger
        {
            LedgerCode = "LOAN-DIR",
            LedgerName = "Director loan",
            AccountGroupId = loans.Id,
            OpeningBalance = 500000m,
            OpeningBalanceType = BalanceSide.Credit,
            IsActive = true
        });

        var csv = """
            LedgerCode,LedgerName,GroupCode,OpeningBalance,OpeningBalanceType
            LOAN-DIR,Director loan,LOANS,0,Debit
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));

        var reloaded = await db.Ledgers.AsNoTracking().FirstAsync(l => l.Id == ledger.Id);
        Assert.Equal(0m, reloaded.OpeningBalance);
        Assert.Equal(BalanceSide.Debit, reloaded.OpeningBalanceType);
    }

    [Fact]
    public async Task Ledger_csv_create_with_blank_opening_balance_defaults_to_zero()
    {
        var (db, accounting, importer) = await CreateAsync();
        await accounting.EnsureBootstrapAsync();

        var csv = """
            LedgerCode,LedgerName,GroupCode,OpeningBalance,OpeningBalanceType
            NEW-EXP,New expense,EXP,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var created = await db.Ledgers.AsNoTracking().FirstAsync(l => l.LedgerCode == "NEW-EXP");
        Assert.Equal(0m, created.OpeningBalance);
        Assert.Equal(BalanceSide.Debit, created.OpeningBalanceType);
    }

    private static async Task<(ShaunErpDbContext db, AccountingService accounting, LedgersCsvImporter importer)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Shaun Infomedia OPC Pvt Ltd" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            CompanyName = "Shaun Infomedia OPC Pvt Ltd",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Accounting },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var importer = new LedgersCsvImporter(db, accounting);
        return (db, accounting, importer);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
