using Bepthaymao.Domain.Common;
using Bepthaymao.Domain.Menu;

namespace Bepthaymao.Domain.Tests.Menu;

public sealed class MenuCategoryTests
{
    [Fact]
    public void RenamingTheAddonCategoryPreservesItsBehaviour()
    {
        MenuCategory category = MenuCategory.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), " Đồ ăn kèm ", true, 3);
        category.Update("Món thêm", 5, true);
        Assert.Equal("Món thêm", category.Name);
        Assert.True(category.IsAddon);
        Assert.Equal(5, category.SortOrder);
        Assert.Equal("MÓN THÊM", category.NormalizedName);
        Assert.Throws<DomainRuleException>(() => category.Update("Món thêm", 5, false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Món\nkhác")]
    public void RejectsInvalidNames(string name) =>
        Assert.Throws<DomainRuleException>(() => MenuCategory.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), name, false, 0));

    [Fact]
    public void NormalizesVietnameseNamesAndRejectsInvalidSortOrder()
    {
        MenuCategory category = MenuCategory.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), "  Đồ uống  ", false, 0);
        Assert.Equal("Đồ uống", category.Name);
        Assert.Equal("ĐỒ UỐNG", category.NormalizedName);
        Assert.Throws<DomainRuleException>(() => category.Update("Hợp lệ", -1, true));
        Assert.Throws<DomainRuleException>(() => category.Update(new string('a', 61), 0, true));
    }
}
