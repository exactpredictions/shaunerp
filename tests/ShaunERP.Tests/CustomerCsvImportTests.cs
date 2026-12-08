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

public class CustomerCsvImportTests
{
    [Fact]
    public async Task Customer_csv_update_with_blank_optional_fields_preserves_tax_id_and_credit_limit()
    {
        var (db, crm, importer) = await CreateAsync();
        var customer = await crm.CreateCustomerAsync(new Customer
        {
            AccountNumber = "CUST-001",
            CompanyName = "Acme India Pvt Ltd",
            PrimaryContact = "Ravi Kumar",
            Email = "ravi@acme.example",
            PhoneNumber = "+91-9876543210",
            BillingAddress = "12 Sample Road, Chennai",
            PaymentTerms = "Net 30",
            CreditLimit = 150000m,
            TaxId = "33AAAAA0000A1Z5",
            CustomerType = "Business",
            Territory = "South"
        });

        var csv = """
            AccountNumber,CompanyName,PrimaryContact,Email,PhoneNumber,BillingAddress,PaymentTerms,CreditLimit,TaxId,Industry,Website,CustomerType,Territory,Tags
            CUST-001,Acme India Pvt Ltd (renamed),,,,,,,,,,,,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var reloaded = await db.CrmCustomers.AsNoTracking().FirstAsync(c => c.Id == customer.Id);
        Assert.Equal("Acme India Pvt Ltd (renamed)", reloaded.CompanyName);
        Assert.Equal("33AAAAA0000A1Z5", reloaded.TaxId);
        Assert.Equal(150000m, reloaded.CreditLimit);
        Assert.Equal("Net 30", reloaded.PaymentTerms);
        Assert.Equal("ravi@acme.example", reloaded.Email);
        Assert.Equal("+91-9876543210", reloaded.PhoneNumber);
        Assert.Equal("12 Sample Road, Chennai", reloaded.BillingAddress);
        Assert.Equal("Ravi Kumar", reloaded.PrimaryContact);
        Assert.Equal("Business", reloaded.CustomerType);
        Assert.Equal("South", reloaded.Territory);
    }

    [Fact]
    public async Task Customer_csv_update_with_explicit_tax_id_and_zero_credit_limit_applies()
    {
        var (db, crm, importer) = await CreateAsync();
        var customer = await crm.CreateCustomerAsync(new Customer
        {
            AccountNumber = "CUST-002",
            CompanyName = "Beta Traders",
            CreditLimit = 50000m,
            TaxId = "29AAAAA0000A1Z5",
            PaymentTerms = "Net 15"
        });

        var csv = """
            AccountNumber,CompanyName,CreditLimit,TaxId,PaymentTerms
            CUST-002,Beta Traders,0,29BBBBB0000B1Z5,Net 45
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));

        var reloaded = await db.CrmCustomers.AsNoTracking().FirstAsync(c => c.Id == customer.Id);
        Assert.Equal(0m, reloaded.CreditLimit);
        Assert.Equal("29BBBBB0000B1Z5", reloaded.TaxId);
        Assert.Equal("Net 45", reloaded.PaymentTerms);
    }

    [Fact]
    public async Task Customer_csv_create_with_blank_optional_fields_leaves_them_empty()
    {
        var (db, _, importer) = await CreateAsync();
        var csv = """
            AccountNumber,CompanyName,CreditLimit,TaxId
            CUST-NEW,New Customer,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var created = await db.CrmCustomers.AsNoTracking().FirstAsync(c => c.AccountNumber == "CUST-NEW");
        Assert.Null(created.TaxId);
        Assert.Null(created.CreditLimit);
        Assert.Equal("New Customer", created.CompanyName);
    }

    private static async Task<(ShaunErpDbContext db, CrmService crm, CustomersCsvImporter importer)> CreateAsync()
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
            UserId = 10,
            CompanyId = 1,
            CompanyName = "Shaun Infomedia OPC Pvt Ltd",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Crm },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var phones = new PhoneNormalizer();
        var emails = new EmailNormalizer();
        var match = new IdentityMatchService(db, phones, emails);
        var parties = new PartyIdentityService(db, match, phones, emails);
        var crm = new CrmService(db, tenant, new ModuleRegistry(), parties);
        var importer = new CustomersCsvImporter(db, crm);
        return (db, crm, importer);
    }
}
