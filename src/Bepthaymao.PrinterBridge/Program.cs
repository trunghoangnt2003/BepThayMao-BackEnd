using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Bepthaymao.PrinterBridge;

if (!Uri.TryCreate(Environment.GetEnvironmentVariable("BTM_PRINTER_SERVER"), UriKind.Absolute, out Uri? server)
    || (server.Scheme != "https" && !(server.Scheme == "http" && server.IsLoopback))
    || server.UserInfo.Length != 0 || server.Query.Length != 0 || server.Fragment.Length != 0
    || !Guid.TryParse(Environment.GetEnvironmentVariable("BTM_PRINTER_BRANCH"), out Guid branch)
    || Environment.GetEnvironmentVariable("BTM_PRINTER_KEY") is not { Length: 64 } key)
{
    Console.Error.WriteLine("Cần BTM_PRINTER_SERVER (HTTPS), BTM_PRINTER_BRANCH và BTM_PRINTER_KEY. Xem README.md.");
    return 2;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Cancel();
};
using HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true })
{
    BaseAddress = new Uri(server.GetLeftPart(UriPartial.Authority)),
    Timeout = TimeSpan.FromSeconds(15),
};
http.DefaultRequestHeaders.Add("X-Printer-Key", key);
string route = $"/api/v1/printing/devices/{branch}";
Console.WriteLine("Cầu nối đang chờ lệnh in. Nhấn Ctrl+C để dừng.");
try
{
    while (!stop.IsCancellationRequested)
    {
        try
        {
            using HttpResponseMessage response = await http.PostAsync($"{route}/claim", null, stop.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Console.Error.WriteLine("Mã thiết bị bị từ chối. Kiểm tra cấu hình máy in và nhập mã mới nếu đã xoay mã.");
                return 3;
            }
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.NoContent)
            {
                Packet? packet = await response.Content.ReadFromJsonAsync<Packet>(stop.Token);
                if (packet is not null) await SendAndReportAsync(http, route, packet, stop.Token);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!stop.IsCancellationRequested) Console.Error.WriteLine("Mất kết nối máy chủ. Sẽ thử lại.");
        }
        await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
return 0;

static async Task SendAndReportAsync(HttpClient http, string route, Packet packet, CancellationToken completion)
{
    bool sent = false;
    try
    {
        if (packet.Content.Length is 0 or > 16_000_000) throw new InvalidDataException("Gói in không hợp lệ.");
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(completion);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        if (packet.Mode == "Lan") await SendLanAsync(packet, timeout.Token);
        else if (packet.Mode == "Usb" && OperatingSystem.IsWindows()) WindowsRawPrinter.Send(packet.Target, packet.Content);
        else throw new InvalidOperationException("Kiểu máy in không hỗ trợ trên hệ điều hành này.");
        sent = true;
        Console.WriteLine($"Đã chuyển phiếu {packet.Id} tới máy in.");
    }
    catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException
        or InvalidOperationException or System.ComponentModel.Win32Exception)
    {
        Console.Error.WriteLine($"Không gửi được phiếu {packet.Id}. Kiểm tra máy in và gửi lại bằng tay nếu cần.");
    }
    using HttpResponseMessage acknowledgement = await http.PutAsJsonAsync($"{route}/jobs/{packet.Id}", new { sent }, completion);
    acknowledgement.EnsureSuccessStatusCode();
}

static async Task SendLanAsync(Packet packet, CancellationToken token)
{
    if (!IPAddress.TryParse(packet.Target, out IPAddress? address) || address.AddressFamily != AddressFamily.InterNetwork || address.ToString() != packet.Target)
        throw new InvalidOperationException("Máy in LAN phải dùng IPv4 nội bộ.");
    byte[] ip = address.GetAddressBytes();
    if (ip[0] != 10 && !(ip[0] == 192 && ip[1] == 168) && !(ip[0] == 172 && ip[1] is >= 16 and <= 31))
        throw new InvalidOperationException("Máy in LAN phải dùng IPv4 nội bộ.");
    using TcpClient printer = new(AddressFamily.InterNetwork);
    await printer.ConnectAsync(address, 9100, token);
    await printer.GetStream().WriteAsync(packet.Content, token);
}

internal sealed record Packet(Guid Id, string Mode, string Target, byte[] Content);
