namespace Bepthaymao.Application.Menu;

public sealed record MenuCategoryDto(Guid Id, string Name, bool IsAddon, int SortOrder, bool IsActive, IReadOnlyList<Guid>? AddonIds = null);
public sealed record CategoryInput(string Name, int SortOrder, bool IsActive = true, IReadOnlyList<Guid>? AddonIds = null);

public interface ICategoryCatalog
{
    Task<IReadOnlyList<MenuCategoryDto>> ListAsync(Guid? ownerId, CancellationToken cancellationToken);
    Task<MenuCategoryDto> CreateAsync(Guid ownerId, CategoryInput input, CancellationToken cancellationToken);
    Task<MenuCategoryDto> UpdateAsync(Guid ownerId, Guid categoryId, CategoryInput input, CancellationToken cancellationToken);
    Task ReorderAsync(Guid ownerId, IReadOnlyList<Guid> orderedIds, CancellationToken cancellationToken);
    /// <summary>Xóa mềm; 409 khi còn món đang dùng, 400 với nhóm đồ ăn kèm.</summary>
    Task DeleteAsync(Guid ownerId, Guid categoryId, CancellationToken cancellationToken);
}
