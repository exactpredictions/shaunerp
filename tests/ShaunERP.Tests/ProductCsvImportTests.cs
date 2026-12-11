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

public class ProductCsvImportTests
{
    [Fact]
    public async Task Apply_update_keeps_price_and_tax_when_csv_omits_them()
    {
        var (db, importer) = await CreateAsync();
        db.CrmProducts.Add(new CrmProduct
        {
            CompanyId = 1,
            ProductCode = "CONSULT-DAY",
            Name = "Consulting day",
            UnitPrice = 18000m,
            CurrencyCode = "USD",
            Category = "Services",
            ProductFamily = "Consulting",
            UnitOfMeasure = "Day",
            TaxRate = 18m,
            Description = "On-site consulting",
            IsActive = false
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "ProductCode,Name,UnitPrice,CurrencyCode,Category,ProductFamily,UnitOfMeasure,TaxRate,Description\n" +
            "CONSULT-DAY,Consulting day (renamed),,,,,,,\n");
        var preview = await importer.PreviewAsync(parsed, 1);

        Assert.Equal("Update", preview.Rows[0].Action);
        var result = await importer.ApplyAsync(preview, 1);

        Assert.True(result.Success);
        Assert.Equal(1, result.Updated);
        var product = await db.CrmProducts.AsNoTracking().SingleAsync(p => p.ProductCode == "CONSULT-DAY");
        Assert.Equal("Consulting day (renamed)", product.Name);
        Assert.Equal(18000m, product.UnitPrice);
        Assert.Equal(18m, product.TaxRate);
        Assert.Equal("USD", product.CurrencyCode);
        Assert.Equal("Services", product.Category);
        Assert.Equal("Consulting", product.ProductFamily);
        Assert.Equal("Day", product.UnitOfMeasure);
        Assert.Equal("On-site consulting", product.Description);
        Assert.False(product.IsActive);
    }

    [Fact]
    public async Task Apply_update_writes_explicit_price_and_tax()
    {
        var (db, importer) = await CreateAsync();
        db.CrmProducts.Add(new CrmProduct
        {
            CompanyId = 1,
            ProductCode = "CONSULT-DAY",
            Name = "Consulting day",
            UnitPrice = 18000m,
            CurrencyCode = "USD",
            TaxRate = 18m,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var parsed = CsvParser.Parse(
            "ProductCode,Name,UnitPrice,TaxRate\n" +
            "CONSULT-DAY,Consulting day,22000,5\n");
        var preview = await importer.PreviewAsync(parsed, 1);
        var result = await importer.ApplyAsync(preview, 1);

        Assert.True(result.Success);
        var product = await db.CrmProducts.AsNoTracking().SingleAsync();
        Assert.Equal(22000m, product.UnitPrice);
        Assert.Equal(5m, product.TaxRate);
    }

    private static async Task<(ShaunErpDbContext db, ProductsCsvImporter importer)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Shaun Infomedia" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Crm },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var crm = new CrmService(
            db,
            tenant,
            new ModuleRegistry(),
            new PartyIdentityService(
                db,
                new IdentityMatchService(db, new PhoneNormalizer(), new EmailNormalizer()),
                new PhoneNormalizer(),
                new EmailNormalizer()));
        return (db, new ProductsCsvImporter(db, crm));
    }
}
