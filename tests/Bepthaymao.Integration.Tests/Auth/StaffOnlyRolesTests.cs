using Bepthaymao.Api.Security;
using Bepthaymao.Application.Auth;
using Bepthaymao.Integration.Tests.Infrastructure;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Bepthaymao.Integration.Tests.Auth;

/// <summary>ADR-0017: khách không có tài khoản; chỉ nhân sự (Owner, BranchManager) có role đăng nhập.</summary>
[Collection(SharedInfrastructure.Name)]
public sealed class StaffOnlyRolesTests(InfrastructureFixture infrastructure)
{
    [Fact]
    public async Task MigratedDatabaseSeedsOnlyStaffRoles()
    {
        await using ApiFactory factory = new(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = await infrastructure.CreateDatabaseAsync(),
        });
        using IServiceScope scope = factory.Services.CreateSystemScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);

        List<string?> roles = await db.Roles.OrderBy(role => role.Name).Select(role => role.Name)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["BranchManager", "BranchStaff", "Owner"], roles);
    }

    [Fact]
    public void UserRoleHasOnlyStaffValues() =>
        Assert.Equal([UserRole.Owner, UserRole.BranchManager, UserRole.BranchStaff], Enum.GetValues<UserRole>());
}
