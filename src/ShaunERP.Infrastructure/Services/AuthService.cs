using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Platform;
using ShaunERP.Infrastructure.Persistence;
using ShaunERP.Infrastructure.Platform;

namespace ShaunERP.Infrastructure.Services;

public record AuthResult(bool Success, string? Token, DateTime? ExpiresAt, string? Error, UserDto? User, int? CompanyId, string? CompanyName);

public record UserDto(int Id, string Username, string Email, string FirstName, string LastName, bool IsSystemAdmin, bool MustChangePassword = false);

public record RegisterRequest(string Username, string Email, string Password, string FirstName, string LastName, string? CompanyName);

public record LoginRequest(string UsernameOrEmail, string Password, int? CompanyId = null);

public interface IAuthService
{
    Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken ct = default);
    Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<(bool Ok, string? Error)> ChangePasswordAsync(int userId, string currentPassword, string newPassword, CancellationToken ct = default);
}

public class AuthService : IAuthService
{
    private readonly ShaunErpDbContext _db;
    private readonly IConfiguration _config;
    private readonly IAuthorizationContextService _authz;
    private readonly IAuditService _audit;

    public AuthService(
        ShaunErpDbContext db,
        IConfiguration config,
        IAuthorizationContextService authz,
        IAuditService audit)
    {
        _db = db;
        _config = config;
        _authz = authz;
        _audit = audit;
    }

    public async Task<AuthResult> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var username = request.Username.Trim();
        var email = request.Email.Trim().ToLowerInvariant();
        if (await LoginKeyTakenAsync(username, email, exceptUserId: null, ct))
        {
            return new AuthResult(false, null, null, "Username or email already exists.", null, null, null);
        }

        var user = new User
        {
            Username = username,
            Email = email,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            IsActive = true,
            IsSystemAdmin = !await _db.Users.AnyAsync(ct)
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);

        int? companyId = null;
        string? companyName = null;
        if (!string.IsNullOrWhiteSpace(request.CompanyName))
        {
            var company = new Company { Name = request.CompanyName.Trim() };
            _db.Companies.Add(company);
            await _db.SaveChangesAsync(ct);
            companyId = company.Id;
            companyName = company.Name;

            _db.CompanyUsers.Add(new CompanyUser { UserId = user.Id, CompanyId = company.Id });
            _db.CompanyModules.AddRange(
                CreateModule(company.Id, ModuleKeys.Crm, "CRM"),
                CreateModule(company.Id, ModuleKeys.Finance, "Finance"),
                CreateModule(company.Id, ModuleKeys.Orders, "Sales Orders"),
                CreateModule(company.Id, ModuleKeys.Accounting, "Accounting"),
                CreateModule(company.Id, ModuleKeys.Hrms, "HRMS"),
                CreateModule(company.Id, ModuleKeys.Projects, "Projects"),
                CreateModule(company.Id, ModuleKeys.Users, "Users"));
            await _db.SaveChangesAsync(ct);

            var adminRole = await _db.Roles.FirstOrDefaultAsync(r => r.Name == "Admin" && r.CompanyId == null, ct);
            if (adminRole is not null)
            {
                var companyUser = await _db.CompanyUsers.FirstAsync(cu => cu.UserId == user.Id && cu.CompanyId == company.Id, ct);
                _db.UserRoles.Add(new UserRole { CompanyUserId = companyUser.Id, RoleId = adminRole.Id });
                await _db.SaveChangesAsync(ct);
            }
        }

