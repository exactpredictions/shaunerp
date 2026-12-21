using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShaunERP.Core.Crm;
using ShaunERP.Core.Identity;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services.Identity;

namespace ShaunERP.Tests;

public class IdentityImportAmbiguousAttachTests
{
    private readonly IPhoneNormalizer _phones = new PhoneNormalizer();
    private readonly IEmailNormalizer _emails = new EmailNormalizer();

    [Fact]
    public async Task Consultation_import_does_not_attach_ambiguous_family_phone_to_enrolled_sibling()
    {
        await using var db = CreateDb();
        var ravi = await SeedPartyAsync(db, 1, "Ravi", "Kumar", "9876543210", "ravi@example.com");
        var program = new TrainingProgram
        {
            CompanyId = 1,
            Name = "Vedanta 101",
            CreatedDate = DateTime.UtcNow,
            Status = "Active"
        };
        db.TrainingPrograms.Add(program);
        await db.SaveChangesAsync();
        db.CourseEnrollments.Add(new CourseEnrollment
        {
            CompanyId = 1,
            PartyId = ravi.Id,
            ProgramId = program.Id,
            EnrollmentStatus = EnrollmentStatuses.Active,
            CreatedDate = DateTime.UtcNow,
            Status = "Active"
        });
        await db.SaveChangesAsync();

        var path = Path.Combine(Path.GetTempPath(), $"consult-import-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("consultations");
                ws.Cell(1, 1).Value = "source_dataset";
                ws.Cell(1, 2).Value = "source_id";
                ws.Cell(1, 3).Value = "name";
                ws.Cell(1, 4).Value = "phone";
                ws.Cell(1, 5).Value = "email";
                ws.Cell(2, 1).Value = "historical";
                ws.Cell(2, 2).Value = "priya-1";
                ws.Cell(2, 3).Value = "Priya Kumar";
                ws.Cell(2, 4).Value = "9876543210";
                ws.Cell(2, 5).Value = "priya@example.com";
                wb.SaveAs(path);
            }

            var importer = CreateConsultationImporter(db, companyId: 1);
            var report = await importer.ImportAsync(new ConsultationImportOptions
            {
                CompanyId = 1,
                FilePath = path
            });

            Assert.True(report.Success, string.Join("; ", report.Messages));
            Assert.Equal(1, report.EngagementsCreated);
            Assert.True(report.NewPartiesCreated >= 1);
            Assert.True(report.ReviewQueued >= 1);
            Assert.Equal(1, await db.ImportMatchReviews.CountAsync(r => r.CompanyId == 1 && r.ReviewStatus == "Pending"));

            var engagement = await db.ConsultationEngagements.SingleAsync();
            Assert.NotEqual(ravi.Id, engagement.PartyId);

            var priya = await db.Parties.Include(p => p.Person).SingleAsync(p => p.Id == engagement.PartyId);
            Assert.Equal("Priya", priya.Person!.FirstName);
            Assert.Equal(2, await db.Parties.CountAsync(p => p.CompanyId == 1));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static ShaunErpDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var db = new ShaunErpDbContext(options);
        db.Companies.Add(new Company { Id = 1, Name = "A" });
        db.SaveChanges();
        return db;
    }

    private IdentityMatchService CreateMatch(ShaunErpDbContext db) =>
        new(db, _phones, _emails);

    private PartyIdentityService CreateParties(ShaunErpDbContext db) =>
        new(db, CreateMatch(db), _phones, _emails);

    private ConsultationImportService CreateConsultationImporter(ShaunErpDbContext db, int companyId)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 10,
            CompanyId = companyId
        });
        return new ConsultationImportService(
            db,
            CreateParties(db),
            CreateMatch(db),
            _phones,
            _emails,
            tenant,
            NullLogger<ConsultationImportService>.Instance);
    }

    private async Task<Party> SeedPartyAsync(
        ShaunErpDbContext db,
        int companyId,
        string first,
        string last,
        string? phone,
        string? email)
    {
        var result = await CreateParties(db).EnsurePersonPartyAsync(new EnsurePartyRequest
        {
            CompanyId = companyId,
            FirstName = first,
            LastName = last,
            Phone = phone,
            Mobile = phone,
            Email = email,
            CreateReviewOnAmbiguous = false
        });
        return await db.Parties.Include(p => p.Person).SingleAsync(p => p.Id == result.PartyId);
    }
}
