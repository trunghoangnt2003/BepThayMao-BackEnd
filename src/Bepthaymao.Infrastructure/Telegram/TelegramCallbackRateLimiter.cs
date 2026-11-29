using System.Collections.Concurrent;

namespace Bepthaymao.Infrastructure.Telegram;

/// <summary>Cửa sổ trượt trong bộ nhớ: tối đa <see cref="Limit"/> callback mỗi <see cref="Window"/> cho mỗi Telegram User ID.</summary>
public sealed class TelegramCallbackRateLimiter
{
    public const int Limit = 10;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<long, Queue<DateTimeOffset>> _hits = new();

    public bool TryAcquire(long telegramUserId, DateTimeOffset now)
    {
        Queue<DateTimeOffset> queue = _hits.GetOrAdd(telegramUserId, _ => new());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() >= Window) queue.Dequeue();
            if (queue.Count >= Limit) return false;
            queue.Enqueue(now);
            return true;
        }
    }
}
