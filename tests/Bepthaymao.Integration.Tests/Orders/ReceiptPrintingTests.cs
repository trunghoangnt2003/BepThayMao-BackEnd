using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bepthaymao.Infrastructure.Printing;
using Bepthaymao.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bepthaymao.Integration.Tests.Orders;

[Collection(SharedInfrastructure.Name)]
public sealed class ReceiptPrintingTests(InfrastructureFixture infrastructure) : IAsyncLifetime
{
    private AuthWorld _world = null!;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _world = await AuthWorld.CreateAsync(infrastructure);
    public async ValueTask DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task DeviceKeyIsScopedRotatableAndEachJobIsClaimedAtMostOnce()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        HttpClient device = await _world.ClientForAsync(AuthSubject.Anonymous);
        string path = $"/api/v1/owner/branches/{_world.BranchA1}/printer";
        using HttpResponseMessage rejected = await owner.PutAsJsonAsync(path,
            new { mode = "Lan", width = 58, copy = "Both", target = "8.8.8.8", printOnPayment = true }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using HttpResponseMessage configured = await owner.PutAsJsonAsync(path,
            new { mode = "Lan", width = 58, copy = "Both", target = "192.168.1.20", printOnPayment = true }, Token);
        Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
        string old = await RotateAsync(owner, path);
        string key = await RotateAsync(owner, path);
        using HttpResponseMessage forbidden = await DeviceAsync(device, _world.BranchA1, old, "claim", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using HttpResponseMessage foreign = await DeviceAsync(device, _world.BranchA2, key, "claim", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using HttpResponseMessage queued = await owner.PostAsync(path + "/test", null, Token);
        Assert.Equal(HttpStatusCode.NoContent, queued.StatusCode);
        Guid job = await ClaimOnceAsync(device, key);
        using HttpResponseMessage acknowledgement = await DeviceAsync(device, _world.BranchA1, key, $"jobs/{job}", HttpMethod.Put);
        Assert.Equal(HttpStatusCode.NoContent, acknowledgement.StatusCode);
        using HttpResponseMessage empty = await DeviceAsync(device, _world.BranchA1, key, "claim", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
    }

    [Fact]
    public async Task UnclaimedJobLosesCustomerDataAfterTheClaimWindow()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string path = $"/api/v1/owner/branches/{_world.BranchA1}/printer";
        using HttpResponseMessage configured = await owner.PutAsJsonAsync(path,
            new { mode = "Lan", width = 80, copy = "Both", target = "192.168.1.20", printOnPayment = false }, Token);
        Assert.Equal(HttpStatusCode.OK, configured.StatusCode);
        await RotateAsync(owner, path);
        using HttpResponseMessage fresh = await owner.PostAsync(path + "/test", null, Token);
        using HttpResponseMessage stale = await owner.PostAsync(path + "/test", null, Token);
        Assert.Equal(HttpStatusCode.NoContent, stale.StatusCode);
        Guid staleId = await _world.WithDbAsync(db => db.ReceiptPrintJobs.IgnoreQueryFilters()
            .OrderBy(job => job.CreatedAt).Select(job => job.Id).FirstAsync(Token));
        await _world.WithDbAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE receipt_print_jobs SET created_at = {DateTimeOffset.UtcNow.AddHours(-13)} WHERE id = {staleId}", Token));

        ReceiptJobPurgeSweeper sweeper = new(_world.Factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<ReceiptJobPurgeSweeper>.Instance);
        Assert.Equal(1, await sweeper.SweepOnceAsync(Token));
        int[] lengths = await _world.WithDbAsync(db => db.ReceiptPrintJobs.IgnoreQueryFilters()
            .OrderBy(job => job.CreatedAt).Select(job => job.Content.Length).ToArrayAsync(Token));
        Assert.Equal(0, lengths[0]);
        Assert.True(lengths[1] > 0);
    }

    [Fact]
    public async Task PreviewIsAPngOfTheChosenPaperWidthAndRejectsOtherWidths()
    {
        HttpClient owner = await _world.ClientForAsync(AuthSubject.Owner1);
        string path = $"/api/v1/owner/branches/{_world.BranchA1}/printer/preview";
        using HttpResponseMessage narrow = await owner.GetAsync(path + "?width=58&copy=Kitchen", Token);
        Assert.Equal(HttpStatusCode.OK, narrow.StatusCode);
        Assert.Equal("image/png", narrow.Content.Headers.ContentType?.MediaType);
        using SkiaSharp.SKBitmap image = SkiaSharp.SKBitmap.Decode(await narrow.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal(384, image.Width);
        using HttpResponseMessage invalid = await owner.GetAsync(path + "?width=72", Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        HttpClient other = await _world.ClientForAsync(AuthSubject.Owner2);
        using HttpResponseMessage foreign = await other.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    private async Task<Guid> ClaimOnceAsync(HttpClient client, string key)
    {
        HttpResponseMessage[] responses = await Task.WhenAll(
            DeviceAsync(client, _world.BranchA1, key, "claim", HttpMethod.Post),
            DeviceAsync(client, _world.BranchA1, key, "claim", HttpMethod.Post));
        try
        {
            HttpResponseMessage received = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
            using JsonDocument packet = JsonDocument.Parse(await received.Content.ReadAsStringAsync(Token));
            Assert.Equal("Lan", packet.RootElement.GetProperty("mode").GetString());
            Assert.Equal("192.168.1.20", packet.RootElement.GetProperty("target").GetString());
            byte[] content = packet.RootElement.GetProperty("content").GetBytesFromBase64();
            Assert.Equal(new byte[] { 27, 64 }, content[..2]);
            Assert.True(content.Length > 1024);
            return packet.RootElement.GetProperty("id").GetGuid();
        }
        finally
        {
            foreach (HttpResponseMessage response in responses) response.Dispose();
        }
    }

    private static async Task<string> RotateAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.PostAsync(path + "/key", null, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using JsonDocument result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return result.RootElement.GetProperty("key").GetString()!;
    }

    private static async Task<HttpResponseMessage> DeviceAsync(HttpClient client, Guid branchId, string key, string action, HttpMethod method)
    {
        using HttpRequestMessage request = new(method, $"/api/v1/printing/devices/{branchId}/{action}");
        request.Headers.Add("X-Printer-Key", key);
        if (method == HttpMethod.Put) request.Content = JsonContent.Create(new { sent = true });
        return await client.SendAsync(request, Token);
    }
}
