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

public class SalesOrderCustomerLockTests
{
    [Fact]
    public async Task UpdateOrder_RejectsCustomerChange_AfterPartialInvoice()
    {
        await using var db = NewDb();
        var orders = await SeedPartiallyInvoicedOrderAsync(db, originalCustomerId: 1, otherCustomerId: 2);

        var update = CloneForUpdate(await orders.GetOrderAsync(10));
        update.CustomerId = 2;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => orders.UpdateOrderAsync(10, update));
        Assert.Contains("Customer cannot be changed", ex.Message);

        var reloaded = await orders.GetOrderAsync(10);
        Assert.Equal(1, reloaded!.CustomerId);
        Assert.Equal("Acme Ltd", reloaded.CustomerName);
    }

    [Fact]
    public async Task CreateInvoiceFromOrder_KeepsOriginalCustomer_WhenChangeIsBlocked()
    {
        await using var db = NewDb();
        var orders = await SeedPartiallyInvoicedOrderAsync(db, originalCustomerId: 1, otherCustomerId: 2);

        var update = CloneForUpdate(await orders.GetOrderAsync(10));
        update.CustomerId = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.UpdateOrderAsync(10, update));

        var (ok, error, invoice) = await orders.CreateInvoiceFromOrderAsync(10);
        Assert.True(ok, error);
        Assert.NotNull(invoice);
        Assert.Equal(1, invoice!.CustomerId);
        Assert.Equal("Acme Ltd", invoice.CustomerName);
    }

    [Fact]
    public async Task UpdateOrder_AllowsCustomerChange_BeforeAnyInvoice()
    {
        await using var db = NewDb();
        var orders = await SeedConfirmedOrderAsync(db);

        var update = CloneForUpdate(await orders.GetOrderAsync(10));
        update.CustomerId = 2;
        var saved = await orders.UpdateOrderAsync(10, update);

        Assert.NotNull(saved);
        Assert.Equal(2, saved!.CustomerId);
        Assert.Equal("Beta LLC", saved.CustomerName);
    }

    [Fact]
    public async Task UpdateOrder_AllowsSameCustomerEdits_AfterPartialInvoice()
    {
        await using var db = NewDb();
        var orders = await SeedPartiallyInvoicedOrderAsync(db, originalCustomerId: 1, otherCustomerId: 2);

        var update = CloneForUpdate(await orders.GetOrderAsync(10));
        update.Notes = "Keep bill-to; update notes";
        var saved = await orders.UpdateOrderAsync(10, update);

        Assert.NotNull(saved);
        Assert.Equal(1, saved!.CustomerId);
        Assert.Equal("Keep bill-to; update notes", saved.Notes);
    }

    private static SalesOrder CloneForUpdate(SalesOrder? order)
    {
        Assert.NotNull(order);
        return new SalesOrder
        {
            CustomerId = order.CustomerId,
            QuoteId = order.QuoteId,
            PurchaseOrderNumber = order.PurchaseOrderNumber,
            BillToAddress = order.BillToAddress,
            ShipToAddress = order.ShipToAddress,
            Salesperson = order.Salesperson,
            Notes = order.Notes,
            Terms = order.Terms,
            CurrencyCode = order.CurrencyCode,
            PaymentTerms = order.PaymentTerms,
            Discount = order.Discount,
            OrderDate = order.OrderDate,
            RequestedDeliveryDate = order.RequestedDeliveryDate,
            OrderNumber = order.OrderNumber,
            Lines = order.Lines.Select(l => new SalesOrderLine
            {
                ProductName = l.ProductName,
                Description = l.Description,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                Discount = l.Discount,
                TaxRate = l.TaxRate,
                SortOrder = l.SortOrder
            }).ToList()
        };
    }

    private static async Task<SalesOrderService> SeedPartiallyInvoicedOrderAsync(
        ShaunErpDbContext db, int originalCustomerId, int otherCustomerId)
    {
        SeedCompanyAndCustomers(db, originalCustomerId, otherCustomerId);
        db.CompanyMasters.Add(new CompanyMaster
        {
            Id = 100,
            TenantCompanyId = 1,
            Name = "Book",
            InvoiceNumberPrefix = "INV-",
            NextInvoiceSequence = 1002,
            OrderNumberPrefix = "SO-",
            NextOrderSequence = 1002
        });
        db.SalesOrders.Add(new SalesOrder
        {
            Id = 10,
            CompanyId = 1,
            OrderNumber = "SO-1001",
            CustomerId = originalCustomerId,
            CustomerName = "Acme Ltd",
            OrderDate = DateTime.UtcNow.Date,
            OrderStatus = SalesOrderStatus.PartiallyInvoiced,
            CurrencyCode = "INR",
            GrandTotal = 2000m,
            AmountInvoiced = 1000m,
            Lines =
            [
                new SalesOrderLine
                {
                    CompanyId = 1,
                    ProductName = "Retainer",
                    Quantity = 2,
                    UnitPrice = 1000m,
                    LineTotal = 2000m
                }
            ]
        });
        db.Invoices.Add(new Invoice
        {
            Id = 50,
            CompanyId = 1,
            CompanyMasterId = 100,
            SalesOrderId = 10,
            CustomerId = originalCustomerId,
            CustomerName = "Acme Ltd",
            InvoiceNumber = "INV-1001",
            InvoiceDate = DateTime.UtcNow.Date,
            InvoiceStatus = InvoiceStatus.Sent,
            GrandTotal = 1000m,
            Amount = 1000m
        });
        await db.SaveChangesAsync();
        return NewOrders(db);
    }

    private static async Task<SalesOrderService> SeedConfirmedOrderAsync(ShaunErpDbContext db)
    {
        SeedCompanyAndCustomers(db, originalCustomerId: 1, otherCustomerId: 2);
        db.CompanyMasters.Add(new CompanyMaster
        {
            Id = 100,
            TenantCompanyId = 1,
            Name = "Book",
            InvoiceNumberPrefix = "INV-",
            NextInvoiceSequence = 1001,
            OrderNumberPrefix = "SO-",
            NextOrderSequence = 1002
        });
        db.SalesOrders.Add(new SalesOrder
        {
            Id = 10,
            CompanyId = 1,
            OrderNumber = "SO-1001",
            CustomerId = 1,
            CustomerName = "Acme Ltd",
            OrderDate = DateTime.UtcNow.Date,
            OrderStatus = SalesOrderStatus.Confirmed,
            CurrencyCode = "INR",
            GrandTotal = 2000m,
            Lines =
            [
                new SalesOrderLine
                {
                    CompanyId = 1,
                    ProductName = "Retainer",
                    Quantity = 2,
                    UnitPrice = 1000m,
                    LineTotal = 2000m
                }
            ]
        });
        await db.SaveChangesAsync();
        return NewOrders(db);
    }

    private static void SeedCompanyAndCustomers(ShaunErpDbContext db, int originalCustomerId, int otherCustomerId)
    {
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        db.CrmCustomers.AddRange(
            new Customer { Id = originalCustomerId, CompanyId = 1, CompanyName = "Acme Ltd" },
            new Customer { Id = otherCustomerId, CompanyId = 1, CompanyName = "Beta LLC" });
    }

    private static ShaunErpDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static SalesOrderService NewOrders(ShaunErpDbContext db)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 1,
            CompanyId = 1,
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
        return new SalesOrderService(db, tenant, registry, finance);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null,
            string? entityId = null, string? beforeValues = null, string? afterValues = null,
            string? correlationId = null, string? ipAddress = null, string? userAgent = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }
}
