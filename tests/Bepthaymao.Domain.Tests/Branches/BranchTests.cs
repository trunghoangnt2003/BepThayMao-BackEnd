using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Domain.Tests.Branches;

public sealed class BranchTests
{
    [Theory]
    [InlineData("0901 234 567", "0901234567")]
    [InlineData("0901.234.567", "0901234567")]
    [InlineData("+84901234567", "+84901234567")]
    public void CreatesNormalizedBranchAndPreservesUtc(string phone, string expected)
    {
        Branch branch = Create(phone: phone);
        Assert.Equal(expected, branch.Phone);
        Assert.Equal("Mẫu", branch.Name);
        Assert.Equal(TimeSpan.Zero, branch.CreatedAt.Offset);
        Assert.False(branch.ApplyOwnerDetails(Details("Mẫu", "Địa chỉ", expected)));
        Assert.True(branch.ApplyOwnerDetails(Details("Đổi tên", "Địa chỉ", expected) with { IsActive = false }));
        Assert.False(branch.IsActive);
    }

    [Theory]
    [InlineData("", "Địa chỉ", "0901234567", "name")]
    [InlineData("  ", "Địa chỉ", "0901234567", "name")]
    [InlineData("Mẫu", "", "0901234567", "address")]
    [InlineData("Mẫu", "Địa chỉ", "12345", "phone")]
    [InlineData("Mẫu", "Địa chỉ", "09012345678901", "phone")]
    public void RejectsInvalidDetails(string name, string address, string phone, string rule)
    {
        DomainRuleException error = Assert.Throws<DomainRuleException>(() => Create(name, address, phone));
        Assert.Equal(rule, error.Rule);
    }

    [Fact]
    public void RejectsEmptyIdLongFieldsAndInvalidHours()
    {
        Assert.Equal("id", Assert.Throws<DomainRuleException>(() => Branch.Create(Guid.Empty, Guid.CreateVersion7(), Details(), DateTimeOffset.UtcNow)).Rule);
        Assert.Equal("name", Assert.Throws<DomainRuleException>(() => Create(name: new string('a', 201))).Rule);
        Assert.Equal("address", Assert.Throws<DomainRuleException>(() => Create(address: new string('a', 501))).Rule);
        Branch branch = Create();
        Assert.Equal("openTime", Assert.Throws<DomainRuleException>(() => branch.ApplyOwnerDetails(Details() with { OpenTime = new(21, 30), CloseTime = new(6, 0) })).Rule);
        Assert.Equal("openTime", Assert.Throws<DomainRuleException>(() => branch.ApplyOwnerDetails(Details() with { CloseTime = new(6, 0) })).Rule);
        Assert.Equal(new TimeOnly(6, 0), branch.OpenTime);
    }

    [Theory]
    [InlineData(90.0001, 106, "lat")]
    [InlineData(10, -180.0001, "lng")]
    [InlineData(double.NaN, 106, "lat")]
    [InlineData(10, double.PositiveInfinity, "lng")]
    public void RejectsInvalidCoordinates(double lat, double lng, string rule)
    {
        Assert.Equal(rule, Assert.Throws<DomainRuleException>(() => CreateWith(Details() with { Lat = lat, Lng = lng })).Rule);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public void RejectsInvalidAbandonedThreshold(int threshold)
    {
        Assert.Equal("abandonedThresholdMinutes", Assert.Throws<DomainRuleException>(() => CreateWith(Details() with { AbandonedThresholdMinutes = threshold })).Rule);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1440)]
    public void AcceptsThresholdBoundaryAndUnchangedSettings(int threshold)
    {
        BranchDetails details = Details() with { AbandonedThresholdMinutes = threshold };
        Branch branch = CreateWith(details);
        Assert.False(branch.ApplyOwnerDetails(details));
    }

    [Fact]
    public void TelegramLinkLifecycleKeepsStatusConsistent()
    {
        Branch branch = CreateWith(Details());
        Assert.Null(branch.TelegramChatId);
        Assert.Null(branch.TelegramStatus);

        Assert.Equal("telegramChatId", Assert.Throws<DomainRuleException>(() => branch.LinkTelegram(0, "x")).Rule);
        branch.LinkTelegram(-1001234567890L, "  Bếp A  ");
        Assert.Equal((-1001234567890L, "Bếp A", TelegramConnectionStatus.Connected), (branch.TelegramChatId, branch.TelegramChatTitle, branch.TelegramStatus));

        branch.MarkTelegramError("Bot đã bị xóa khỏi group.");
        Assert.Equal((TelegramConnectionStatus.Error, "Bot đã bị xóa khỏi group."), (branch.TelegramStatus, branch.TelegramLastError));
        branch.MarkTelegramConnected();
        Assert.Equal((TelegramConnectionStatus.Connected, (string?)null), (branch.TelegramStatus, branch.TelegramLastError));

        branch.MigrateTelegramChat(-1007777777777L);
        Assert.Equal(-1007777777777L, branch.TelegramChatId);

        branch.UnlinkTelegram();
        Assert.Equal((null, null, null), (branch.TelegramChatId, branch.TelegramChatTitle, branch.TelegramStatus));
        branch.MarkTelegramError("bỏ qua khi chưa liên kết");
        Assert.Null(branch.TelegramStatus);
    }

