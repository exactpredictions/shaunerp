using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Core.Sales;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;

namespace ShaunERP.Tests;

public class InvoiceOrderTaxRoundingTests
{
    [Fact]
    public async Task CreateInvoiceFromOrder_matches_order_tax_rounding_so_a_full_bill_closes()
    {
        // 20.50 × 5% = 1.025. Banker's rounding (ToEven) → 1.02; commercial (AwayFromZero) → 1.03.
        // Two such lines: order grand 43.06 vs invoice 43.04 leaves a 0.02 remainder, which is
        // above the 0.01 close-out slop, so a second Create invoice copies every line again.
        var (orders, db) = await CreateServicesAsync();

        var created = await orders.CreateOrderAsync(new SalesOrder
        {
            CustomerId = 1,
            Lines =
            [
                new SalesOrderLine { ProductName = "Item A", Quantity = 1, UnitPrice = 20.50m, TaxRate = 5m, SortOrder = 0 },
                new SalesOrderLine { ProductName = "Item B", Quantity = 1, UnitPrice = 20.50m, TaxRate = 5m, SortOrder = 1 }
            ]
        });

        Assert.Equal(43.06m, created.GrandTotal);
        Assert.Equal(2.06m, created.TaxTotal);

        var confirmed = await orders.ConfirmAsync(created.Id);
        Assert.NotNull(confirmed);
        Assert.Equal(SalesOrderStatus.Confirmed, confirmed!.OrderStatus);

        var first = await orders.CreateInvoiceFromOrderAsync(created.Id);
        Assert.True(first.Ok, first.Error);
        Assert.NotNull(first.Invoice);
        Assert.Equal(created.GrandTotal, first.Invoice!.GrandTotal);
        Assert.Equal(created.TaxTotal, first.Invoice.TaxTotal);

        var billed = await orders.GetOrderAsync(created.Id);
        Assert.NotNull(billed);
        Assert.Equal(SalesOrderStatus.Invoiced, billed!.OrderStatus);
        Assert.Equal(created.GrandTotal, billed.AmountInvoiced);

        var second = await orders.CreateInvoiceFromOrderAsync(created.Id);
        Assert.False(second.Ok);
        Assert.Contains("already fully invoiced", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Invoices.CountAsync());
    }

    [Fact]
    public async Task CreateInvoiceFromOrder_gst18_half_rupee_lines_close_the_order()
    {
        // 6.25 × 18% = 1.125. ToEven → 1.12; AwayFromZero → 1.13. Two lines differ by 0.02.
        var (orders, db) = await CreateServicesAsync();

        var created = await orders.CreateOrderAsync(new SalesOrder
        {
            CustomerId = 1,
            Lines =
            [
                new SalesOrderLine { ProductName = "Consult A", Quantity = 1, UnitPrice = 6.25m, TaxRate = 18m, SortOrder = 0 },
                new SalesOrderLine { ProductName = "Consult B", Quantity = 1, UnitPrice = 6.25m, TaxRate = 18m, SortOrder = 1 }
            ]
        });

        Assert.Equal(14.76m, created.GrandTotal);

        await orders.ConfirmAsync(created.Id);
        var first = await orders.CreateInvoiceFromOrderAsync(created.Id);
        Assert.True(first.Ok, first.Error);
        Assert.Equal(created.GrandTotal, first.Invoice!.GrandTotal);

        var billed = await orders.GetOrderAsync(created.Id);
        Assert.Equal(SalesOrderStatus.Invoiced, billed!.OrderStatus);
        Assert.Equal(1, await db.Invoices.CountAsync());
    }

    private static async Task<(SalesOrderService orders, ShaunErpDbContext db)> CreateServicesAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Acme" });
        db.CrmCustomers.Add(new Customer { Id = 1, CompanyId = 1, CompanyName = "Acme Retail" });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            CompanyName = "Acme",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ModuleKeys.Orders, ModuleKeys.Finance, ModuleKeys.Accounting, ModuleKeys.Crm
            },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        var orders = new SalesOrderService(db, tenant, registry, finance);
        return (orders, db);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null,
            string? entityId = null, string? beforeValues = null, string? afterValues = null,
            string? correlationId = null, string? ipAddress = null, string? userAgent = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }
}
