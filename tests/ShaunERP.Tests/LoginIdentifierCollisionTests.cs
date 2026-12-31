using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;
using ShaunERP.Infrastructure.Services;
using System.Security.Claims;

namespace ShaunERP.Tests;

public class LoginIdentifierCollisionTests
{
    [Fact]
    public async Task Register_rejects_username_equal_to_another_users_email()
    {
        await using var db = CreateDb();
        var auth = CreateAuth(db);

        var first = await auth.RegisterAsync(new RegisterRequest(
            "alice", "alice@acme.com", "PasswordA1", "Alice", "Admin", null));
        Assert.True(first.Success, first.Error);

        var second = await auth.RegisterAsync(new RegisterRequest(
            "alice@acme.com", "bob@acme.com", "PasswordB1", "Bob", "User", null));
        Assert.False(second.Success);
        Assert.Contains("already exists", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task CreateUser_rejects_username_equal_to_another_users_email()
    {
        await using var db = CreateDb();
        db.Companies.Add(new Company { Id = 1, Name = "Acme" });
        await db.SaveChangesAsync();

        var users = CreateUsers(db);
        var first = await users.CreateUserAsync(new CreateUserRequest(
            "jane", "jane@acme.com", "PasswordA1", "Jane", "Doe",
            null, 1, "User"));
        Assert.True(first.Ok, first.Error);

        var second = await users.CreateUserAsync(new CreateUserRequest(
            "jane@acme.com", "jane.smith@acme.com", "PasswordB1", "Jane", "Smith",
            null, 1, "User"));
        Assert.False(second.Ok);
        Assert.Contains("already exists", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task UpdateUser_rejects_email_equal_to_another_users_username()
    {
        await using var db = CreateDb();
        db.Companies.Add(new Company { Id = 1, Name = "Acme" });
        await db.SaveChangesAsync();

        var users = CreateUsers(db);
        var alice = await users.CreateUserAsync(new CreateUserRequest(
            "alice", "alice@acme.com", "PasswordA1", "Alice", "Admin",
            null, 1, "User"));
        Assert.True(alice.Ok, alice.Error);
        var bob = await users.CreateUserAsync(new CreateUserRequest(
            "bob", "bob@acme.com", "PasswordB1", "Bob", "User",
            null, 1, "User"));
        Assert.True(bob.Ok, bob.Error);

        var updated = await users.UpdateUserAsync(bob.User!.Id, new UpdateUserRequest(
            "Bob", "User", "alice", null, true, 1, "User"));
        Assert.False(updated.Ok);
        Assert.Contains("already in use", updated.Error, StringComparison.OrdinalIgnoreCase);

        var bobRow = await db.Users.SingleAsync(u => u.Username == "bob");
        Assert.Equal("bob@acme.com", bobRow.Email);
    }

    [Fact]
    public async Task Login_with_shared_key_authenticates_the_username_owner_not_the_email_owner()
    {
        await using var db = CreateDb();
        var auth = CreateAuth(db);

        db.Users.AddRange(
            new User
            {
                Username = "alice",
                Email = "alice@acme.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("alice-pass-1"),
                IsActive = true
            },
            new User
            {
                Username = "alice@acme.com",
                Email = "bob@acme.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("bob-pass-1"),
                IsActive = true
            });
        await db.SaveChangesAsync();

        var asUsername = await auth.LoginAsync(new LoginRequest("alice@acme.com", "bob-pass-1"));
        Assert.True(asUsername.Success, asUsername.Error);
        Assert.Equal("alice@acme.com", asUsername.User!.Username);

        var emailOwner = await auth.LoginAsync(new LoginRequest("alice@acme.com", "alice-pass-1"));
        Assert.False(emailOwner.Success);
    }

    [Fact]
    public async Task Failed_login_on_shared_key_locks_the_username_owner_not_the_email_owner()
    {
        await using var db = CreateDb();
        var auth = CreateAuth(db);

        db.Users.AddRange(
            new User
            {
                Username = "alice",
                Email = "alice@acme.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("alice-pass-1"),
                IsActive = true
            },
            new User
            {
                Username = "alice@acme.com",
                Email = "bob@acme.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("bob-pass-1"),
                IsActive = true
            });
        await db.SaveChangesAsync();

        for (var i = 0; i < AuthService.MaxFailedLogins; i++)
        {
            var fail = await auth.LoginAsync(new LoginRequest("alice@acme.com", "wrong"));
            Assert.False(fail.Success);
        }

        var bobLocked = await auth.LoginAsync(new LoginRequest("alice@acme.com", "bob-pass-1"));
        Assert.False(bobLocked.Success);
        Assert.Contains("locked", bobLocked.Error, StringComparison.OrdinalIgnoreCase);

        var aliceOk = await auth.LoginAsync(new LoginRequest("alice", "alice-pass-1"));
        Assert.True(aliceOk.Success, aliceOk.Error);
        Assert.Equal("alice", aliceOk.User!.Username);
    }

    private static ShaunErpDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ShaunErpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ShaunErpDbContext(options);
    }

    private static AuthService CreateAuth(ShaunErpDbContext db)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "CHANGE_ME_TO_A_LONG_RANDOM_SECRET_KEY_32CHARS",
                ["Jwt:Issuer"] = "shaunerp",
                ["Jwt:Audience"] = "shaunerp"
            })
            .Build();
        return new AuthService(db, config, new StubAuthz(), new NoopAudit());
    }

    private static UserManagementService CreateUsers(ShaunErpDbContext db)
    {
        var tenant = new TenantContext();
        tenant.Set(new TenantContextSnapshot
        {
            UserId = 99,
            CompanyId = 1,
            IsSystemAdmin = true,
            Entitlements = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModuleKeys.Users },
            Permissions = new HashSet<string>(Permissions.AdminDefaults, StringComparer.OrdinalIgnoreCase)
        });
        return new UserManagementService(db, tenant, new ModuleRegistry());
    }

    private sealed class StubAuthz : IAuthorizationContextService
    {
        public Task<TenantContextSnapshot> BuildForUserAsync(int userId, int? preferredCompanyId = null, CancellationToken ct = default)
            => Task.FromResult(new TenantContextSnapshot { UserId = userId, CompanyId = preferredCompanyId });

        public Task<TenantContextSnapshot> BuildFromPrincipalAsync(ClaimsPrincipal principal, CancellationToken ct = default)
            => Task.FromResult(new TenantContextSnapshot());

        public TenantContextSnapshot BuildFromClaims(ClaimsPrincipal principal) => new();

        public IEnumerable<Claim> ToClaims(TenantContextSnapshot snapshot, User user)
            => [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())];
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task WriteAsync(string action, int? companyId = null, int? userId = null, string? entityType = null, string? entityId = null, string? beforeValues = null, string? afterValues = null, string? correlationId = null, string? ipAddress = null, string? userAgent = null, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
