using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Menu;
using Bepthaymao.Domain.Menu;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bepthaymao.Infrastructure.Persistence.Menu;

internal sealed class CategoryCatalog(AppDbContext db, TimeProvider clock) : ICategoryCatalog
{
    public async Task<IReadOnlyList<MenuCategoryDto>> ListAsync(Guid? ownerId, CancellationToken cancellationToken)
    {
        if (ownerId is { } owner) await Identity.TenantAccessBootstrap.CategoriesAsync(db, owner, cancellationToken);
        return await db.MenuCategories.AsNoTracking().Where(category => ownerId == null ? category.IsActive : category.OwnerId == ownerId)
            .OrderBy(category => category.SortOrder).ThenBy(category => category.Name)
            .Select(category => new MenuCategoryDto(category.Id, category.Name, category.IsAddon, category.SortOrder, category.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<MenuCategoryDto> CreateAsync(Guid ownerId, CategoryInput input, CancellationToken cancellationToken)
    {
        await Identity.TenantAccessBootstrap.CategoriesAsync(db, ownerId, cancellationToken);
        MenuCategory category = MenuCategory.Create(Guid.CreateVersion7(), ownerId, input.Name, false, input.SortOrder);
        category.Update(input.Name, input.SortOrder, input.IsActive);
        db.MenuCategories.Add(category);
        await SaveAsync(cancellationToken);
        return ToDto(category);
    }

    public async Task<MenuCategoryDto> UpdateAsync(Guid ownerId, Guid categoryId, CategoryInput input, CancellationToken cancellationToken)
    {
        MenuCategory category = await db.MenuCategories.FirstOrDefaultAsync(value => value.Id == categoryId && value.OwnerId == ownerId, cancellationToken)
            ?? throw new NotFoundException();
        category.Update(input.Name, input.SortOrder, input.IsActive);
        await SaveAsync(cancellationToken);
        return ToDto(category);
    }

    public async Task DeleteAsync(Guid ownerId, Guid categoryId, CancellationToken cancellationToken)
    {
        MenuCategory category = await db.MenuCategories.FirstOrDefaultAsync(value => value.Id == categoryId && value.OwnerId == ownerId, cancellationToken)
            ?? throw new NotFoundException();
        int dishes = await db.Dishes.CountAsync(dish => dish.OwnerId == ownerId && dish.CategoryId == categoryId && dish.DeletedAt == null, cancellationToken);
        if (dishes > 0)
            throw new ConflictException("category", $"Danh mục còn {dishes} món. Chuyển món sang danh mục khác trước khi xóa.");
        category.Delete(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw new ConflictException("name", "Danh mục này đã tồn tại trong chuỗi."); }
    }

    internal static MenuCategoryDto ToDto(MenuCategory category) => new(category.Id, category.Name, category.IsAddon, category.SortOrder, category.IsActive);
}
