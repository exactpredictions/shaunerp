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

public class DocumentNumberUniquenessTests
{
    [Fact]
    public async Task CreateInvoice_Rejects_DuplicateTypedNumber()
    {
        var (db, finance, _) = await CreateAsync();
        await finance.CreateInvoiceAsync(Invoice("INV-1001"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => finance.CreateInvoiceAsync(Invoice("INV-1001")));
        Assert.Contains("already in use", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Invoices.CountAsync());
    }

    [Fact]
    public async Task CreateInvoice_AutoNumber_Skips_TypedSequenceHole()
    {
        var (db, finance, _) = await CreateAsync();
        await finance.CreateInvoiceAsync(Invoice("INV-1001"));

        var book = await finance.GetBillingBookAsync();
        Assert.NotNull(book);
        Assert.Equal(1001, book.NextInvoiceSequence);

        var auto = await finance.CreateInvoiceAsync(Invoice(invoiceNumber: null));
        Assert.Equal("INV-1002", auto.InvoiceNumber);
        Assert.Equal(2, await db.Invoices.Select(i => i.InvoiceNumber).Distinct().CountAsync());
    }

    [Fact]
    public async Task UpdateInvoice_Rejects_Renumbering_Draft_Onto_Existing_Number()
    {
        var (_, finance, _) = await CreateAsync();
        var first = await finance.CreateInvoiceAsync(Invoice("INV-1001"));
        var second = await finance.CreateInvoiceAsync(Invoice("INV-1002"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => finance.UpdateInvoiceAsync(second.Id, Invoice("INV-1001")));
        Assert.Contains("already in use", ex.Message, StringComparison.OrdinalIgnoreCase);

        var reloaded = await finance.GetInvoiceAsync(second.Id);
        Assert.Equal("INV-1002", reloaded!.InvoiceNumber);
        Assert.Equal("INV-1001", (await finance.GetInvoiceAsync(first.Id))!.InvoiceNumber);
    }

    [Fact]
    public async Task CreateOrder_Rejects_DuplicateTypedNumber()
    {
        var (db, _, orders) = await CreateAsync();
        await orders.CreateOrderAsync(Order("SO-1001"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => orders.CreateOrderAsync(Order("SO-1001")));
        Assert.Contains("already in use", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.SalesOrders.CountAsync());
    }

    [Fact]
    public async Task CreateOrder_AutoNumber_Skips_TypedSequenceHole()
    {
        var (db, _, orders) = await CreateAsync();
        await orders.CreateOrderAsync(Order("SO-1001"));

        var auto = await orders.CreateOrderAsync(Order(orderNumber: null));
        Assert.Equal("SO-1002", auto.OrderNumber);
        Assert.Equal(2, await db.SalesOrders.Select(o => o.OrderNumber).Distinct().CountAsync());
    }

    private static Invoice Invoice(string? invoiceNumber) => new()
    {
        InvoiceNumber = invoiceNumber ?? "",
        CustomerName = "Acme Retail",
        InvoiceDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        Lines =
        [
            new InvoiceLine { ProductName = "Consulting", Quantity = 1, UnitPrice = 1000m, TaxRate = 18m }
        ]
    };

    private static SalesOrder Order(string? orderNumber) => new()
    {
        OrderNumber = orderNumber ?? "",
        CustomerId = 10,
        OrderDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        Lines =
        [
            new SalesOrderLine { ProductName = "Annual plan", Quantity = 1, UnitPrice = 2000m, TaxRate = 18m }
        ]
    };

    private static async Task<(ShaunErpDbContext db, FinanceService finance, SalesOrderService orders)> CreateAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Shaun Infomedia OPC Pvt Ltd" });
        db.CrmCustomers.Add(new Customer
        {
            Id = 10,
            CompanyId = 1,
            CompanyName = "Acme Retail",
            AccountNumber = "CUST-ACME"
        });
        await db.SaveChangesAsync();

        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
            CompanyName = "Shaun Infomedia OPC Pvt Ltd",
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ModuleKeys.Finance, ModuleKeys.Orders, ModuleKeys.Accounting, ModuleKeys.Crm
            },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        var orders = new SalesOrderService(db, tenant, registry, finance);
        return (db, finance, orders);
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
