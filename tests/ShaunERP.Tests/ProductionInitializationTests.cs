using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Accounting;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services.ImportExport;

namespace ShaunERP.Tests;

public class ProductionInitializationTests
{
    [Fact]
    public async Task Reinitialize_DoesNotWipe_LiveGstinPanOrBillingTaxId()
    {
        var (db, init) = Create();
        var company = new Company
        {
            Id = 1,
            Name = ProductionInitializationService.ProductionCompanyName
        };
        db.Companies.Add(company);
        db.CompanyProfiles.Add(new CompanyProfile
        {
            CompanyId = 1,
            LegalName = ProductionInitializationService.ProductionCompanyName,
            TradingName = "Shaun Infomedia",
            Country = "India",
            PrimaryGstin = "33AAAAA0000A1Z5",
            PrimaryPan = "AAAAA0000A"
        });
        db.CompanyGstSettings.Add(new CompanyGstSettings
        {
            CompanyId = 1,
            GstRegistered = true,
            Gstin = "33AAAAA0000A1Z5",
            RegistrationType = GstRegistrationType.Regular,
            State = "Tamil Nadu",
            StateCode = "33"
        });
        db.CompanyMasters.Add(new CompanyMaster
        {
            TenantCompanyId = 1,
            Name = "Shaun Infomedia",
            LegalName = ProductionInitializationService.ProductionCompanyName,
            TaxId = "33AAAAA0000A1Z5",
            Currency = "INR",
            InvoiceNumberPrefix = "INV-",
            NextInvoiceSequence = 1088
        });
        await db.SaveChangesAsync();

        var result = await init.InitializeProductionDatasetAsync();

        Assert.True(result.Success, string.Join("; ", result.Messages));
        var profile = await db.CompanyProfiles.SingleAsync(p => p.CompanyId == 1);
        Assert.Equal("33AAAAA0000A1Z5", profile.PrimaryGstin);
        Assert.Equal("AAAAA0000A", profile.PrimaryPan);

        var gst = await db.CompanyGstSettings.SingleAsync(g => g.CompanyId == 1);
        Assert.True(gst.GstRegistered);
        Assert.Equal("33AAAAA0000A1Z5", gst.Gstin);
        Assert.Equal(GstRegistrationType.Regular, gst.RegistrationType);

        var book = await db.CompanyMasters.SingleAsync(b => b.TenantCompanyId == 1);
        Assert.Equal("33AAAAA0000A1Z5", book.TaxId);
        Assert.Equal(1088, book.NextInvoiceSequence);
    }

    [Fact]
    public async Task FirstInitialize_CreatesBlankStatutoryShell()
    {
        var (db, init) = Create();
        db.Companies.Add(new Company
        {
            Id = 1,
            Name = ProductionInitializationService.ProductionCompanyName
        });
        await db.SaveChangesAsync();

        var result = await init.InitializeProductionDatasetAsync();

        Assert.True(result.Success, string.Join("; ", result.Messages));
        var profile = await db.CompanyProfiles.SingleAsync(p => p.CompanyId == 1);
        Assert.Null(profile.PrimaryGstin);
        Assert.Null(profile.PrimaryPan);

        var gst = await db.CompanyGstSettings.SingleAsync(g => g.CompanyId == 1);
        Assert.False(gst.GstRegistered);
        Assert.Null(gst.Gstin);

        var book = await db.CompanyMasters.SingleAsync(b => b.TenantCompanyId == 1);
        Assert.Null(book.TaxId);
        Assert.Equal(1001, book.NextInvoiceSequence);
    }

    private static (ShaunErpDbContext db, ProductionInitializationService init) Create()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            CompanyName = ProductionInitializationService.ProductionCompanyName,
            IsSystemAdmin = true,
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var init = new ProductionInitializationService(db, tenant, new NoopAudit());
        return (db, init);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(
            string action,
            int? companyId = null,
            int? userId = null,
            string? entityType = null,
            string? entityId = null,
            string? beforeValues = null,
            string? afterValues = null,
            string? correlationId = null,
            string? ipAddress = null,
            string? userAgent = null,
            CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
