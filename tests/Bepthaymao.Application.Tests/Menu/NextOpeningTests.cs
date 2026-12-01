using Bepthaymao.Application.Menu;

namespace Bepthaymao.Application.Tests.Menu;

public sealed class NextOpeningTests
{
    private static readonly TimeOnly _open = new(6, 0);

    [Theory]
    // 05:00 giờ VN (22:00 UTC hôm trước) -> mở cửa 06:00 cùng ngày.
    [InlineData("2026-12-01T22:00:00Z", "2026-12-01T23:00:00Z")]
    // 14:00 giờ VN -> 06:00 hôm sau.
    [InlineData("2026-12-02T07:00:00Z", "2026-12-02T23:00:00Z")]
    // Đúng 06:00 giờ VN -> lần mở cửa tới là hôm sau.
    [InlineData("2026-12-01T23:00:00Z", "2026-12-02T23:00:00Z")]
    public void NextOpeningIsTodayBeforeOpeningOtherwiseTomorrowInVietnamTime(string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            SetDishesAvailabilityCommandHandler.NextOpening(_open, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
}
