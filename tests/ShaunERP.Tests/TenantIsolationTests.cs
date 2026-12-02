using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaunERP.Api.Controllers;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.Identity;

namespace ShaunERP.Tests;

public class TenantIsolationTests
{
    [Fact]
    public async Task CrmService_DoesNotLeakOtherTenantLeads()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ShaunErpDbContext(options);
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A" },
            new Company { Id = 2, Name = "B" });
        db.Leads.AddRange(
            new Lead { Id = 1, CompanyId = 1, FirstName = "A1", LastName = "Lead" },
            new Lead { Id = 2, CompanyId = 2, FirstName = "B1", LastName = "Lead" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Crm },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var crm = new CrmService(db, tenant, new ModuleRegistry(),
            new PartyIdentityService(db, new IdentityMatchService(db, new PhoneNormalizer(), new EmailNormalizer()),
                new PhoneNormalizer(), new EmailNormalizer()));
        var leads = await crm.ListLeadsAsync();
        Assert.Single(leads);
        Assert.Equal(1, leads[0].CompanyId);
        Assert.Null(await crm.GetLeadAsync(2));
    }

    [Fact]
    public async Task FinanceService_DoesNotLeakOtherTenantInvoices()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ShaunErpDbContext(options);
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A" },
            new Company { Id = 2, Name = "B" });
        db.CompanyMasters.AddRange(
            new CompanyMaster { Id = 10, TenantCompanyId = 1, Name = "Book A", InvoiceNumberPrefix = "A-", NextInvoiceSequence = 1 },
            new CompanyMaster { Id = 20, TenantCompanyId = 2, Name = "Book B", InvoiceNumberPrefix = "B-", NextInvoiceSequence = 1 });
        db.Invoices.AddRange(
            new Invoice
            {
                Id = 1, CompanyId = 1, CompanyMasterId = 10, InvoiceNumber = "A-0001",
                GrandTotal = 100, Amount = 100, InvoiceStatus = InvoiceStatus.Sent
            },
            new Invoice
            {
                Id = 2, CompanyId = 2, CompanyMasterId = 20, InvoiceNumber = "B-0001",
                GrandTotal = 200, Amount = 200, InvoiceStatus = InvoiceStatus.Sent
            });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Finance, ModuleKeys.Crm },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        var invoices = await finance.ListInvoicesAsync();
        Assert.Single(invoices);
        Assert.Equal(1, invoices[0].CompanyId);
        Assert.Null(await finance.GetInvoiceAsync(2));
    }

    [Fact]
    public async Task CompaniesApi_HidesOtherTenantsFromCompanyUsers()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ShaunErpDbContext(options);
        db.Users.Add(new User
        {
            Id = 5,
            Username = "clerk",
            Email = "clerk@a.example",
            FirstName = "A",
            LastName = "Clerk",
            PasswordHash = "x",
            IsActive = true
        });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "Tenant A", Domain = "a.example", Description = "Our books" },
            new Company { Id = 2, Name = "Secret Tenant B", Domain = "secret.example", Description = "Confidential client" });
        db.CompanyUsers.Add(new CompanyUser { Id = 1, UserId = 5, CompanyId = 1 });
        db.CompanyModules.Add(new CompanyModule
        {
            CompanyId = 2,
            ModuleKey = "finance",
            ModuleName = "SecretFinanceModule",
            IsEnabled = true
        });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 5,
            CompanyId = 1,
            CompanyName = "Tenant A",
            IsSystemAdmin = false
        });

        var result = await new CompaniesController(db, tenant).List(CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);

        Assert.Contains("Tenant A", json);
        Assert.Contains("a.example", json);
        Assert.DoesNotContain("Secret Tenant B", json);
        Assert.DoesNotContain("secret.example", json);
        Assert.DoesNotContain("Confidential client", json);
        Assert.DoesNotContain("SecretFinanceModule", json);
    }

    [Fact]
    public async Task CompaniesApi_SystemAdminCanListEveryTenant()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ShaunErpDbContext(options);
        db.Companies.AddRange(
            new Company { Id = 1, Name = "Tenant A" },
            new Company { Id = 2, Name = "Tenant B" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            IsSystemAdmin = true
        });

        var result = await new CompaniesController(db, tenant).List(CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);

        Assert.Contains("Tenant A", json);
        Assert.Contains("Tenant B", json);
    }

    [Fact]
    public async Task AccountSwitch_RequiresMembership()
    {
        var dbName = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        await using (var db = new ShaunErpDbContext(options))
        {
            db.Users.Add(new User
            {
                Id = 5,
                Username = "u",
                Email = "u@example.com",
                FirstName = "U",
                LastName = "Ser",
                PasswordHash = "x",
                IsActive = true
            });
            db.Companies.AddRange(new Company { Id = 1, Name = "A" }, new Company { Id = 2, Name = "B" });
            db.CompanyUsers.Add(new CompanyUser { Id = 1, UserId = 5, CompanyId = 1 });
            await db.SaveChangesAsync();
        }

        var access = new AccountAccessService(new TestDbFactory(options));
        Assert.True(await access.BelongsToAsync(5, 1));
        Assert.False(await access.BelongsToAsync(5, 2));
    }

    private sealed class TestDbFactory(DbContextOptions<ShaunErpDbContext> options) : IDbContextFactory<ShaunErpDbContext>
    {
        public ShaunErpDbContext CreateDbContext() => new(options);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
