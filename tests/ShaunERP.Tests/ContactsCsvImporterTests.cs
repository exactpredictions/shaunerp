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

public class ContactsCsvImporterTests
{
    [Fact]
    public async Task Reimport_KeepsAccountProspectAndPrimaryWhenCsvOmitsThem()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);

        db.CrmAccounts.Add(new Account
        {
            Id = 21,
            CompanyId = 1,
            AccountName = "Acme Converted Ltd",
            AccountType = "Prospect"
        });
        db.Prospects.Add(new Prospect
        {
            Id = 31,
            CompanyId = 1,
            FirstName = "Priya",
            LastName = "Nair",
            Email = "priya.nair@example.com",
            AccountId = 21,
            Stage = "Engaged"
        });
        db.Contacts.Add(new Contact
        {
            Id = 41,
            CompanyId = 1,
            Email = "priya.nair@example.com",
            FirstName = "Priya",
            LastName = "Nair",
            Phone = "+91-9876543210",
            Title = "Director",
            AccountId = 21,
            ProspectId = 31,
            IsPrimary = true,
            PartyId = 501
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "Email,FirstName,LastName,Phone,Mobile,Title,Department,AccountNumber,Tags\n" +
            "priya.nair@example.com,Priya,Nair,,,,,\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success);
        Assert.Equal(1, result.Updated);

        var contact = await db.Contacts.AsNoTracking().SingleAsync(c => c.Id == 41);
        Assert.Equal(21, contact.AccountId);
        Assert.Equal(31, contact.ProspectId);
        Assert.True(contact.IsPrimary);
        Assert.Equal(501, contact.PartyId);
        Assert.Equal("+91-9876543210", contact.Phone);
        Assert.Equal("Director", contact.Title);
    }

    [Fact]
    public async Task Reimport_WithAccountNumber_StillRetargetsCustomer()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);

        db.CrmCustomers.AddRange(
            new Customer { Id = 11, CompanyId = 1, AccountNumber = "CUST-001", CompanyName = "Old Co" },
            new Customer { Id = 12, CompanyId = 1, AccountNumber = "CUST-002", CompanyName = "New Co" });
        db.Contacts.Add(new Contact
        {
            Id = 42,
            CompanyId = 1,
            Email = "ravi@example.com",
            FirstName = "Ravi",
            LastName = "Kumar",
            CustomerId = 11,
            AccountId = 99,
            ProspectId = 88,
            IsPrimary = true
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "Email,FirstName,LastName,AccountNumber\n" +
            "ravi@example.com,Ravi,Kumar,CUST-002\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success);

        var contact = await db.Contacts.AsNoTracking().SingleAsync(c => c.Id == 42);
        Assert.Equal(12, contact.CustomerId);
        Assert.Equal(99, contact.AccountId);
        Assert.Equal(88, contact.ProspectId);
        Assert.True(contact.IsPrimary);
    }

    [Fact]
    public async Task Create_StillImportsANewContact()
    {
        await using var db = CreateDb();
        var (importer, _) = CreateImporter(db);

        var parsed = CsvParser.Parse(
            "Email,FirstName,LastName,Phone,Title\n" +
            "new.contact@example.com,SAMPLE,Contact,+91-9000000010,Manager\n");
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success);
        Assert.Equal(1, result.Created);

        var contact = await db.Contacts.AsNoTracking().SingleAsync();
        Assert.Equal("new.contact@example.com", contact.Email);
        Assert.Equal("SAMPLE", contact.FirstName);
        Assert.Equal("+91-9000000010", contact.Phone);
        Assert.Equal("Manager", contact.Title);
        Assert.Null(contact.AccountId);
        Assert.False(contact.IsPrimary);
    }

    private static (ContactsCsvImporter Importer, CrmService Crm) CreateImporter(ShaunErpDbContext db)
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
        return (new ContactsCsvImporter(db, crm), crm);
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
