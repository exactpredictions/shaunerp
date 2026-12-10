using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShaunERP.Core.Accounting;
using ShaunERP.Core.Identity;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class InventoryCsvImporterTests
{
    [Fact]
    public async Task InventoryCsvUpdate_KeepsServiceTypeHsnAndNonInventory_WhenOptionalCellsAreBlank()
    {
        await using var db = NewDb();
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        db.InventoryItems.Add(new InventoryItem
        {
            Id = 11,
            CompanyId = 1,
            ItemCode = "SVC-9983",
            ItemName = "On-site consulting",
            ItemType = "Service",
            HsnCode = "998314",
            IsInventoryItem = false,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var importer = new InventoryItemsCsvImporter(db);
        var csv = CsvParser.ToCsv(
            ["ItemCode", "ItemName", "ItemType", "HsnCode", "IsInventoryItem"],
            [["SVC-9983", "On-site consulting (renamed)", "", "", ""]]);
        var parsed = CsvParser.Parse(csv);
        Assert.True(parsed.Success, string.Join("; ", parsed.ParseErrors));

        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(
            preview.CanApply,
            $"headers={string.Join('|', preview.HeaderErrors)}; rows={preview.Rows.Count}; errors={string.Join("; ", preview.Rows.SelectMany(r => r.Errors))}");
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var item = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.Id == 11);
        Assert.Equal("On-site consulting (renamed)", item.ItemName);
        Assert.Equal("Service", item.ItemType);
        Assert.Equal("998314", item.HsnCode);
        Assert.False(item.IsInventoryItem);
        Assert.True(item.IsActive);
    }

    [Fact]
    public async Task InventoryCsvUpdate_AppliesExplicitTypeHsnAndInventoryFlag()
    {
        await using var db = NewDb();
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        db.InventoryItems.Add(new InventoryItem
        {
            Id = 12,
            CompanyId = 1,
            ItemCode = "SKU-1",
            ItemName = "Widget",
            ItemType = "Goods",
            HsnCode = "8471",
            IsInventoryItem = true
        });
        await db.SaveChangesAsync();

        var importer = new InventoryItemsCsvImporter(db);
        var csv = """
            ItemCode,ItemName,ItemType,HsnCode,IsInventoryItem
            SKU-1,Widget,Service,998314,false
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));

        var item = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.Id == 12);
        Assert.Equal("Service", item.ItemType);
        Assert.Equal("998314", item.HsnCode);
        Assert.False(item.IsInventoryItem);
    }

    [Fact]
    public async Task InventoryCsvCreate_StillDefaultsBlankOptionalFields()
    {
        await using var db = NewDb();
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        await db.SaveChangesAsync();

        var importer = new InventoryItemsCsvImporter(db);
        var csv = """
            ItemCode,ItemName,ItemType,HsnCode,IsInventoryItem
            SAMPLE-ITEM-001,SAMPLE Stock Item,,,
            """;
        var preview = await importer.PreviewAsync(CsvParser.Parse(csv), companyId: 1);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var item = await db.InventoryItems.AsNoTracking().SingleAsync();
        Assert.Equal("SAMPLE-ITEM-001", item.ItemCode);
        Assert.Equal("Goods", item.ItemType);
        Assert.Null(item.HsnCode);
        Assert.True(item.IsInventoryItem);
        Assert.True(item.IsActive);
    }

    private static ShaunErpDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
}
