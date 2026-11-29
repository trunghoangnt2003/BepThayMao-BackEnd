using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Bepthaymao.Infrastructure.Telegram;

public enum TelegramLinkResult
{
    Linked,
    InvalidCode,
    TelegramAccountInUse
}

/// <summary>Sinh, băm và đổi mã liên kết một lần giữa tài khoản nhân viên và Telegram User ID.</summary>
public sealed partial class TelegramLinkService(AppDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    [GeneratedRegex("^[A-Za-z0-9_-]{22}$")]
    private static partial Regex CodeShape();

    public static string HashCode(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    /// <summary>Tạo mã 128-bit mới (base64url) và vô hiệu mã chưa dùng cũ của cùng tài khoản; chỉ lưu hash.</summary>
    public async Task<(string Code, DateTimeOffset ExpiresAt)> CreateCodeAsync(Guid userId, CancellationToken cancellationToken)
    {
        string code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset expiresAt = now.Add(CodeLifetime);
        await db.TelegramLinkCodes.Where(value => value.UserId == userId && value.UsedAt == null).ExecuteDeleteAsync(cancellationToken);
        db.TelegramLinkCodes.Add(new TelegramLinkCode { CodeHash = HashCode(code), UserId = userId, ExpiresAt = expiresAt });
        await db.SaveChangesAsync(cancellationToken);
        return (code, expiresAt);
    }

    /// <summary>Đổi mã lấy liên kết. Mã sai, hết hạn hoặc đã dùng đều trả <see cref="TelegramLinkResult.InvalidCode"/>.</summary>
    public async Task<(TelegramLinkResult Result, Guid? UserId)> RedeemAsync(string candidate, long telegramUserId, string? username, CancellationToken cancellationToken)
    {
        if (!CodeShape().IsMatch(candidate)) return (TelegramLinkResult.InvalidCode, null);
        DateTimeOffset now = clock.GetUtcNow();
        string hash = HashCode(candidate);
        TelegramLinkCode? row = await db.TelegramLinkCodes.AsNoTracking()
            .SingleOrDefaultAsync(value => value.CodeHash == hash && value.UsedAt == null && value.ExpiresAt > now, cancellationToken);
        if (row is null) return (TelegramLinkResult.InvalidCode, null);

        bool inUse = await db.TelegramUserLinks.AnyAsync(value => value.TelegramUserId == telegramUserId && value.UserId != row.UserId, cancellationToken);
        if (inUse) return (TelegramLinkResult.TelegramAccountInUse, null);

        int claimed = await db.TelegramLinkCodes
            .Where(value => value.CodeHash == hash && value.UsedAt == null && value.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.UsedAt, now), cancellationToken);
        if (claimed == 0) return (TelegramLinkResult.InvalidCode, null);

        try
        {
            await db.TelegramUserLinks.Where(value => value.UserId == row.UserId).ExecuteDeleteAsync(cancellationToken);
            db.TelegramUserLinks.Add(new TelegramUserLink
            {
                UserId = row.UserId,
                TelegramUserId = telegramUserId,
                TelegramUsername = username,
                LinkedAt = now
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return (TelegramLinkResult.TelegramAccountInUse, null);
        }
        return (TelegramLinkResult.Linked, row.UserId);
    }
}
