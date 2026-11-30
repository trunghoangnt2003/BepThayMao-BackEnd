namespace Bepthaymao.Application.Menu;

public sealed record MenuCategoryDto(Guid Id, string Name, bool IsAddon, int SortOrder, bool IsActive);
public sealed record CategoryInput(string Name, int SortOrder, bool IsActive = true);

public interface ICategoryCatalog
{
    Task<IReadOnlyList<MenuCategoryDto>> ListAsync(Guid? ownerId, CancellationToken cancellationToken);
    Task<MenuCategoryDto> CreateAsync(Guid ownerId, CategoryInput input, CancellationToken cancellationToken);
    Task<MenuCategoryDto> UpdateAsync(Guid ownerId, Guid categoryId, CategoryInput input, CancellationToken cancellationToken);
}
