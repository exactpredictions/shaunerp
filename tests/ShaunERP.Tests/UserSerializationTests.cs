using System.Text.Json;
using ShaunERP.Core.Identity;
using ShaunERP.Core.Projects;

namespace ShaunERP.Tests;

public class UserSerializationTests
{
    private static readonly JsonSerializerOptions ApiJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void User_json_omits_password_hash()
    {
        var user = new User
        {
            Id = 10,
            Username = "one",
            Email = "one@example.com",
            FirstName = "One",
            LastName = "User",
            PasswordHash = "$2a$11$secret-hash-must-not-leak"
        };

        var json = JsonSerializer.Serialize(user, ApiJson);

        Assert.Contains("\"username\":\"one\"", json);
        Assert.DoesNotContain("passwordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-hash-must-not-leak", json);
        Assert.Equal("$2a$11$secret-hash-must-not-leak", user.PasswordHash);
    }

    [Fact]
    public void Timesheet_with_included_user_json_omits_password_hash()
    {
        var timesheet = new ProjectTimesheet
        {
            Id = 3,
            ProjectId = 1,
            UserId = 10,
            Hours = 2,
            User = new User
            {
                Id = 10,
                Username = "one",
                FirstName = "One",
                LastName = "User",
                PasswordHash = "$2a$11$secret-hash-must-not-leak"
            }
        };

        var json = JsonSerializer.Serialize(timesheet, ApiJson);

        Assert.Contains("\"username\":\"one\"", json);
        Assert.DoesNotContain("passwordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-hash-must-not-leak", json);
    }
}
