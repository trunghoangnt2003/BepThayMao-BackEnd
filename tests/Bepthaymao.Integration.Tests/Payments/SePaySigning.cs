using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bepthaymao.Integration.Tests.Payments;

internal static class SePaySigning
{
    public static async Task SignAsync(HttpRequestMessage request, string key, TimeProvider clock, CancellationToken token)
    {
        string timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        byte[] body = await request.Content!.ReadAsByteArrayAsync(token);
        byte[] prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        byte[] signedBody = [.. prefix, .. body];
        byte[] signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), signedBody);
        request.Headers.Add("X-SePay-Timestamp", timestamp);
        request.Headers.Add("X-SePay-Signature", "sha256=" + Convert.ToHexStringLower(signature));
    }
}
