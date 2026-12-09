using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Projects;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Services.ImportExport;
using ShaunERP.Infrastructure.Services.ImportExport.Importers;

namespace ShaunERP.Tests;

public class ProjectCsvImportTests
{
    [Fact]
    public async Task ProjectCsvUpdate_KeepsStatusCustomerAndBilling_WhenOptionalCellsAreBlank()
    {
        await using var db = NewDb();
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        db.CrmCustomers.Add(new Customer
        {
            Id = 9,
            CompanyId = 1,
            CompanyName = "Acme India Pvt Ltd",
            AccountNumber = "CUST-001"
        });
        db.Projects.Add(new Project
        {
            Id = 3,
            CompanyId = 1,
            ProjectCode = "PRJ-100",
            Name = "Website rebuild",
            CustomerId = 9,
            CustomerName = "Acme India Pvt Ltd",
            ProjectStatus = ProjectStatus.Active,
            HealthStatus = ProjectHealthStatus.AtRisk,
            Priority = ProjectPriority.High,
            BillingType = ProjectBillingType.FixedPrice,
            PlannedStartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            PlannedEndDate = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc),
            Budget = 250000,
            CurrencyCode = "INR",
            Notes = "Keep me"
        });
        await db.SaveChangesAsync();

        var importer = new ProjectsCsvImporter(db);
        var csv = CsvParser.ToCsv(
            ["ProjectCode", "Name", "CustomerName", "ProjectStatus", "HealthStatus", "BillingType", "Priority", "PlannedStartDate", "PlannedEndDate", "Budget", "Notes"],
            [["PRJ-100", "Website rebuild renamed", "", "", "", "", "", "", "", "260000", ""]]);
        var parsed = CsvParser.Parse(csv);
        Assert.True(parsed.Success, string.Join("; ", parsed.ParseErrors));
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(
            preview.CanApply,
            $"headers={string.Join('|', preview.HeaderErrors)}; rows={preview.Rows.Count}; errors={string.Join("; ", preview.Rows.SelectMany(r => r.Errors))}");
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success);
        Assert.Equal(1, result.Updated);

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == 3);
        Assert.Equal("Website rebuild renamed", project.Name);
        Assert.Equal(9, project.CustomerId);
        Assert.Equal("Acme India Pvt Ltd", project.CustomerName);
        Assert.Equal(ProjectStatus.Active, project.ProjectStatus);
        Assert.Equal(ProjectHealthStatus.AtRisk, project.HealthStatus);
        Assert.Equal(ProjectPriority.High, project.Priority);
        Assert.Equal(ProjectBillingType.FixedPrice, project.BillingType);
        Assert.Equal(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), project.PlannedStartDate);
        Assert.Equal(new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc), project.PlannedEndDate);
        Assert.Equal(260000m, project.Budget);
        Assert.Equal("Keep me", project.Notes);
    }

    [Fact]
    public async Task ProjectTaskCsvUpdate_KeepsCompletedNonBillableAssignment_WhenOptionalCellsAreBlank()
    {
        await using var db = NewDb();
        db.Companies.Add(new Company { Id = 1, Name = "Tenant" });
        db.Users.Add(new User
        {
            Id = 10,
            Username = "owner",
            Email = "owner@example.com",
            FirstName = "Pat",
            LastName = "Owner",
            PasswordHash = "x"
        });
        db.CompanyUsers.Add(new CompanyUser { Id = 1, UserId = 10, CompanyId = 1 });
        db.Projects.Add(new Project
        {
            Id = 3,
            CompanyId = 1,
            ProjectCode = "PRJ-100",
            Name = "Website rebuild",
            ProjectStatus = ProjectStatus.Active
        });
        db.ProjectTasks.Add(new ProjectTask
        {
            Id = 21,
            CompanyId = 1,
            ProjectId = 3,
            TaskNumber = "TASK-001",
            Name = "Kickoff",
            AssigneeUserId = 10,
            TaskStatus = ProjectTaskStatus.Completed,
            Priority = ProjectPriority.High,
            IsBillable = false,
            CompletedDate = new DateTime(2026, 4, 12, 0, 0, 0, DateTimeKind.Utc),
            ProgressPercent = 100,
            EstimatedHours = 8,
            StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            DueDate = new DateTime(2026, 4, 10, 0, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        var importer = new ProjectTasksCsvImporter(db);
        var csv = CsvParser.ToCsv(
            ["ProjectCode", "TaskNumber", "Name", "AssigneeEmail", "TaskStatus", "Priority", "IsBillable", "StartDate", "DueDate", "EstimatedHours"],
            [["PRJ-100", "TASK-001", "Kickoff renamed", "", "", "", "", "", "", ""]]);
        var parsed = CsvParser.Parse(csv);
        Assert.True(parsed.Success, string.Join("; ", parsed.ParseErrors));
        var preview = await importer.PreviewAsync(parsed, companyId: 1);
        Assert.True(
            preview.CanApply,
            $"headers={string.Join('|', preview.HeaderErrors)}; rows={preview.Rows.Count}; errors={string.Join("; ", preview.Rows.SelectMany(r => r.Errors))}");
        Assert.Equal("Update", preview.Rows[0].Action);

        var result = await importer.ApplyAsync(preview, companyId: 1);
        Assert.True(result.Success, string.Join("; ", result.Messages));
        Assert.Equal(1, result.Updated);

        var task = await db.ProjectTasks.AsNoTracking().SingleAsync(t => t.Id == 21);
        Assert.Equal("Kickoff renamed", task.Name);
        Assert.Equal(10, task.AssigneeUserId);
        Assert.Equal(ProjectTaskStatus.Completed, task.TaskStatus);
        Assert.Equal(ProjectPriority.High, task.Priority);
        Assert.False(task.IsBillable);
        Assert.Equal(8m, task.EstimatedHours);
        Assert.Equal(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), task.StartDate);
        Assert.Equal(new DateTime(2026, 4, 10, 0, 0, 0, DateTimeKind.Utc), task.DueDate);
        Assert.NotNull(task.CompletedDate);
        Assert.Equal(100, task.ProgressPercent);
    }

    private static ShaunErpDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
}
