using Bepthaymao.Application;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Infrastructure.Telegram;
using Bepthaymao.Infrastructure;
using Bepthaymao.Infrastructure.Observability;
using Bepthaymao.Infrastructure.Orders;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Worker;
using Serilog;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
// Worker không phục vụ đăng nhập nên không có IAccessTokenIssuer (chỉ có ở API web); không kiểm toàn bộ DI lúc build
// (Development bật mặc định), nhưng vẫn kiểm phạm vi scoped.
builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true }));
builder.Services.AddSerilog((services, loggerConfiguration) =>
    loggerConfiguration
        .ConfigureBepthaymao(builder.Configuration, "bepthaymao-worker")
        .ReadFrom.Services(services));
// Worker chạy trong phạm vi hệ thống tường minh và không có phiên người dùng (T-03-05).
builder.Services.AddSingleton<IDataScope, SystemDataScope>();
// Mặc định không có danh tính; consumer Telegram đặt danh tính người đã liên kết cho từng callback (ADR-0018).
builder.Services.AddScoped<ICurrentUser>(provider => provider.GetRequiredService<DelegatedCurrentUser>());
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<OrderExpirySweeper>();
builder.Services.AddSingleton<AbandonedOrderSweeper>();
builder.Services.AddSingleton<Bepthaymao.Infrastructure.Menu.StockReenableSweeper>();
builder.Services.AddSingleton<Bepthaymao.Infrastructure.Printing.ReceiptJobPurgeSweeper>();
builder.Services.AddHostedService<OrderExpiryWorker>();
builder.Services.AddHostedService<AbandonedOrderWorker>();
builder.Services.AddHostedService<StockReenableWorker>();
builder.Services.AddHostedService<ReceiptJobPurgeWorker>();
builder.Services.AddHostedService<PaymentWorker>();
builder.Services.AddHostedService<NotifierWorker>();
builder.Services.AddHostedService<TelegramInWorker>();
builder.Services.AddHostedService<TelegramWebhookRegistrar>();
using IHost host = builder.Build();
await host.RunAsync();
