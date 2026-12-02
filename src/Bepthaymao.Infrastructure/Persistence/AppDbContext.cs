using System.Reflection;
using Bepthaymao.Domain.Staff;
using System.Text.Json;
using Bepthaymao.Domain.Events;
using Bepthaymao.Domain.Payments;
using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Common;
using Bepthaymao.Domain.Menu;
using Bepthaymao.Domain.Orders;
using Bepthaymao.Domain.Shop;
using Bepthaymao.Domain.Telegram;
using Bepthaymao.Domain.Owners;
using Bepthaymao.Infrastructure.Identity;
using Bepthaymao.Infrastructure.Printing;
using Bepthaymao.Infrastructure.Persistence.Orders;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bepthaymao.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IDataScope scope) : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IUnitOfWork
{
    // Thành viên của DbContext (không phải hằng số): EF thay bằng chính instance đang truy vấn nên mô hình
    // được cache theo kiểu context vẫn cô lập đúng từng phạm vi (P17).
    private bool IsSystemScope => scope.IsSystem;
    private Guid? CurrentOwnerId => scope.OwnerId;
    private Guid? CurrentBranchId => scope.BranchId;

    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Owner> Owners => Set<Owner>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<StaffRole> StaffRoles => Set<StaffRole>();
    public DbSet<StaffBranchAssignment> StaffBranchAssignments => Set<StaffBranchAssignment>();
    public DbSet<StaffAccessAudit> StaffAccessAudits => Set<StaffAccessAudit>();
    public DbSet<MenuCategory> MenuCategories => Set<MenuCategory>();
    public DbSet<Dish> Dishes => Set<Dish>();
    public DbSet<BranchDish> BranchDishes => Set<BranchDish>();
    public DbSet<ShopBanner> ShopBanners => Set<ShopBanner>();
    public DbSet<ShopAbout> ShopAbouts => Set<ShopAbout>();
    public DbSet<ShopLegal> ShopLegals => Set<ShopLegal>();
    public DbSet<ShopPolicy> ShopPolicies => Set<ShopPolicy>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderAccessGrant> OrderAccessGrants => Set<OrderAccessGrant>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAudit> PaymentAudits => Set<PaymentAudit>();
    public DbSet<DishStat> DishStats => Set<DishStat>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<OperationalAlert> OperationalAlerts => Set<OperationalAlert>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<OrderStatusChange> OrderStatusChanges => Set<OrderStatusChange>();
    public DbSet<TelegramUpdate> TelegramUpdates => Set<TelegramUpdate>();
    public DbSet<TelegramDiscoveredChat> TelegramDiscoveredChats => Set<TelegramDiscoveredChat>();
    public DbSet<TelegramUserLink> TelegramUserLinks => Set<TelegramUserLink>();
    public DbSet<TelegramLinkCode> TelegramLinkCodes => Set<TelegramLinkCode>();
    public DbSet<TelegramMessage> TelegramMessages => Set<TelegramMessage>();
    internal DbSet<BranchReceiptPrinter> ReceiptPrinters => Set<BranchReceiptPrinter>();
    internal DbSet<ReceiptPrintJob> ReceiptPrintJobs => Set<ReceiptPrintJob>();
    public const string BranchScope = "BranchScope";
    /// <summary>Bộ lọc bỏ danh mục và vai trò đã xóa mềm.</summary>
    public const string NotDeleted = "NotDeleted";

    // Owner là superadmin trên cơ sở của mình (spec FR-003a): thấy bản ghi của mọi cơ sở có Branch.OwnerId trùng claim,
    // không thấy cơ sở của Owner khác. Quản lý chỉ thấy cơ sở trong claim branch_id.
    private void ApplyBranchScope<T>(ModelBuilder builder) where T : class, IBranchScoped =>
        builder.Entity<T>().HasQueryFilter(BranchScope, entity => IsSystemScope
            || (CurrentBranchId != null && entity.BranchId == CurrentBranchId)
            || (CurrentOwnerId != null && Branches.Any(branch => branch.Id == entity.BranchId && branch.OwnerId == CurrentOwnerId)));

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<BranchReceiptPrinter>();
        builder.Entity<ReceiptPrintJob>();
        MethodInfo applyBranchScope = typeof(AppDbContext).GetMethod(nameof(ApplyBranchScope), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (Type clrType in builder.Model.GetEntityTypes().Select(entityType => entityType.ClrType)
                     .Where(type => typeof(IBranchScoped).IsAssignableFrom(type)).ToList())
            applyBranchScope.MakeGenericMethod(clrType).Invoke(this, [builder]);
        builder.Entity<AppUser>(user =>
        {
            user.ToTable("users");
            user.HasIndex(value => value.BranchId);
            user.HasIndex(value => new { value.BranchId, value.IsPrimaryManager }).IsUnique().HasFilter("is_primary_manager = true");
            user.Property(value => value.DisplayName).HasMaxLength(120);
            user.Property(value => value.IsActive).HasDefaultValue(true);
            user.Property(value => value.AccessVersion).HasDefaultValue(1L);
            user.HasOne<StaffRole>().WithMany().HasForeignKey(value => value.StaffRoleId).OnDelete(DeleteBehavior.Restrict);
            user.HasOne<Owner>().WithMany().HasForeignKey(value => value.StaffOwnerId).OnDelete(DeleteBehavior.Restrict);
            user.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
            user.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<IdentityRole<Guid>>(role =>
        {
            role.ToTable("roles");
            role.HasData(
                new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Name = "Owner", NormalizedName = "OWNER", ConcurrencyStamp = "seed-owner-v1" },
                new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000002"), Name = "BranchManager", NormalizedName = "BRANCHMANAGER", ConcurrencyStamp = "seed-manager-v1" },
                new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000004"), Name = "BranchStaff", NormalizedName = "BRANCHSTAFF", ConcurrencyStamp = "seed-staff-v1" });
        });
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");
        builder.Entity<Owner>(owner =>
        {
            owner.ToTable("owners");
            owner.HasKey(value => value.Id);
            owner.Property(value => value.Id).ValueGeneratedNever();
            owner.Property(value => value.Name).HasMaxLength(200);
        });
        builder.Entity<RefreshToken>(token =>
        {
            token.ToTable("refresh_tokens");
            token.HasKey(value => value.Id);
            token.Property(value => value.Id).ValueGeneratedNever();
            token.Property(value => value.TokenHash).HasMaxLength(64);
            token.HasIndex(value => value.TokenHash).IsUnique();
            token.HasIndex(value => value.UserId);
            token.HasOne<AppUser>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<Branch>(branch =>
        {
            branch.ToTable("branches", table =>
            {
                table.HasCheckConstraint("ck_branches_open_before_close", "open_time < close_time");
                table.HasCheckConstraint("ck_branches_lat", "lat BETWEEN -90 AND 90");
                table.HasCheckConstraint("ck_branches_lng", "lng BETWEEN -180 AND 180");
                table.HasCheckConstraint("ck_branches_abandoned_threshold", "abandoned_threshold_minutes >= 1");
            });
            branch.HasQueryFilter(BranchScope, value => IsSystemScope
                || (CurrentOwnerId != null && value.OwnerId == CurrentOwnerId)
                || (CurrentBranchId != null && value.Id == CurrentBranchId));
            branch.HasKey(value => value.Id);
            branch.Property(value => value.Id).ValueGeneratedNever();
            branch.Property(value => value.Name).HasMaxLength(200);
            branch.Property(value => value.Address).HasMaxLength(500);
            branch.Property(value => value.Phone).HasMaxLength(20);
            branch.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
            branch.Property(value => value.AbandonedThresholdMinutes).HasDefaultValue(10);
            branch.Property(value => value.TelegramChatId).HasColumnName("telegram_chat_id");
            branch.HasIndex(value => value.TelegramChatId).IsUnique().HasFilter("telegram_chat_id IS NOT NULL");
            branch.Property(value => value.TelegramChatTitle).HasMaxLength(255);
            branch.Property(value => value.TelegramStatus).HasConversion<string>().HasMaxLength(16);
            branch.Property(value => value.TelegramLastError).HasMaxLength(300);
            branch.Property(value => value.BankAccountNo).HasMaxLength(50);
            branch.Property(value => value.BankCode).HasMaxLength(20);
            branch.Property(value => value.SepayAccountRef).HasMaxLength(100);
            branch.Property(value => value.QrProvider).HasConversion<string>().HasMaxLength(10).HasDefaultValue(QrProvider.VietQR);
        });
        builder.Entity<StaffRole>(role =>
        {
            role.ToTable("staff_roles");
            role.HasKey(value => value.Id);
            role.Property(value => value.Id).ValueGeneratedNever();
            role.Property(value => value.Name).HasMaxLength(60);
            role.Property(value => value.NormalizedName).HasMaxLength(120);
            role.Property(value => value.DefaultKind).HasMaxLength(20);
            // Tên chỉ duy nhất trong các vai trò còn dùng; DefaultKind giữ duy nhất cả khi đã xóa để seed không tạo lại.
            role.HasIndex(value => new { value.OwnerId, value.NormalizedName }).IsUnique().HasFilter("deleted_at IS NULL");
            role.HasIndex(value => new { value.OwnerId, value.DefaultKind }).IsUnique();
            role.HasQueryFilter(NotDeleted, value => value.DeletedAt == null);
            role.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<StaffBranchAssignment>(assignment =>
        {
            assignment.ToTable("staff_branch_assignments");
            assignment.HasKey(value => new { value.UserId, value.BranchId });
            assignment.HasOne<AppUser>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Cascade);
            assignment.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<StaffAccessAudit>(audit =>
        {
            audit.ToTable("staff_access_audits");
            audit.HasKey(value => value.Id);
            audit.Property(value => value.Id).ValueGeneratedNever();
            audit.Property(value => value.Action).HasMaxLength(60);
            audit.Property(value => value.Before).HasColumnType("jsonb");
            audit.Property(value => value.After).HasColumnType("jsonb");
            audit.HasIndex(value => new { value.OwnerId, value.CreatedAt });
        });
        builder.Entity<MenuCategory>(category =>
        {
            category.ToTable("menu_categories");
            category.HasKey(value => value.Id);
            category.Property(value => value.Id).ValueGeneratedNever();
            category.HasAlternateKey(value => new { value.OwnerId, value.Id });
            category.Property(value => value.Name).HasMaxLength(60);
            category.Property(value => value.NormalizedName).HasMaxLength(120);
            category.Property(value => value.AddonIdsJson).HasColumnType("jsonb");
            category.Property(value => value.LegacyCategory).HasConversion<string>().HasMaxLength(20);
            // Tên chỉ duy nhất trong danh mục còn dùng; LegacyCategory giữ duy nhất cả khi đã xóa để seed không tạo lại.
            category.HasIndex(value => new { value.OwnerId, value.NormalizedName }).IsUnique().HasFilter("deleted_at IS NULL");
            category.HasIndex(value => new { value.OwnerId, value.LegacyCategory }).IsUnique();
            category.HasQueryFilter(NotDeleted, value => value.DeletedAt == null);
            category.HasIndex(value => new { value.OwnerId, value.IsAddon }).IsUnique().HasFilter("is_addon = true");
            category.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<Dish>(dish =>
        {
            dish.ToTable("dishes", table => table.HasCheckConstraint("ck_dishes_price", "price >= 0"));
            dish.HasKey(value => value.Id);
            dish.Property(value => value.Id).ValueGeneratedNever();
            dish.Property(value => value.Name).HasMaxLength(Dish.NameMaxLength);
            dish.Property(value => value.Description).HasMaxLength(Dish.DescriptionMaxLength);
            dish.Property(value => value.ImageUrl).HasMaxLength(500);
            dish.Property(value => value.AddonIdsJson).HasColumnType("jsonb");
            dish.Property(value => value.Category).HasConversion<string>().HasMaxLength(20);
            dish.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
            dish.HasIndex(value => new { value.OwnerId, value.Category, value.SortOrder });
            dish.HasOne(value => value.CategoryDefinition).WithMany().HasForeignKey(value => new { value.OwnerId, value.CategoryId })
                .HasPrincipalKey(value => new { value.OwnerId, value.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<BranchDish>(state =>
        {
            state.ToTable("branch_dishes");
            state.HasKey(value => new { value.BranchId, value.DishId });
            state.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Cascade);
            state.HasOne<Dish>().WithMany().HasForeignKey(value => value.DishId).OnDelete(DeleteBehavior.Cascade);
            state.HasIndex(value => new { value.BranchId, value.IsAvailable });
            state.HasIndex(value => value.ReenableAt).HasFilter("reenable_at IS NOT NULL");
        });
        builder.Entity<ShopBanner>(banner =>
        {
            banner.ToTable("shop_banners");
            banner.HasKey(value => value.Id);
            banner.Property(value => value.Id).ValueGeneratedNever();
            banner.Property(value => value.Title).HasMaxLength(ShopBanner.TitleMaxLength);
            banner.Property(value => value.Body).HasMaxLength(ShopBanner.BodyMaxLength);
            banner.Property(value => value.ImageUrl).HasMaxLength(500);
            banner.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Restrict);
            banner.HasOne<Dish>().WithMany().HasForeignKey(value => value.LinkDishId).OnDelete(DeleteBehavior.SetNull);
        });
        builder.Entity<ShopAbout>(about =>
        {
            about.ToTable("shop_abouts");
            about.HasKey(value => value.OwnerId);
            about.Property(value => value.About).HasMaxLength(ShopAbout.MaxLength);
            about.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ShopLegal>(legal =>
        {
            legal.ToTable("shop_legals");
            legal.HasKey(value => value.OwnerId);
            legal.Property(value => value.BusinessName).HasMaxLength(ShopLegal.NameMaxLength);
            legal.Property(value => value.RegistrationNumber).HasMaxLength(ShopLegal.RegistrationMaxLength);
            legal.Property(value => value.RegistrationIssuedBy).HasMaxLength(ShopLegal.IssuedByMaxLength);
            legal.Property(value => value.Address).HasMaxLength(ShopLegal.AddressMaxLength);
            legal.Property(value => value.Phone).HasMaxLength(ShopLegal.PhoneMaxLength);
            legal.Property(value => value.Email).HasMaxLength(ShopLegal.EmailMaxLength);
            legal.Property(value => value.MoitNoticeUrl).HasMaxLength(ShopLegal.NoticeUrlMaxLength);
            legal.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ShopPolicy>(policy =>
        {
            policy.ToTable("shop_policies");
            policy.HasKey(value => new { value.OwnerId, value.Kind });
            policy.Property(value => value.Kind).HasConversion<string>().HasMaxLength(20);
            policy.Property(value => value.Body).HasMaxLength(ShopPolicy.BodyMaxLength);
            policy.HasOne<Owner>().WithMany().HasForeignKey(value => value.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<Order>(order =>
        {
            order.ToTable("orders", table => table.HasCheckConstraint("ck_orders_items_total", "items_total >= 0"));
            order.HasKey(value => value.Id);
            order.Property(value => value.Id).ValueGeneratedNever();
            order.Property(value => value.Code).HasMaxLength(9);
            order.HasIndex(value => value.Code).IsUnique();
            order.Property(value => value.CustomerName).HasMaxLength(120);
            order.Property(value => value.CustomerPhone).HasMaxLength(15);
            order.Property(value => value.DeliveryAddress).HasMaxLength(300);
            order.Property(value => value.Note).HasMaxLength(500);
            order.Property(value => value.InternalNote).HasMaxLength(Order.InternalNoteMaxLength);
            order.Property(value => value.CancelReason).HasMaxLength(Order.CancelReasonMaxLength);
            order.Property(value => value.CancellationKind).HasConversion<string>().HasMaxLength(20);
            order.Property(value => value.CancelReasonCode).HasConversion<string>().HasMaxLength(32);
            order.Ignore(value => value.LastTransitionAt);
            order.Property(value => value.Status).HasConversion<string>().HasMaxLength(20);
            order.Property(value => value.PaymentStatus).HasConversion<string>().HasMaxLength(20);
            order.Property(value => value.DedupeHash).HasMaxLength(64).HasDefaultValue("");
            order.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Restrict);
            order.HasIndex(value => new { value.BranchId, value.Status, value.CreatedAt });
            order.HasIndex(value => new { value.Status, value.ExpiresAt });
            order.HasIndex(value => new { value.Status, value.AbandonedAlertedAt, value.PaidRecordedAt }).HasDatabaseName("ix_orders_abandoned_scan");
            order.HasIndex(value => value.IdempotencyKey).IsUnique().HasFilter("idempotency_key IS NOT NULL");
            order.HasIndex(value => new { value.DedupeHash, value.CreatedAt });
            order.HasMany(value => value.Items).WithOne().HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Cascade);
            order.Navigation(value => value.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        builder.Entity<Payment>(payment =>
        {
            payment.ToTable("payments", table => table.HasCheckConstraint("ck_payments_amount_positive", "amount > 0"));
            payment.HasKey(value => value.Id);
            payment.HasQueryFilter(BranchScope, value => IsSystemScope
                || (CurrentOwnerId != null && value.OwnerId == CurrentOwnerId)
                || (CurrentBranchId != null && value.BranchId == CurrentBranchId));
            payment.HasIndex(value => value.SePayTransactionId).IsUnique();
            payment.HasIndex(value => new { value.BranchId, value.ReceivedAt });
            payment.Property(value => value.RawPayload).HasColumnType("jsonb");
            payment.Property(value => value.ConfirmedVia).HasConversion<string>().HasMaxLength(16);
            payment.Property(value => value.ConfirmedByRole).HasMaxLength(32);
            payment.Property(value => value.ConfirmedTelegramUsername).HasMaxLength(64);
            payment.HasOne<Order>().WithMany().HasForeignKey(value => value.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PaymentAudit>().ToTable("payment_audits");
        builder.Entity<PaymentAudit>().HasKey(value => value.Id);
        builder.Entity<DishStat>().ToTable("dish_stats");
        builder.Entity<DishStat>().HasKey(value => new { value.DishId, value.BranchId });
        builder.Entity<DishStat>().HasQueryFilter(BranchScope, value => IsSystemScope
            || (CurrentBranchId != null && value.BranchId == CurrentBranchId)
            || (CurrentOwnerId != null && Branches.Any(branch => branch.Id == value.BranchId && branch.OwnerId == CurrentOwnerId)));
        builder.Entity<OutboxMessage>().ToTable("outbox_messages");
        builder.Entity<OutboxMessage>().HasKey(value => value.Id);
        builder.Entity<OutboxMessage>().Property(value => value.Payload).HasColumnType("jsonb");
        builder.Entity<OutboxMessage>().HasIndex(value => new { value.PublishedAt, value.OccurredAt });
        builder.Entity<InboxMessage>().ToTable("inbox_messages");
        builder.Entity<InboxMessage>().HasKey(value => new { value.Consumer, value.EventId });
        builder.Entity<OperationalAlert>().ToTable("operational_alerts");
        builder.Entity<OperationalAlert>().HasKey(value => value.Id);
        builder.Entity<OperationalAlert>().HasQueryFilter(BranchScope, value => IsSystemScope
            || (CurrentBranchId != null && value.BranchId == CurrentBranchId)
            || (CurrentOwnerId != null && Branches.Any(branch => branch.Id == value.BranchId && branch.OwnerId == CurrentOwnerId)));
        builder.Entity<Notification>(notification =>
        {
            notification.ToTable("notifications");
            notification.HasKey(value => value.Id);
            notification.Property(value => value.Type).HasConversion<string>().HasMaxLength(32);
            notification.Property(value => value.Channel).HasConversion<string>().HasMaxLength(16);
            notification.Property(value => value.Status).HasConversion<string>().HasMaxLength(16);
            notification.Property(value => value.OrderCode).HasMaxLength(32);
            notification.Property(value => value.LastError).HasMaxLength(300);
            notification.HasIndex(value => new { value.BranchId, value.CreatedAt });
            notification.HasIndex(value => new { value.Channel, value.CreatedAt });
            notification.HasQueryFilter(BranchScope, value => IsSystemScope
                || (CurrentBranchId != null && value.BranchId == CurrentBranchId)
                || (CurrentOwnerId != null && Branches.Any(branch => branch.Id == value.BranchId && branch.OwnerId == CurrentOwnerId)));
        });
        builder.Entity<TelegramUpdate>(update =>
        {
            update.ToTable("telegram_updates");
            update.HasKey(value => value.UpdateId);
            update.Property(value => value.UpdateId).ValueGeneratedNever();
            update.Property(value => value.Type).HasMaxLength(32);
            update.HasIndex(value => value.ReceivedAt);
        });
        builder.Entity<TelegramDiscoveredChat>(chat =>
        {
            chat.ToTable("telegram_discovered_chats");
            chat.HasKey(value => value.ChatId);
            chat.Property(value => value.ChatId).ValueGeneratedNever();
            chat.Property(value => value.Title).HasMaxLength(255);
            chat.Property(value => value.BotStatus).HasMaxLength(32);
        });
        builder.Entity<TelegramUserLink>(link =>
        {
            link.ToTable("telegram_user_links");
            link.HasKey(value => value.UserId);
            link.Property(value => value.UserId).ValueGeneratedNever();
            link.Property(value => value.TelegramUserId).ValueGeneratedNever();
            link.Property(value => value.TelegramUsername).HasMaxLength(64);
            link.HasIndex(value => value.TelegramUserId).IsUnique();
            link.HasOne<AppUser>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<TelegramLinkCode>(code =>
        {
            code.ToTable("telegram_link_codes");
            code.HasKey(value => value.CodeHash);
            code.Property(value => value.CodeHash).HasMaxLength(64);
            code.HasIndex(value => value.UserId);
            code.HasOne<AppUser>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<TelegramMessage>(message =>
        {
            message.ToTable("telegram_messages");
            message.HasKey(value => value.Id);
            message.Property(value => value.Id).ValueGeneratedNever();
            message.HasIndex(value => new { value.ChatId, value.MessageId }).IsUnique();
            message.HasIndex(value => new { value.OrderId, value.ChatId }).IsUnique();
            message.HasOne<Order>().WithMany().HasForeignKey(value => value.OrderId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<OrderStatusChange>(change =>
        {
            change.ToTable("order_status_changes");
            change.HasKey(value => value.Id);
            change.Property(value => value.Id).ValueGeneratedNever();
            change.Property(value => value.Source).HasConversion<string>().HasMaxLength(16);
            change.Property(value => value.From).HasConversion<string>().HasMaxLength(20);
            change.Property(value => value.To).HasConversion<string>().HasMaxLength(20);
            change.Property(value => value.ReasonCode).HasConversion<string>().HasMaxLength(32);
            change.Property(value => value.Reason).HasMaxLength(Order.CancelReasonMaxLength);
            change.HasIndex(value => new { value.OrderId, value.At });
            change.HasOne<Order>().WithMany().HasForeignKey(value => value.OrderId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<BranchReceiptPrinter>(printer =>
        {
            printer.ToTable("branch_receipt_printers");
            printer.HasKey(value => value.BranchId);
            printer.Property(value => value.BranchId).ValueGeneratedNever();
            printer.Property(value => value.Target).HasMaxLength(250);
            printer.Property(value => value.KeyHash).HasMaxLength(64);
            printer.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ReceiptPrintJob>(job =>
        {
            job.ToTable("receipt_print_jobs");
            job.HasKey(value => value.Id);
            job.Property(value => value.Id).ValueGeneratedNever();
            job.Property(value => value.Target).HasMaxLength(250);
            job.HasIndex(value => new { value.BranchId, value.CreatedAt }).HasFilter("claimed_at IS NULL");
            job.HasIndex(value => value.PaymentEventId).IsUnique().HasFilter("payment_event_id IS NOT NULL");
            job.HasOne<Branch>().WithMany().HasForeignKey(value => value.BranchId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<OrderItem>(item =>
        {
            item.ToTable("order_items", table => table.HasCheckConstraint("ck_order_items_quantity", "quantity BETWEEN 1 AND 99"));
            item.HasKey(value => value.Id);
            item.Property(value => value.Id).ValueGeneratedNever();
            item.Property(value => value.DishName).HasMaxLength(Dish.NameMaxLength);
            item.Ignore(value => value.Addons);
            item.Property<string>("AddonSnapshot").HasColumnType("jsonb");
            item.HasOne<Dish>().WithMany().HasForeignKey(value => value.DishId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<OrderAccessGrant>(grant =>
        {
            grant.ToTable("order_access_grants");
            grant.HasKey(value => value.Id);
            grant.Property(value => value.Id).ValueGeneratedNever();
            grant.Property(value => value.TokenHash).HasMaxLength(64);
            grant.HasIndex(value => value.TokenHash).IsUnique();
            grant.HasIndex(value => value.OrderId);
            grant.HasOne<Order>().WithMany().HasForeignKey(value => value.OrderId).OnDelete(DeleteBehavior.Cascade);
        });
    }
    /// <summary>
    /// Ghi outbox cùng giao dịch với thay đổi đơn (EVT-01). Nơi này sở hữu <c>order.created</c> và <c>order.status_changed</c>;
    /// chuyển sang Paid và hết hạn có sự kiện riêng (<c>order.paid</c>, <c>order.expired</c>) do luồng thanh toán/Worker ghi,
    /// nên không phát thêm <c>order.status_changed</c> để mỗi chuyển trạng thái chỉ có một chủ phát.
    /// </summary>
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ChangeTracker.DetectChanges();
        foreach (Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<Order> entry in ChangeTracker.Entries<Order>().ToArray())
        {
            Order order = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                AddOrderEvent("order.created", order.CreatedAt, new
                {
                    orderId = order.Id,
                    code = order.Code,
                    branchId = order.BranchId,
                    itemsTotal = order.ItemsTotal,
                    isNextDay = order.IsNextDay,
                    createdAt = order.CreatedAt,
                });
                continue;
            }
            if (entry.State != EntityState.Modified || !entry.Property(value => value.Status).IsModified) continue;
            // Thanh toán (kể cả tự chuyển sang Accepted, ADR-0026) đã có order.paid; hết hạn đã có order.expired.
            bool paidNow = entry.Property(value => value.PaymentStatus).IsModified
                && entry.Property(value => value.PaymentStatus).OriginalValue == PaymentStatus.Unpaid
                && order.PaymentStatus != PaymentStatus.Unpaid;
            if (paidNow || order.Status == OrderStatus.Paid || order.CancellationKind == CancellationKind.Expired) continue;
            DateTimeOffset at = order.LastTransitionAt ?? order.CancelledAt ?? DateTimeOffset.UtcNow;
            AddOrderEvent("order.status_changed", at, new
            {
                orderId = order.Id,
                code = order.Code,
                branchId = order.BranchId,
                from = entry.Property(value => value.Status).OriginalValue.ToString(),
                to = order.Status.ToString(),
                occurredAt = at,
            });
        }
        return base.SaveChangesAsync(cancellationToken);
    }

    private void AddOrderEvent(string type, DateTimeOffset occurredAt, object data) => OutboxMessages.Add(new()
    {
        Id = Guid.CreateVersion7(),
        Type = type,
        OccurredAt = occurredAt,
        Payload = JsonSerializer.Serialize(data),
    });

    async Task IUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken) => await SaveChangesAsync(cancellationToken);

    async Task IUnitOfWork.ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction = await Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await work(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            ChangeTracker.Clear();
            throw;
        }
    }
}
