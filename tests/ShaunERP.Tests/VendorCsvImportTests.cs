using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class VendorCsvImportTests
{
    [Fact]
    public async Task Vendor_csv_update_with_blank_email_and_phone_preserves_live_contacts()
    {
        var (db, importer) = await CreateAsync();
        db.Vendors.Add(new Vendor
        {
            CompanyMasterId = 10,
            Name = "Acme Supplies",
            Email = "ap@acme.example",
            Phone = "+91-9876543210"
        });
        await db.SaveChangesAsync();

        var csv = """
            Name,Email,Phone
            Acme Supplies,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var reloaded = await db.Vendors.AsNoTracking().SingleAsync();
        Assert.Equal("Acme Supplies", reloaded.Name);
        Assert.Equal("ap@acme.example", reloaded.Email);
        Assert.Equal("+91-9876543210", reloaded.Phone);
    }

    [Fact]
    public async Task Vendor_csv_update_with_explicit_email_and_phone_applies()
    {
        var (db, importer) = await CreateAsync();
        db.Vendors.Add(new Vendor
        {
            CompanyMasterId = 10,
            Name = "Beta Traders",
            Email = "old@beta.example",
            Phone = "+91-9000000000"
        });
        await db.SaveChangesAsync();

        var csv = """
            Name,Email,Phone
            Beta Traders,new@beta.example,+91-9111111111
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));

        var reloaded = await db.Vendors.AsNoTracking().SingleAsync();
        Assert.Equal("new@beta.example", reloaded.Email);
        Assert.Equal("+91-9111111111", reloaded.Phone);
    }

    [Fact]
    public async Task Vendor_csv_create_with_blank_optional_fields_leaves_them_empty()
    {
        var (db, importer) = await CreateAsync();
        var csv = """
            Name,Email,Phone
            New Vendor,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var created = await db.Vendors.AsNoTracking().SingleAsync(v => v.Name == "New Vendor");
        Assert.Null(created.Email);
        Assert.Null(created.Phone);
    }

    private static async Task<(ShaunErpDbContext db, VendorsCsvImporter importer)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Shaun Infomedia OPC Pvt Ltd" });
        db.CompanyMasters.Add(new CompanyMaster
        {
            Id = 10,
            TenantCompanyId = 1,
            Name = "Book A",
            InvoiceNumberPrefix = "INV-",
            NextInvoiceSequence = 1
        });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            CompanyName = "Shaun Infomedia OPC Pvt Ltd",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Finance },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        var importer = new VendorsCsvImporter(db, finance);
        return (db, importer);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
