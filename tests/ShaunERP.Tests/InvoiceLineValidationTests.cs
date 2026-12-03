using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;

namespace ShaunERP.Tests;

public class InvoiceLineValidationTests
{
    [Fact]
    public async Task UpdateInvoice_RejectsZeroQuantity_InsteadOfBillingOne()
    {
        var (db, finance) = await CreateAsync();
        var created = await finance.CreateInvoiceAsync(NewInvoice(quantity: 2, unitPrice: 100m, discount: 0m));
        Assert.Equal(2m, created.Lines.Single().Quantity);
        Assert.Equal(200m, created.GrandTotal);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            finance.UpdateInvoiceAsync(created.Id, NewInvoice(quantity: 0, unitPrice: 100m, discount: 0m)));
        Assert.Contains("quantity", ex.Message, StringComparison.OrdinalIgnoreCase);

        db.ChangeTracker.Clear();
        var persisted = await finance.GetInvoiceAsync(created.Id);
        Assert.NotNull(persisted);
        Assert.Equal(2m, persisted!.Lines.Single().Quantity);
        Assert.Equal(200m, persisted.GrandTotal);
    }

    [Fact]
    public async Task UpdateInvoice_RejectsDiscountOver100_InsteadOfMakingTheLineFree()
    {
        var (db, finance) = await CreateAsync();
        var created = await finance.CreateInvoiceAsync(NewInvoice(quantity: 1, unitPrice: 100m, discount: 0m));
        Assert.Equal(100m, created.GrandTotal);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            finance.UpdateInvoiceAsync(created.Id, NewInvoice(quantity: 1, unitPrice: 100m, discount: 150m)));
        Assert.Contains("discount", ex.Message, StringComparison.OrdinalIgnoreCase);

        db.ChangeTracker.Clear();
        var persisted = await finance.GetInvoiceAsync(created.Id);
        Assert.NotNull(persisted);
        Assert.Equal(0m, persisted!.Lines.Single().Discount);
        Assert.Equal(100m, persisted.GrandTotal);
    }

    private static Invoice NewInvoice(decimal quantity, decimal unitPrice, decimal discount) => new()
    {
        CustomerName = "Acme",
        InvoiceDate = DateTime.UtcNow.Date,
        CurrencyCode = "USD",
        InvoiceStatus = InvoiceStatus.Draft,
        Lines =
        [
            new InvoiceLine
            {
                ProductName = "Widget",
                Description = "Widget",
                Quantity = quantity,
                UnitPrice = unitPrice,
                Discount = discount
            }
        ]
    };

    private static async Task<(ShaunErpDbContext db, FinanceService finance)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "A" });
        db.CrmCustomers.Add(new Customer { Id = 1, CompanyId = 1, CompanyName = "Acme" });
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
        return (db, finance);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
