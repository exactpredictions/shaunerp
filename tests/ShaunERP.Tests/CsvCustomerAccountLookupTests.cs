using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.Identity;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class CsvCustomerAccountLookupTests
{
    [Fact]
    public async Task ContactsPreview_DoesNotCrash_WhenAccountNumbersAreDuplicated()
    {
        await using var db = CreateDb();
        SeedDuplicateCustomers(db);
        var importer = new ContactsCsvImporter(db, CreateCrm(db));
        var parsed = CsvParser.Parse(
            "Email,FirstName,LastName,AccountNumber\n" +
            "sample.contact@example.com,SAMPLE,Contact,DUP-001\n");

        var preview = await importer.PreviewAsync(parsed, companyId: 1);

        Assert.True(preview.Rows[0].IsValid);
        Assert.Equal("Create", preview.Rows[0].Action);
        Assert.Empty(preview.Rows[0].Errors);
        Assert.DoesNotContain(preview.Rows[0].Warnings, w => w.Contains("not found", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CustomersPreview_DoesNotCrash_WhenAccountNumbersAreDuplicated()
    {
        await using var db = CreateDb();
        SeedDuplicateCustomers(db);
        var importer = new CustomersCsvImporter(db, CreateCrm(db));
        var parsed = CsvParser.Parse(
            "AccountNumber,CompanyName\n" +
            "DUP-001,SAMPLE Acme India Pvt Ltd\n");

        var preview = await importer.PreviewAsync(parsed, companyId: 1);

        Assert.True(preview.Rows[0].IsValid);
        Assert.Equal("Update", preview.Rows[0].Action);
        Assert.NotNull(preview.Rows[0].ExistingId);
    }

    [Fact]
    public async Task OpportunitiesPreview_DoesNotCrash_WhenAccountNumbersAreDuplicated()
    {
        await using var db = CreateDb();
        SeedDuplicateCustomers(db);
        var importer = new OpportunitiesCsvImporter(db, CreateCrm(db));
        var parsed = CsvParser.Parse(
            "DealName,Amount,CustomerAccountNumber\n" +
            "SAMPLE Deal,250000,DUP-001\n");

        var preview = await importer.PreviewAsync(parsed, companyId: 1);

        Assert.True(preview.Rows[0].IsValid);
        Assert.Equal("Create", preview.Rows[0].Action);
        Assert.Empty(preview.Rows[0].Errors);
    }

    [Fact]
    public async Task SalesOrdersPreview_DoesNotCrash_WhenAccountNumbersAreDuplicated()
    {
        await using var db = CreateDb();
        SeedDuplicateCustomers(db);
        var importer = new SalesOrdersCsvImporter(db, orders: null!);
        var parsed = CsvParser.Parse(
            "OrderNumber,CustomerAccountNumber,OrderDate\n" +
            "SAMPLE-SO-001,DUP-001,2026-04-01\n");

        var preview = await importer.PreviewAsync(parsed, companyId: 1);

        Assert.True(preview.Rows[0].IsValid);
        Assert.Equal("Create", preview.Rows[0].Action);
        Assert.Empty(preview.Rows[0].Errors);
    }

    private static void SeedDuplicateCustomers(ShaunErpDbContext db)
    {
        db.CrmCustomers.AddRange(
            new Customer { CompanyId = 1, CompanyName = "Acme One", AccountNumber = "DUP-001" },
            new Customer { CompanyId = 1, CompanyName = "Acme Two", AccountNumber = "DUP-001" });
        db.SaveChanges();
    }

    private static ShaunErpDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "A" });
        db.SaveChanges();
        return db;
    }

    private static CrmService CreateCrm(ShaunErpDbContext db)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Crm },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });
        var phones = new PhoneNormalizer();
        var emails = new EmailNormalizer();
        var match = new IdentityMatchService(db, phones, emails);
        var parties = new PartyIdentityService(db, match, phones, emails);
        return new CrmService(db, tenant, new ModuleRegistry(), parties);
    }
}
