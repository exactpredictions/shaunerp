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

public class SalesOrderCreateTests
{
    [Fact]
    public async Task CreateOrder_ignores_client_AmountInvoiced_so_a_copied_order_can_still_be_billed()
    {
        await using var db = NewDb();
        var orders = await SeedOrdersAsync(db);

        var created = await orders.CreateOrderAsync(new SalesOrder
        {
            CustomerId = 1,
            AmountInvoiced = 1180m,
            OrderStatus = SalesOrderStatus.Invoiced,
            Discount = 0,
            Lines =
            [
                new SalesOrderLine
                {
                    ProductName = "Retainer",
                    Quantity = 1,
                    UnitPrice = 1000m,
                    TaxRate = 18m
                }
            ]
        });

        Assert.Equal(SalesOrderStatus.Draft, created.OrderStatus);
        Assert.Equal(0m, created.AmountInvoiced);
        Assert.Equal(1180m, created.GrandTotal);
        Assert.Empty(await db.Invoices.ToListAsync());

        var confirmed = await orders.ConfirmAsync(created.Id);
        Assert.NotNull(confirmed);
        Assert.Equal(SalesOrderStatus.Confirmed, confirmed!.OrderStatus);

        var (ok, error, invoice) = await orders.CreateInvoiceFromOrderAsync(created.Id);
        Assert.True(ok, error);
        Assert.NotNull(invoice);
        Assert.Equal(1180m, invoice!.GrandTotal);
        Assert.Equal(created.Id, invoice.SalesOrderId);

        var billed = await orders.GetOrderAsync(created.Id);
        Assert.NotNull(billed);
        Assert.Equal(1180m, billed!.AmountInvoiced);
        Assert.Equal(SalesOrderStatus.Invoiced, billed.OrderStatus);
    }

    [Fact]
    public async Task CreateOrder_does_not_insert_nested_invoices_from_a_copied_POST_body()
    {
        await using var db = NewDb();
        var orders = await SeedOrdersAsync(db);

        db.Invoices.Add(new Invoice
        {
            CompanyId = 1,
            CompanyMasterId = 1,
            InvoiceNumber = "INV-1001",
            CustomerId = 1,
            InvoiceStatus = InvoiceStatus.Sent,
            GrandTotal = 1180m,
            Amount = 1180m,
            InvoiceDate = DateTime.UtcNow.Date
        });
        await db.SaveChangesAsync();
        var existingInvoiceId = (await db.Invoices.SingleAsync()).Id;

        var created = await orders.CreateOrderAsync(new SalesOrder
        {
            CustomerId = 1,
            AmountInvoiced = 1180m,
            Invoices =
            [
                new Invoice
                {
                    Id = existingInvoiceId,
                    InvoiceNumber = "INV-1001",
                    CustomerId = 1,
                    InvoiceStatus = InvoiceStatus.Sent,
                    GrandTotal = 1180m,
                    Amount = 1180m,
                    AccountingVoucherId = 99
                }
            ],
            Lines =
            [
                new SalesOrderLine { ProductName = "Retainer", Quantity = 1, UnitPrice = 1000m, TaxRate = 18m }
            ]
        });

        Assert.Equal(0m, created.AmountInvoiced);
        Assert.Empty(created.Invoices);
        Assert.Equal(1, await db.Invoices.CountAsync());
        Assert.Null((await db.Invoices.SingleAsync()).SalesOrderId);
        Assert.Equal(0, await db.Invoices.CountAsync(i => i.SalesOrderId == created.Id));
    }

    private static ShaunErpDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static async Task<SalesOrderService> SeedOrdersAsync(ShaunErpDbContext db)
    {
        db.Companies.Add(new Company { Id = 1, Name = "Acme" });
        db.CrmCustomers.Add(new Customer
        {
            Id = 1,
            CompanyId = 1,
            CompanyName = "Bill To Co",
            Status = "Active"
        });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = 1,
            CompanyName = "Acme",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ModuleKeys.Orders, ModuleKeys.Finance, ModuleKeys.Accounting
            },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        return new SalesOrderService(db, tenant, registry, finance);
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
