using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.Identity;

namespace ShaunERP.Tests;

public class QuoteLifecycleTests
{
    [Fact]
    public async Task Accepting_a_draft_quote_is_allowed()
    {
        var crm = CreateCrm(CreateDb());
        var created = await crm.CreateQuoteAsync(NewQuote("Website build", 10_000m));
        var quote = await crm.GetQuoteAsync(created.Id);
        Assert.NotNull(quote);

        quote!.QuoteStage = "Accepted";
        var accepted = await crm.UpdateQuoteAsync(quote.Id, quote);

        Assert.NotNull(accepted);
        Assert.Equal("Accepted", accepted!.QuoteStage);
        Assert.Equal(10_000m, accepted.GrandTotal);
    }

    [Fact]
    public async Task Accepted_quote_lines_cannot_be_rewritten()
    {
        var crm = CreateCrm(CreateDb());
        var created = await crm.CreateQuoteAsync(NewQuote("Website build", 10_000m));
        var quote = (await crm.GetQuoteAsync(created.Id))!;
        quote.QuoteStage = "Accepted";
        await crm.UpdateQuoteAsync(quote.Id, quote);

        var tamper = (await crm.GetQuoteAsync(quote.Id))!;
        tamper.Lines.First().UnitPrice = 1_000m;
        tamper.Discount = 9_000m;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => crm.UpdateQuoteAsync(tamper.Id, tamper));
        Assert.Contains("Accepted quotes cannot be changed", ex.Message);

        var stored = await crm.GetQuoteAsync(quote.Id);
        Assert.Equal(10_000m, stored!.GrandTotal);
        Assert.Equal(10_000m, stored.Lines.Single().UnitPrice);
    }

    [Fact]
    public async Task Accepted_quote_cannot_be_deleted()
    {
        var crm = CreateCrm(CreateDb());
        var created = await crm.CreateQuoteAsync(NewQuote("Website build", 10_000m));
        var quote = (await crm.GetQuoteAsync(created.Id))!;
        quote.QuoteStage = "Accepted";
        await crm.UpdateQuoteAsync(quote.Id, quote);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => crm.DeleteQuoteAsync(quote.Id));
        Assert.Contains("Accepted quotes cannot be changed", ex.Message);
        Assert.NotNull(await crm.GetQuoteAsync(quote.Id));
    }

    [Fact]
    public async Task Draft_quote_can_still_be_edited_and_deleted()
    {
        var crm = CreateCrm(CreateDb());
        var created = await crm.CreateQuoteAsync(NewQuote("Website build", 10_000m));
        var quote = (await crm.GetQuoteAsync(created.Id))!;

        quote.Lines.First().UnitPrice = 8_000m;
        var updated = await crm.UpdateQuoteAsync(quote.Id, quote);
        Assert.Equal(8_000m, updated!.GrandTotal);

        Assert.True(await crm.DeleteQuoteAsync(quote.Id));
        Assert.Null(await crm.GetQuoteAsync(quote.Id));
    }

    private static Quote NewQuote(string product, decimal unitPrice) => new()
    {
        Subject = product,
        QuoteStage = "Draft",
        CurrencyCode = "INR",
        Lines =
        [
            new QuoteLine
            {
                ProductName = product,
                Quantity = 1,
                UnitPrice = unitPrice
            }
        ]
    };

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
        return new CrmService(
            db,
            tenant,
            new ModuleRegistry(),
            new PartyIdentityService(
                db,
                new IdentityMatchService(db, new PhoneNormalizer(), new EmailNormalizer()),
                new PhoneNormalizer(),
                new EmailNormalizer()));
    }
}
