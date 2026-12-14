using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Core.ImportExport;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.Identity;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class OpportunitiesCsvImporterTests
{
    [Fact]
    public async Task Reimport_KeepsWonDealLinksAmountAndStageWhenCsvOmitsThem()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);
        var closedAt = new DateTime(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc);

        db.CrmCustomers.Add(new Customer
        {
            Id = 11,
            CompanyId = 1,
            AccountNumber = "CUST-001",
            CompanyName = "Acme Converted Ltd"
        });
        db.Opportunities.Add(new Opportunity
        {
            Id = 41,
            CompanyId = 1,
            DealName = "Acme Website Rebuild",
            Amount = 250000,
            Stage = "Closed Won",
            Probability = 100,
            CustomerId = 11,
            LeadId = 21,
            ProspectId = 31,
            AccountId = 51,
            ContactId = 61,
            PartyId = 501,
            CurrencyCode = "USD",
            ClosingDate = closedAt,
            ActualCloseDate = closedAt,
            ActualRevenue = 250000,
            WinLossReason = "Signed",
            ForecastCategory = "Closed",
            DealOwner = "admin",
            Tags = "enterprise"
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "DealName,Amount,Stage,Probability,CustomerAccountNumber,CurrencyCode,ExpectedCloseDate,DealOwner,Tags\n" +
            "Acme Website Rebuild,,,,,,,,\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var deal = await db.Opportunities.AsNoTracking().SingleAsync(o => o.Id == 41);
        Assert.Equal(250000, deal.Amount);
        Assert.Equal("Closed Won", deal.Stage);
        Assert.Equal(11, deal.CustomerId);
        Assert.Equal(21, deal.LeadId);
        Assert.Equal(31, deal.ProspectId);
        Assert.Equal(51, deal.AccountId);
        Assert.Equal(61, deal.ContactId);
        Assert.Equal(501, deal.PartyId);
        Assert.Equal("USD", deal.CurrencyCode);
        Assert.Equal(closedAt, deal.ActualCloseDate);
        Assert.Equal(250000, deal.ActualRevenue);
        Assert.Equal("Signed", deal.WinLossReason);
        Assert.Equal("Closed", deal.ForecastCategory);
        Assert.Equal("admin", deal.DealOwner);
        Assert.Equal("enterprise", deal.Tags);
        Assert.Equal(100, deal.Probability);
    }

    [Fact]
    public async Task Reimport_WithCustomerAccountNumber_StillRetargetsCustomer()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);

        db.CrmCustomers.AddRange(
            new Customer { Id = 11, CompanyId = 1, AccountNumber = "CUST-001", CompanyName = "Old Co" },
            new Customer { Id = 12, CompanyId = 1, AccountNumber = "CUST-002", CompanyName = "New Co" });
        db.Opportunities.Add(new Opportunity
        {
            Id = 42,
            CompanyId = 1,
            DealName = "Retarget Deal",
            Amount = 80000,
            Stage = "Proposal",
            Probability = 50,
            CustomerId = 11,
            LeadId = 21,
            ProspectId = 31,
            AccountId = 51,
            ContactId = 61
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "DealName,Amount,CustomerAccountNumber\n" +
            "Retarget Deal,90000,CUST-002\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));

        var deal = await db.Opportunities.AsNoTracking().SingleAsync(o => o.Id == 42);
        Assert.Equal(12, deal.CustomerId);
        Assert.Equal(90000, deal.Amount);
        Assert.Equal("Proposal", deal.Stage);
        Assert.Equal(21, deal.LeadId);
        Assert.Equal(31, deal.ProspectId);
        Assert.Equal(51, deal.AccountId);
        Assert.Equal(61, deal.ContactId);
        Assert.Equal(50, deal.Probability);
    }

    [Fact]
    public async Task Create_StillImportsANewOpportunity()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);

        var parsed = CsvParser.Parse(
            "DealName,Amount,Stage,Probability,CurrencyCode,Tags\n" +
            "SAMPLE Deal Alpha,250000,Qualification,40,INR,import\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var deal = await db.Opportunities.AsNoTracking().SingleAsync();
        Assert.Equal("SAMPLE Deal Alpha", deal.DealName);
        Assert.Equal(250000, deal.Amount);
        Assert.Equal("Qualification", deal.Stage);
        Assert.Equal(40, deal.Probability);
        Assert.Equal("INR", deal.CurrencyCode);
        Assert.Equal("import", deal.Tags);
        Assert.Null(deal.CustomerId);
        Assert.Null(deal.LeadId);
        Assert.Null(deal.ProspectId);
    }

    private static (OpportunitiesCsvImporter Importer, CrmService Crm) CreateImporter(ShaunErpDbContext db)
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
        var crm = new CrmService(
            db, tenant, new ModuleRegistry(),
            new PartyIdentityService(db, new IdentityMatchService(db, phones, emails), phones, emails));
        return (new OpportunitiesCsvImporter(db, crm), crm);
    }

    private static ShaunErpDbContext CreateDb()
    {
        var db = new ShaunErpDbContext(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        db.Companies.Add(new Company { Id = 1, Name = "Tenant one" });
        db.SaveChanges();
        return db;
    }
}
