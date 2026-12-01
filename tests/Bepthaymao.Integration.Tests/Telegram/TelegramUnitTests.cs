using System.Text.Json;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Telegram;

namespace Bepthaymao.Integration.Tests.Telegram;

public sealed class TelegramUnitTests
{
    private static readonly Guid _orderId = Guid.Parse("0192b5a0-7c3e-7d11-9a55-3c1f2e4d6b88");

    [Theory]
    [InlineData(TelegramOrderAction.Accept, null)]
    [InlineData(TelegramOrderAction.CancelMenu, null)]
    [InlineData(TelegramOrderAction.Back, null)]
    [InlineData(TelegramOrderAction.ConfirmPayment, null)]
    [InlineData(TelegramOrderAction.Cancel, 0)]
    [InlineData(TelegramOrderAction.Cancel, 3)]
    public void CallbackDataRoundTripsAndFitsTelegramLimit(TelegramOrderAction action, int? reason)
    {
        string data = TelegramCallbackData.Encode(action, _orderId, reason);

        Assert.True(data.Length <= 64);
        TelegramCallback? decoded = TelegramCallbackData.Decode(data);
        Assert.Equal(new TelegramCallback(action, _orderId, reason), decoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a:short")]
    [InlineData("z:AAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("a:AAAAAAAAAAAAAAAAAAAAAA")] // Guid.Empty
    [InlineData("a:!!!!!!!!!!!!!!!!!!!!!!")]
    public void MalformedCallbackDataIsRejected(string? data) => Assert.Null(TelegramCallbackData.Decode(data));

    [Fact]
    public void CancelCallbackRejectsOtherReasonAndOutOfRangeCodes()
    {
        string valid = TelegramCallbackData.Encode(TelegramOrderAction.Cancel, _orderId, 1);

        Assert.Null(TelegramCallbackData.Decode(valid[..^1] + "4"));
        Assert.Null(TelegramCallbackData.Decode(valid[..^1] + "-"));
        Assert.Throws<ArgumentException>(() => TelegramCallbackData.Encode(TelegramOrderAction.Cancel, _orderId, 4));
        Assert.Throws<ArgumentException>(() => TelegramCallbackData.Encode(TelegramOrderAction.Cancel, _orderId, null));
    }

    [Fact]
    public void KeyboardFollowsOrderStatus()
    {
        TelegramKeyboard pending = TelegramOrderPresenter.KeyboardFor(OrderStatus.PendingPayment, _orderId)!;

        Assert.Equal(["✅ Đã nhận tiền", "❌ Hủy đơn"], pending.Rows[0].Select(button => button.Text));
        Assert.Equal([TelegramButtonStyle.Success, TelegramButtonStyle.Danger], pending.Rows[0].Select(button => button.Style));
        Assert.Equal(TelegramOrderAction.ConfirmPayment, TelegramCallbackData.Decode(pending.Rows[0][0].CallbackData)!.Action);
        Assert.Equal(TelegramOrderAction.CancelMenu, TelegramCallbackData.Decode(pending.Rows[0][1].CallbackData)!.Action);
        // Đã thanh toán hoặc kết thúc thì tin không còn nút (ADR-0020).
        foreach (OrderStatus status in new[] { OrderStatus.Paid, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Delivering,
            OrderStatus.Completed, OrderStatus.Cancelled })
            Assert.Null(TelegramOrderPresenter.KeyboardFor(status, _orderId));
    }

    [Fact]
    public void CancelMenuHasFourReasonsBackAndOptionalWebLink()
    {
        TelegramKeyboard withUrl = TelegramOrderPresenter.CancelReasonsKeyboard(_orderId, "https://admin.example/orders");
        TelegramKeyboard withoutUrl = TelegramOrderPresenter.CancelReasonsKeyboard(_orderId, null);

        // Lưới 2×2 lý do màu đỏ, mã 0..3 theo thứ tự; hàng cuối "Khác" (nếu có URL) + "Quay lại".
        Assert.Equal(3, withUrl.Rows.Count);
        TelegramButton[] reasons = [.. withUrl.Rows.Take(2).SelectMany(row => row)];
        Assert.Equal([0, 1, 2, 3], reasons.Select(button => TelegramCallbackData.Decode(button.CallbackData)!.ReasonCode!.Value));
        Assert.All(reasons, button => Assert.Equal(TelegramButtonStyle.Danger, button.Style));
        Assert.Equal("https://admin.example/orders", withUrl.Rows[2][0].Url);
        Assert.Null(withUrl.Rows[2][0].CallbackData);
        Assert.Equal(TelegramOrderAction.Back, TelegramCallbackData.Decode(withUrl.Rows[2][1].CallbackData)!.Action);
        Assert.Equal(3, withoutUrl.Rows.Count);
        Assert.Equal(TelegramOrderAction.Back, TelegramCallbackData.Decode(Assert.Single(withoutUrl.Rows[^1]).CallbackData)!.Action);
    }

    [Fact]
    public void BotApiPayloadCarriesButtonStyleOnlyWhenSet()
    {
        TelegramKeyboard keyboard = TelegramOrderPresenter.CancelReasonsKeyboard(_orderId, "https://admin.example/orders");

        string json = JsonSerializer.Serialize(LiveTelegramSender.MessagePayload(-1001, null, "x", keyboard));
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement rows = doc.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard");

        Assert.Equal("danger", rows[0][0].GetProperty("style").GetString());
        Assert.True(rows[0][0].TryGetProperty("callback_data", out _));
        JsonElement other = rows[2][0];
        Assert.Equal("https://admin.example/orders", other.GetProperty("url").GetString());
        Assert.False(other.TryGetProperty("style", out _));
        Assert.False(other.TryGetProperty("callback_data", out _));
        Assert.False(rows[2][1].TryGetProperty("style", out _));
    }

    private static TelegramInbound? Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return TelegramUpdateParser.Parse(doc.RootElement);
    }

    [Fact]
    public void ParsesCallbackQuery()
    {
        TelegramInbound? inbound = Parse("""
            {"update_id":10,"callback_query":{"id":"cb1","from":{"id":111,"username":"minh"},
             "message":{"message_id":55,"chat":{"id":-1001,"type":"supergroup"}},"data":"a:xyz"}}
            """);

        Assert.Equal(new TelegramInbound(10, TelegramInboundKind.CallbackQuery, -1001, null, 111, "minh", 55, "cb1", "a:xyz"), inbound);
    }

    [Theory]
    [InlineData("/start abcDEF123_-abcDEF123_-", "abcDEF123_-abcDEF123_-")]
    [InlineData("abcDEF123_-abcDEF123_-", "abcDEF123_-abcDEF123_-")]
    [InlineData("/start@bepbot abcDEF123_-abcDEF123_-", "abcDEF123_-abcDEF123_-")]
    public void ParsesPrivateMessageAsLinkAttempt(string text, string expectedCandidate)
    {
        TelegramInbound? inbound = Parse(
            "{\"update_id\":11,\"message\":{\"message_id\":7,\"from\":{\"id\":222},\"chat\":{\"id\":222,\"type\":\"private\"},\"text\":\"" + text + "\"}}");

        Assert.NotNull(inbound);
        Assert.Equal(TelegramInboundKind.LinkAttempt, inbound.Kind);
        Assert.Equal(expectedCandidate, inbound.LinkCandidate);
        Assert.Equal(222, inbound.FromId);
    }

    [Fact]
    public void PrivateTextThatIsNotACodeIsNeverKeptInTheOutboxPayload()
    {
        TelegramInbound? inbound = Parse(
            "{\"update_id\":16,\"message\":{\"message_id\":8,\"from\":{\"id\":9},\"chat\":{\"id\":9,\"type\":\"private\"},\"text\":\"số điện thoại của tôi là 0901234567\"}}");

        Assert.Equal(TelegramInboundKind.LinkAttempt, inbound!.Kind);
        Assert.Equal("", inbound.LinkCandidate);
    }

    [Fact]
    public void IgnoresGroupChatterButKeepsMigration()
    {
        Assert.Null(Parse("""{"update_id":12,"message":{"message_id":1,"from":{"id":1},"chat":{"id":-5,"type":"group"},"text":"abcDEF123_-abcDEF123_-"}}"""));

        TelegramInbound? migrated = Parse("""{"update_id":13,"message":{"message_id":2,"chat":{"id":-5,"type":"group"},"migrate_to_chat_id":-100500}}""");
        Assert.Equal(TelegramInboundKind.GroupMigrated, migrated!.Kind);
        Assert.Equal(-5, migrated.ChatId);
        Assert.Equal(-100500, migrated.MigrateToChatId);
    }

    [Fact]
    public void ParsesBotMembershipForGroupsOnly()
    {
        TelegramInbound? added = Parse("""
            {"update_id":14,"my_chat_member":{"chat":{"id":-77,"type":"group","title":"Bếp A"},"new_chat_member":{"status":"member"}}}
            """);
        Assert.Equal(new TelegramInbound(14, TelegramInboundKind.BotMembership, -77, "Bếp A", BotStatus: "member"), added);

        Assert.Null(Parse("""{"update_id":15,"my_chat_member":{"chat":{"id":9,"type":"private"},"new_chat_member":{"status":"kicked"}}}"""));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"update_id":"x"}""")]
    [InlineData("""{"update_id":1,"edited_message":{}}""")]
    [InlineData("""{"update_id":1,"callback_query":{"id":"c"}}""")]
    public void UnsupportedOrIncompleteUpdatesAreIgnored(string json) => Assert.Null(Parse(json));

    [Fact]
    public void LinkCodeHashIsStableHexSha256()
    {
        string hash = TelegramLinkService.HashCode("abc");

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }

    [Fact]
    public void RateLimiterAllowsTenPerWindowPerUser()
    {
        TelegramCallbackRateLimiter limiter = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        for (int i = 0; i < TelegramCallbackRateLimiter.Limit; i++) Assert.True(limiter.TryAcquire(1, now));
        Assert.False(limiter.TryAcquire(1, now));
        Assert.True(limiter.TryAcquire(2, now));
        Assert.True(limiter.TryAcquire(1, now + TelegramCallbackRateLimiter.Window));
    }
}
