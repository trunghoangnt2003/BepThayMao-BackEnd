using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Application.Branches;
using Bepthaymao.Application.Branches.ListPublicBranches;
using Bepthaymao.Application.Branches.Owner;
using Bepthaymao.Application.Menu;
using Bepthaymao.Application.Notifications;
using Bepthaymao.Application.Orders;
using Bepthaymao.Application.Payments;
using Bepthaymao.Application.Overview;
using Bepthaymao.Application.Shop;
using Bepthaymao.Infrastructure.Media;
using Bepthaymao.Infrastructure.Notifications;
using Bepthaymao.Infrastructure.Payments;
using Bepthaymao.Infrastructure.Persistence.Menu;
using Bepthaymao.Infrastructure.Persistence;
using Bepthaymao.Infrastructure.Persistence.Branches;
using Bepthaymao.Infrastructure.Persistence.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Bepthaymao.Application.Auth;
using Bepthaymao.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace Bepthaymao.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<AppDbContext>(options => options
            .UseNpgsql(configuration.GetConnectionString("Default"))
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IPublicBranchReader, PublicBranchReader>();
        services.AddScoped<IBranchRepository, BranchRepository>();
        services.AddScoped<IOwnerBranchReader, OwnerBranchReader>();
        services.AddScoped<IMenuStore, MenuStore>();
        services.AddScoped<ICategoryCatalog, CategoryCatalog>();
        services.AddScoped<IShopStore, ShopStore>();
        services.AddScoped<ILegalStore, LegalStore>();
        services.AddScoped<IOrderStore, OrderStore>();
        services.AddScoped<IOrderAccessGrants, OrderAccessGrantService>();
        services.AddScoped<IOverviewReader, OverviewReader>();
        services.AddScoped<PaymentMaintenance>();
        services.AddScoped<Messaging.OutboxDispatcher>();
        services.AddSingleton<Messaging.RabbitBroker>();
        services.AddScoped<INotificationReader, NotificationReader>();
        services.AddScoped<NotifierConsumer>();
        services.AddScoped<Application.Telegram.ITelegramWebhookIngest, Telegram.TelegramWebhookIngest>();
        services.AddScoped<Telegram.TelegramLinkService>();
        services.AddScoped<Application.Telegram.ITelegramAdmin, Telegram.TelegramAdminService>();
        services.AddScoped<Telegram.TelegramOrderMessenger>();
        services.AddScoped<Telegram.TelegramUpdateConsumer>();
        services.AddScoped<Telegram.DelegatedCurrentUser>();
        services.AddSingleton<Telegram.TelegramCallbackRateLimiter>();
        services.AddSingleton<FakeTelegramRecorder>();
        services.Configure<TelegramOptions>(configuration.GetSection("Telegram"));
        string telegramMode = configuration["Telegram:Mode"] ?? "Fake";
        if (string.Equals(telegramMode, "Live", StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<ITelegramSender, LiveTelegramSender>();
        else
            services.AddSingleton<ITelegramSender, FakeTelegramSender>();
        services.AddScoped<IPaymentOperations, PaymentProcessor>();
        services.AddSingleton<IPaymentQrService, VietQrService>();
        services.AddSingleton<IDishImageProcessor, SkiaDishImageProcessor>();
        services.AddSingleton<IDishImageStorage, FileSystemDishImageStorage>();
        services.AddSingleton(_ => ResolveDishImageStorage(configuration));
        S3MediaOptions media = configuration.GetSection("Media:S3").Get<S3MediaOptions>() ?? new();
        services.AddSingleton(media);
        services.AddSingleton<S3MediaStorage>();
        services.AddSingleton<Application.Media.IMediaStorage>(provider => provider.GetRequiredService<S3MediaStorage>());
        services.AddSingleton<IMediaBootstrap>(provider => provider.GetRequiredService<S3MediaStorage>());
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<AppDbContext>());
        services.AddSingleton(TimeProvider.System);
        services.AddIdentityCore<AppUser>(options =>
        {
            options.Password.RequiredLength = 10;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredUniqueChars = 1;
            options.User.RequireUniqueEmail = false;
            options.Lockout.AllowedForNewUsers = false;
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<IUserAuthenticator, IdentityUserAuthenticator>();
        services.AddScoped<IStaffAccessService, StaffAccessService>();
        services.AddScoped<IStaffAdministration, StaffAdministration>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();
        services.AddScoped<IManagerAccountService, ManagerAccountService>();
        services.AddScoped<Seeding.AccountSeeder>();
        services.AddScoped<Seeding.MenuSampleSeeder>();
        return services;
    }

    /// <summary>Thiếu <c>DishImages:StoragePath</c> thì ném khi host khởi động (Api resolve lúc map static files); đường dẫn tương đối tính từ content root (khóa host "contentRoot").</summary>
    private static DishImageStorageOptions ResolveDishImageStorage(IConfiguration configuration)
    {
        string? path = configuration["DishImages:StoragePath"];
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Thiếu cấu hình DishImages:StoragePath (thư mục lưu ảnh món).");
        return new(Path.GetFullPath(Path.Combine(configuration["contentRoot"] ?? Directory.GetCurrentDirectory(), path)));
    }
}
