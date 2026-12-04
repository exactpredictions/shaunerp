using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;

namespace ShaunERP.Tests;

public class BillingBookSequenceTests
{
    [Fact]
    public async Task Saving_billing_settings_does_not_rewind_live_invoice_sequence()
    {
        var fx = await CreateAsync();
        var book = await fx.Finance.GetOrCreateBillingBookAsync();
        book.InvoiceNumberPrefix = "INV-";
        book.NextInvoiceSequence = 4523;
        await fx.Db.SaveChangesAsync();

        var first = await CreateInvoiceAsync(fx, "Widget");
        Assert.Equal("INV-4523", first.InvoiceNumber);

        var stale = CloneBook(book);
        stale.ContactNumber = "044-0000000";
        stale.NextInvoiceSequence = 1001;
        var saved = await fx.Finance.UpdateBillingBookAsync(stale);
        Assert.NotNull(saved);
        Assert.Equal("INV-", saved!.InvoiceNumberPrefix);
        Assert.Equal(4524, saved.NextInvoiceSequence);
        Assert.Equal("044-0000000", saved.ContactNumber);

        var second = await CreateInvoiceAsync(fx, "Second");
        Assert.Equal("INV-4524", second.InvoiceNumber);
        Assert.NotEqual(first.InvoiceNumber, second.InvoiceNumber);
    }

    [Fact]
    public async Task Saving_billing_settings_can_bump_sequence_forward_on_the_same_prefix()
    {
        var fx = await CreateAsync();
        var book = await fx.Finance.GetOrCreateBillingBookAsync();
        book.NextInvoiceSequence = 4523;
        await fx.Db.SaveChangesAsync();

        var update = CloneBook(book);
        update.NextInvoiceSequence = 5000;
        var saved = await fx.Finance.UpdateBillingBookAsync(update);
        Assert.Equal(5000, saved!.NextInvoiceSequence);

        var invoice = await CreateInvoiceAsync(fx, "Forward");
        Assert.Equal("INV-5000", invoice.InvoiceNumber);
    }

    [Fact]
    public async Task Changing_invoice_prefix_starts_the_proposed_sequence()
    {
        var fx = await CreateAsync();
        var book = await fx.Finance.GetOrCreateBillingBookAsync();
        book.NextInvoiceSequence = 4523;
        await fx.Db.SaveChangesAsync();
        await CreateInvoiceAsync(fx, "Old series");

        var update = CloneBook(book);
        update.InvoiceNumberPrefix = "INV26-";
        update.NextInvoiceSequence = 1001;
        var saved = await fx.Finance.UpdateBillingBookAsync(update);
        Assert.Equal("INV26-", saved!.InvoiceNumberPrefix);
        Assert.Equal(1001, saved.NextInvoiceSequence);

        var invoice = await CreateInvoiceAsync(fx, "New series");
        Assert.Equal("INV26-1001", invoice.InvoiceNumber);
    }

    private static CompanyMaster CloneBook(CompanyMaster book) => new()
    {
        Name = book.Name,
        LegalName = book.LegalName,
        TaxId = book.TaxId,
        Address = book.Address,
        BillingStreet = book.BillingStreet,
        BillingCity = book.BillingCity,
        BillingState = book.BillingState,
        BillingZip = book.BillingZip,
        BillingCountry = book.BillingCountry,
        ContactNumber = book.ContactNumber,
        Email = book.Email,
        Currency = book.Currency,
        InvoiceNumberPrefix = book.InvoiceNumberPrefix,
        NextInvoiceSequence = book.NextInvoiceSequence,
        DefaultPaymentTerms = book.DefaultPaymentTerms,
        DefaultDueDays = book.DefaultDueDays
    };

    private static Task<Invoice> CreateInvoiceAsync(Fixture fx, string productName) =>
        fx.Finance.CreateInvoiceAsync(new Invoice
        {
            CustomerId = 1,
            Lines = [new InvoiceLine { ProductName = productName, Quantity = 1, UnitPrice = 100 }]
        });

    private static async Task<Fixture> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Test Co" });
        db.CrmCustomers.Add(new Customer { Id = 1, CompanyId = 1, CompanyName = "Acme" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            CompanyName = "Test Co",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Finance },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        return new Fixture(db, finance);
    }

    private sealed record Fixture(ShaunErpDbContext Db, FinanceService Finance);

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
