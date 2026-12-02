using System.Text;
using System.Text.Json;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Domain.Menu;

/// <summary>Danh mục thuộc chuỗi; chức năng ăn kèm độc lập với tên hiển thị.</summary>
public sealed class MenuCategory
{
    private MenuCategory() { }
    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public bool IsAddon { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }
    public string? AddonIdsJson { get; private set; }
    public IReadOnlyList<Guid>? AddonIds => AddonIdsJson is null ? null : JsonSerializer.Deserialize<Guid[]>(AddonIdsJson);
    public DishCategory? LegacyCategory { get; private set; }
    /// <summary>Xóa mềm: giữ dòng để danh mục mặc định không bị tạo lại và lịch sử còn tham chiếu.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    public static MenuCategory Create(Guid id, Guid ownerId, string name, bool isAddon, int sortOrder, DishCategory? legacyCategory = null)
    {
        if (id == Guid.Empty || ownerId == Guid.Empty) throw new DomainRuleException("id", "Mã danh mục hoặc chủ chuỗi không hợp lệ.");
        MenuCategory category = new() { Id = id, OwnerId = ownerId, IsAddon = isAddon, LegacyCategory = legacyCategory };
        category.Update(name, sortOrder, true);
        return category;
    }

    public void Delete(DateTimeOffset at)
    {
        if (IsAddon) throw new DomainRuleException("category", "Không thể xóa nhóm đồ ăn kèm.");
        DeletedAt ??= at.ToUniversalTime();
        IsActive = false;
    }

    public void Update(string name, int sortOrder, bool isActive, IReadOnlyList<Guid>? addonIds = null)
    {
        string normalized = (name?.Trim() ?? "").Normalize(NormalizationForm.FormKC);
        if (normalized.Length is 0 or > 60 || normalized.Any(char.IsControl))
            throw new DomainRuleException("name", "Tên danh mục dài từ 1 đến 60 ký tự, không chứa ký tự điều khiển.");
        if (sortOrder < 0) throw new DomainRuleException("sortOrder", "Thứ tự phải từ 0 trở lên.");
        if (IsAddon && !isActive) throw new DomainRuleException("isActive", "Không thể ẩn danh mục đồ ăn kèm.");
        Name = normalized;
        NormalizedName = normalized.ToUpperInvariant();
        SortOrder = sortOrder;
        IsActive = isActive;
        AddonIdsJson = IsAddon || addonIds is null ? null : JsonSerializer.Serialize(addonIds.Distinct().ToArray());
    }

    public void SetSortOrder(int sortOrder)
    {
        if (sortOrder < 0) throw new DomainRuleException("sortOrder", "Thứ tự phải từ 0 trở lên.");
        SortOrder = sortOrder;
    }
}
