using Bepthaymao.Application.Auth;
using Bepthaymao.Domain.Menu;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Infrastructure.Identity;

internal static class TenantAccessBootstrap
{
    internal static async Task CategoriesAsync(AppDbContext db, Guid ownerId, CancellationToken token)
    {
        (string Name, DishCategory? Legacy, bool Addon)[] categories =
            [("Xôi mặn", DishCategory.XoiMan, false), ("Xôi ngọt", DishCategory.XoiNgot, false), ("Chay", DishCategory.Chay, false), ("Đồ ăn kèm", null, true)];
        for (int i = 0; i < categories.Length; i++)
        {
            (string name, DishCategory? legacy, bool addon) = categories[i];
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO menu_categories (id, owner_id, name, normalized_name, is_addon, sort_order, is_active, legacy_category)
                VALUES ({Guid.CreateVersion7()}, {ownerId}, {name}, {name.ToUpperInvariant()}, {addon}, {i}, true, NULLIF({legacy?.ToString() ?? ""}, ''))
                ON CONFLICT DO NOTHING
                """, token);
        }
    }

    internal static async Task RolesAsync(AppDbContext db, Guid ownerId, CancellationToken token)
    {
        foreach (bool manager in new[] { true, false })
        {
            string name = manager ? "Quản lý" : "Nhân viên";
            string kind = manager ? "manager" : "employee";
            string[] permissions = PermissionCatalog.Defaults(manager);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO staff_roles (id, owner_id, name, normalized_name, default_kind, permissions)
                VALUES ({Guid.CreateVersion7()}, {ownerId}, {name}, {name.ToUpperInvariant()}, {kind}, {permissions})
                ON CONFLICT DO NOTHING
                """, token);
        }
    }
}
