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

public class InvoiceOrderCreateGraphTests
{
    [Fact]
    public async Task CreateInvoice_DoesNotInsertNestedCustomerGraph()
    {
        await using var db = NewDb();
        await SeedAsync(db);
        var finance = NewFinance(db, companyId: 1);

        var invoice = new Invoice
        {
            CustomerId = 7,
            CustomerName = "Acme Ltd",
            Customer = new Customer
            {
                CompanyId = 2,
                CompanyName = "Injected other-tenant customer",
                TaxId = "GSTIN-OTHER"
            },
            Lines =
            [
                new InvoiceLine
                {
                    ProductName = "Widget",
                    Quantity = 1,
                    UnitPrice = 100,
                    Product = new CrmProduct
                    {
                        CompanyId = 2,
                        ProductCode = "HACK",
                        Name = "Injected product",
                        UnitPrice = 1
                    }
                }
            ]
        };

        await finance.CreateInvoiceAsync(invoice);

        Assert.Equal(1, await db.CrmCustomers.CountAsync());
        Assert.Equal("Acme Ltd", (await db.CrmCustomers.SingleAsync()).CompanyName);
        Assert.Equal(0, await db.CrmProducts.CountAsync());
        var stored = await db.Invoices.Include(i => i.Lines).SingleAsync();
        Assert.Equal(7, stored.CustomerId);
        Assert.Equal("Widget", stored.Lines.Single().ProductName);
    }

    [Fact]
    public async Task CreateOrder_DoesNotInsertNestedCustomerOrQuoteGraph()
    {
        await using var db = NewDb();
        await SeedAsync(db);
        var orders = NewOrders(db, companyId: 1);

        var order = new SalesOrder
        {
            CustomerId = 7,
            CustomerName = "Acme Ltd",
            Customer = new Customer
            {
                CompanyId = 2,
                CompanyName = "Injected other-tenant customer"
            },
            Quote = new Quote
            {
                CompanyId = 2,
                QuoteNumber = "Q-HACK",
                Subject = "Injected quote",
                QuoteStage = "Accepted"
            },
            Lines =
            [
                new SalesOrderLine
                {
                    ProductName = "Widget",
                    Quantity = 1,
                    UnitPrice = 100,
                    Product = new CrmProduct
                    {
                        CompanyId = 2,
                        ProductCode = "HACK",
                        Name = "Injected product"
                    }
                }
            ]
        };

        await orders.CreateOrderAsync(order);

        Assert.Equal(1, await db.CrmCustomers.CountAsync());
        Assert.Equal(0, await db.Quotes.CountAsync());
        Assert.Equal(0, await db.CrmProducts.CountAsync());
        var stored = await db.SalesOrders.Include(o => o.Lines).SingleAsync();
        Assert.Equal(7, stored.CustomerId);
        Assert.Null(stored.QuoteId);
    }

    private static ShaunErpDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static async Task SeedAsync(ShaunErpDbContext db)
    {
        db.Companies.AddRange(new Company { Id = 1, Name = "Tenant one" }, new Company { Id = 2, Name = "Tenant two" });
        db.CompanyMasters.Add(new CompanyMaster
        {
            Id = 10,
            TenantCompanyId = 1,
            Name = "Book A",
            InvoiceNumberPrefix = "INV-",
            NextInvoiceSequence = 1001,
            OrderNumberPrefix = "SO-",
            NextOrderSequence = 1001,
            Currency = "USD"
        });
        db.CrmCustomers.Add(new Customer { Id = 7, CompanyId = 1, CompanyName = "Acme Ltd" });
        await db.SaveChangesAsync();
    }

    private static FinanceService NewFinance(ShaunErpDbContext db, int companyId)
    {
        var tenant = Tenant(companyId);
        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        return new FinanceService(db, tenant, registry, posting, accounting);
    }

    private static SalesOrderService NewOrders(ShaunErpDbContext db, int companyId)
    {
        var tenant = Tenant(companyId);
        var registry = new ModuleRegistry();
        var finance = NewFinance(db, companyId);
        return new SalesOrderService(db, tenant, registry, finance);
    }

    private static TenantContext Tenant(int companyId)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = companyId,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ModuleKeys.Finance, ModuleKeys.Orders, ModuleKeys.Crm, ModuleKeys.Accounting
            },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });
        return tenant;
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null,
            string? entityId = null, string? beforeValues = null, string? afterValues = null,
            string? correlationId = null, string? ipAddress = null, string? userAgent = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }
}
