using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.Identity;

namespace ShaunERP.Tests;

public class OpportunityWonStageTests
{
    [Fact]
    public async Task Saving_closed_won_creates_a_bill_to_customer()
    {
        await using var db = CreateDb();
        var crm = CreateCrm(db);

        var deal = await crm.CreateOpportunityAsync(new Opportunity
        {
            DealName = "Harbor rollout",
            AccountName = "Harbor Logistics",
            ContactName = "Priya Shah",
            Amount = 250_000m,
            Stage = "Negotiation"
        });

        deal.Stage = "Closed Won";
        var saved = await crm.UpdateOpportunityAsync(deal.Id, deal);

        Assert.NotNull(saved);
        Assert.Equal("Closed Won", saved!.Stage);
        Assert.NotNull(saved.CustomerId);

        var customer = await db.CrmCustomers.SingleAsync();
        Assert.Equal(saved.CustomerId, customer.Id);
        Assert.Equal("Harbor Logistics", customer.CompanyName);
        Assert.Equal(1, await db.CrmCustomers.CountAsync());
    }

    [Fact]
    public async Task Moving_stage_to_closed_won_creates_a_bill_to_customer()
    {
        await using var db = CreateDb();
        var crm = CreateCrm(db);

        var deal = await crm.CreateOpportunityAsync(new Opportunity
        {
            DealName = "Pipeline card",
            AccountName = "Apex Manufacturing",
            Amount = 80_000m,
            Stage = "Proposal"
        });

        var moved = await crm.MoveOpportunityStageAsync(deal.Id, "Closed Won");

        Assert.NotNull(moved);
        Assert.Equal("Closed Won", moved!.Stage);
        Assert.NotNull(moved.CustomerId);
        Assert.Equal("Apex Manufacturing", (await db.CrmCustomers.SingleAsync()).CompanyName);
    }

    [Fact]
    public async Task Creating_already_closed_won_creates_a_bill_to_customer()
    {
        await using var db = CreateDb();
        var crm = CreateCrm(db);

        var deal = await crm.CreateOpportunityAsync(new Opportunity
        {
            DealName = "Walk-in win",
            AccountName = "Roja Combines",
            Amount = 12_000m,
            Stage = "Closed Won"
        });

        Assert.Equal("Closed Won", deal.Stage);
        Assert.NotNull(deal.CustomerId);
        Assert.Equal("Roja Combines", (await db.CrmCustomers.SingleAsync()).CompanyName);
    }

    [Fact]
    public async Task Saving_closed_won_again_does_not_insert_a_second_customer()
    {
        await using var db = CreateDb();
        var crm = CreateCrm(db);

        var deal = await crm.CreateOpportunityAsync(new Opportunity
        {
            DealName = "Repeat save",
            AccountName = "Chennai Retail",
            Amount = 40_000m,
            Stage = "Qualification"
        });

        deal.Stage = "Closed Won";
        var first = await crm.UpdateOpportunityAsync(deal.Id, deal);
        Assert.NotNull(first!.CustomerId);

        first.Amount = 42_000m;
        var second = await crm.UpdateOpportunityAsync(first.Id, first);

        Assert.Equal(first.CustomerId, second!.CustomerId);
        Assert.Equal(1, await db.CrmCustomers.CountAsync());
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
        var parties = new PartyIdentityService(db, new IdentityMatchService(db, phones, emails), phones, emails);
        return new CrmService(db, tenant, new ModuleRegistry(), parties);
    }
}
