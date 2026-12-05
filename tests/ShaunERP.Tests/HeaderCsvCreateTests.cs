using Microsoft.EntityFrameworkCore;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Finance;
using ShaunERP.Core.Identity;
using ShaunERP.Core.ImportExport;
using ShaunERP.Core.Platform;
using ShaunERP.Core.Sales;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class HeaderCsvCreateTests
{
    [Fact]
    public async Task Invoice_header_csv_create_keeps_draft_total_and_cannot_be_sent_without_lines()
    {
        var (db, finance, invoices) = await CreateInvoiceHarnessAsync();

        var parsed = CsvParser.Parse("""
            InvoiceNumber,CustomerAccountNumber,InvoiceDate,DueDate,CurrencyCode,PaymentTerms,Notes,GrandTotal
            SAMPLE-INV-001,SAMPLE-CUST-001,2026-04-01,2026-04-30,INR,Net 30,SAMPLE header import,1180.00
            """);
        var preview = await invoices.PreviewAsync(parsed, companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await invoices.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var invoice = await db.Invoices.Include(i => i.Lines).SingleAsync();
        Assert.Equal("SAMPLE-INV-001", invoice.InvoiceNumber);
        Assert.Equal(InvoiceStatus.Draft, invoice.InvoiceStatus);
        Assert.Empty(invoice.Lines);
        Assert.Equal(1180.00m, invoice.GrandTotal);

        var sent = await Assert.ThrowsAsync<InvalidOperationException>(() => finance.MarkSentAsync(invoice.Id));
        Assert.Contains("invoice line", sent.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(InvoiceStatus.Draft, (await db.Invoices.SingleAsync()).InvoiceStatus);
    }

    [Fact]
    public async Task Sales_order_header_csv_create_keeps_draft_total_and_cannot_be_confirmed_without_lines()
    {
        var (db, orders, importer) = await CreateOrderHarnessAsync();

        var parsed = CsvParser.Parse("""
            OrderNumber,CustomerAccountNumber,OrderDate,CurrencyCode,PaymentTerms,Notes,GrandTotal
            SAMPLE-SO-001,SAMPLE-CUST-001,2026-04-01,INR,Net 30,SAMPLE order header,2000.00
            """);
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(preview.CanApply);
        Assert.Equal("Create", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Created);

        var order = await db.SalesOrders.Include(o => o.Lines).SingleAsync();
        Assert.Equal("SAMPLE-SO-001", order.OrderNumber);
        Assert.Equal(SalesOrderStatus.Draft, order.OrderStatus);
        Assert.Empty(order.Lines);
        Assert.Equal(2000.00m, order.GrandTotal);

        var confirmed = await Assert.ThrowsAsync<InvalidOperationException>(() => orders.ConfirmAsync(order.Id));
        Assert.Contains("line item", confirmed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SalesOrderStatus.Draft, (await db.SalesOrders.SingleAsync()).OrderStatus);
    }

    private static async Task<(ShaunErpDbContext db, FinanceService finance, InvoicesCsvImporter invoices)> CreateInvoiceHarnessAsync()
    {
        var (db, tenant, finance, _) = await CreateServicesAsync();
        return (db, finance, new InvoicesCsvImporter(db, finance));
    }

    private static async Task<(ShaunErpDbContext db, SalesOrderService orders, SalesOrdersCsvImporter importer)> CreateOrderHarnessAsync()
    {
        var (db, _, finance, orders) = await CreateServicesAsync();
        return (db, orders, new SalesOrdersCsvImporter(db, orders));
    }

    private static async Task<(ShaunErpDbContext db, TenantContext tenant, FinanceService finance, SalesOrderService orders)> CreateServicesAsync()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "Shaun Infomedia OPC Pvt Ltd" });
        db.CrmCustomers.Add(new Customer
        {
            Id = 1,
            CompanyId = 1,
            CompanyName = "SAMPLE Acme India Pvt Ltd",
            AccountNumber = "SAMPLE-CUST-001"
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
                ModuleKeys.Accounting, ModuleKeys.Finance, ModuleKeys.Orders
            },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });

        var registry = new ModuleRegistry();
        var audit = new NoopAudit();
        var posting = new AccountingPostingService(db, tenant, registry, audit);
        var accounting = new AccountingService(db, tenant, registry, posting, audit);
        var finance = new FinanceService(db, tenant, registry, posting, accounting);
        var orders = new SalesOrderService(db, tenant, registry, finance);
        return (db, tenant, finance, orders);
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