    [Fact]
    public void OwnerDetailsNeverTouchTelegramLink()
    {
        Branch branch = CreateWith(Details());
        branch.LinkTelegram(-1001234567890L, "Bếp A");

        branch.ApplyOwnerDetails(Details() with { Name = "Tên mới" });

        Assert.Equal(-1001234567890L, branch.TelegramChatId);
        Assert.Equal(TelegramConnectionStatus.Connected, branch.TelegramStatus);
    }

    [Fact]
    public void NormalizesBankFieldsAndRejectsExcessLengthsWithoutChangingExistingState()
    {
        Branch branch = CreateWith(Details() with { BankAccountNo = " ", BankCode = " ", SepayAccountRef = " " });
        Assert.Null(branch.BankAccountNo);
        Assert.Null(branch.BankCode);
        Assert.Null(branch.SepayAccountRef);
        Assert.Equal("bankAccountNo", Assert.Throws<DomainRuleException>(() => branch.ApplyOwnerDetails(Details() with { BankAccountNo = new('1', 51), Name = "Changed" })).Rule);
        Assert.Equal("bankCode", Assert.Throws<DomainRuleException>(() => branch.ApplyOwnerDetails(Details() with { BankCode = new('a', 21) })).Rule);
        Assert.Equal("sepayAccountRef", Assert.Throws<DomainRuleException>(() => branch.ApplyOwnerDetails(Details() with { SepayAccountRef = new('a', 101) })).Rule);
        Assert.Equal("Mẫu", branch.Name);
    }

    [Fact]
    public void ApplyManagerSettingsChangesOnlyTheFourAllowedFields()
    {
        Branch branch = CreateWith(Details() with { Lat = 11, Lng = 107, BankAccountNo = "0123456789", BankCode = "VCB", SepayAccountRef = "ref-1", IsActive = false });
        branch.LinkTelegram(-1001234567890L, null);
        Assert.True(branch.ApplyManagerSettings(" 0912 345.678 ", new(7, 0), new(20, 0), 15));
        Assert.Equal("0912345678", branch.Phone);
        Assert.Equal(new TimeOnly(7, 0), branch.OpenTime);
        Assert.Equal(new TimeOnly(20, 0), branch.CloseTime);
        Assert.Equal(15, branch.AbandonedThresholdMinutes);
        Assert.Equal(-1001234567890L, branch.TelegramChatId);
        Assert.Equal("Mẫu", branch.Name);
        Assert.Equal("Địa chỉ", branch.Address);
        Assert.Equal((11d, 107d), (branch.Lat, branch.Lng));
        Assert.Equal(("0123456789", "VCB", "ref-1"), (branch.BankAccountNo, branch.BankCode, branch.SepayAccountRef));
        Assert.False(branch.IsActive);
        Assert.False(branch.ApplyManagerSettings("0912345678", new(7, 0), new(20, 0), 15));
    }

    [Theory]
    [InlineData("12345", 7, 20, 15, "phone")]
    [InlineData("0912345678", 20, 7, 15, "openTime")]
    [InlineData("0912345678", 7, 7, 15, "openTime")]
    [InlineData("0912345678", 7, 20, 0, "abandonedThresholdMinutes")]
    [InlineData("0912345678", 7, 20, 1441, "abandonedThresholdMinutes")]
    public void ApplyManagerSettingsRejectsInvalidValuesWithoutChangingState(string phone, int openHour, int closeHour, int threshold, string rule)
    {
        Branch branch = CreateWith(Details());
        Assert.Equal(rule, Assert.Throws<DomainRuleException>(() => branch.ApplyManagerSettings(phone, new(openHour, 0), new(closeHour, 0), threshold)).Rule);
        Assert.Equal(("0901234567", new TimeOnly(6, 0), new TimeOnly(21, 30), 10), (branch.Phone, branch.OpenTime, branch.CloseTime, branch.AbandonedThresholdMinutes));
    }

    private static Branch CreateWith(BranchDetails details) => Branch.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), details, DateTimeOffset.UtcNow);

    private static Branch Create(string name = " Mẫu ", string address = " Địa chỉ ", string phone = "0901234567") =>
        Branch.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Details(name, address, phone), DateTimeOffset.Now);

    private static BranchDetails Details(string name = "Mẫu", string address = "Địa chỉ", string phone = "0901234567") =>
        new(name, address, phone, 10, 106, new(6, 0), new(21, 30), 10, null, null, null, true);
}