        return await IssueTokenAsync(user, companyId, ct);
    }

    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public async Task<AuthResult> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var key = request.UsernameOrEmail.Trim().ToLowerInvariant();
        var matches = await _db.Users
            .Where(u => u.Username.ToLower() == key || u.Email.ToLower() == key)
            .ToListAsync(ct);
        // Username wins when one user's username equals another's email (login accepts either).
        var user = matches.FirstOrDefault(u => u.Username.ToLower() == key)
            ?? matches.FirstOrDefault();

        if (user is null || !user.IsActive)
        {
            return new AuthResult(false, null, null, "Invalid credentials.", null, null, null);
        }

        if (user.LockoutEnd is { } until && until > DateTime.UtcNow)
        {
            return new AuthResult(false, null, null, "Account is locked. Try again later.", null, null, null);
        }

        if (!BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedLogins)
            {
                user.LockoutEnd = DateTime.UtcNow.Add(LockoutDuration);
                user.FailedLoginCount = 0;
                await _db.SaveChangesAsync(ct);
                await _audit.WriteAsync(
                    "auth.lockout",
                    userId: user.Id,
                    entityType: "User",
                    entityId: user.Id.ToString(),
                    ct: ct);
                return new AuthResult(false, null, null, "Account is locked. Try again later.", null, null, null);
            }

            await _db.SaveChangesAsync(ct);
            return new AuthResult(false, null, null, "Invalid credentials.", null, null, null);
        }

        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        await _db.SaveChangesAsync(ct);

        var result = await IssueTokenAsync(user, request.CompanyId, ct);
        if (result.Success)
        {
            await _audit.WriteAsync(
                "auth.login",
                companyId: result.CompanyId,
                userId: user.Id,
                entityType: "User",
                entityId: user.Id.ToString(),
                ct: ct);
        }

        return result;
    }

    public async Task<(bool Ok, string? Error)> ChangePasswordAsync(
        int userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            return (false, "Password must be at least 8 characters.");
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !user.IsActive)
        {
            return (false, "User not found.");
        }

        if (!BCrypt.Net.BCrypt.Verify(currentPassword, user.PasswordHash))
        {
            return (false, "Current password is incorrect.");
        }

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        user.MustChangePassword = false;
        user.UpdatedDate = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "auth.password_change",
            userId: user.Id,
            entityType: "User",
            entityId: user.Id.ToString(),
            ct: ct);

        return (true, null);
    }

    private async Task<AuthResult> IssueTokenAsync(User user, int? preferredCompanyId, CancellationToken ct)
    {
        var snapshot = await _authz.BuildForUserAsync(user.Id, preferredCompanyId, ct);
        var jwt = _config.GetSection("Jwt");
        var key = jwt["Key"] ?? throw new InvalidOperationException("Jwt:Key is missing.");
        var issuer = jwt["Issuer"] ?? "shaunerp";
        var audience = jwt["Audience"] ?? "shaunerp";
        var expires = DateTime.UtcNow.AddHours(12);

        var claims = _authz.ToClaims(snapshot, user).ToList();
        claims.Add(new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()));
        claims.Add(new Claim(JwtRegisteredClaimNames.UniqueName, user.Username));
        if (user.MustChangePassword)
        {
            claims.Add(new Claim("must_change_password", "true"));
        }

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expires,
            signingCredentials: credentials);

        var encoded = new JwtSecurityTokenHandler().WriteToken(token);

        _db.Sessions.Add(new Session
        {
            UserId = user.Id,
            CompanyId = snapshot.CompanyId,
            Token = encoded,
            ExpiryDate = expires,
            IsActive = true
        });
        await _db.SaveChangesAsync(ct);

        var dto = new UserDto(user.Id, user.Username, user.Email, user.FirstName, user.LastName, user.IsSystemAdmin, user.MustChangePassword);
        return new AuthResult(true, encoded, expires, null, dto, snapshot.CompanyId, snapshot.CompanyName);
    }

    private Task<bool> LoginKeyTakenAsync(string username, string email, int? exceptUserId, CancellationToken ct)
    {
        var usernameKey = username.Trim().ToLowerInvariant();
        var emailKey = email.Trim().ToLowerInvariant();
        return _db.Users.AnyAsync(u =>
            (exceptUserId == null || u.Id != exceptUserId) &&
            (u.Username.ToLower() == usernameKey || u.Email.ToLower() == usernameKey
             || u.Username.ToLower() == emailKey || u.Email.ToLower() == emailKey), ct);
    }

    private static CompanyModule CreateModule(int companyId, string key, string name) => new()
    {
        CompanyId = companyId,
        ModuleKey = key,
        ModuleName = name,
        IsEnabled = true
    };
}
