using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Branches;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Common;
using Bepthaymao.Domain.Orders;
using FluentValidation;

namespace Bepthaymao.Application.Orders;

public sealed record GetOrderQuery(string Code, string? Phone, IReadOnlyList<string> AccessTokens) : IQuery<OrderTrackingDto>;

public sealed record CancelOrderCommand(string Code, string? Phone, IReadOnlyList<string> AccessTokens) : ICommand<OrderDto>;

/// <summary>Khách đổi mã đơn + số điện thoại lấy cookie btm_don (xem/hủy đơn mà không cần phone trên URL).</summary>
public sealed record GrantOrderAccessCommand(string Code, string Phone) : ICommand<IssuedOrderAccess>;

internal sealed class GrantOrderAccessCommandValidator : AbstractValidator<GrantOrderAccessCommand>
{
    public GrantOrderAccessCommandValidator()
    {
        RuleFor(command => command.Phone).NotEmpty().WithMessage("Nhập số điện thoại.").MaximumLength(20).WithMessage("Số điện thoại tối đa 20 ký tự.");
    }
}

/// <summary>
/// Quản lý: đơn cơ sở mình (không nhận branchId). Owner: mọi cơ sở của mình hoặc một cơ sở; branchId của Owner khác trả 403 (FR-003a).
/// </summary>
public sealed record ListOrdersQuery(Guid? BranchId, OrderStatus? Status, PaymentStatus? PaymentStatus, int Page) : IQuery<IReadOnlyList<OrderDto>>;

public sealed record AuthorizeOrderWatchQuery(string Code, string? Phone, IReadOnlyList<string> AccessTokens) : IQuery<Guid>;

internal sealed class AuthorizeOrderWatchQueryHandler(IOrderStore store, IOrderAccessGrants grants)
    : IQueryHandler<AuthorizeOrderWatchQuery, Guid>
{
    public async Task<Guid> Handle(AuthorizeOrderWatchQuery query, CancellationToken cancellationToken)
    {
        Order order = await PublicOrderAccess.FindAsync(store, grants, query.Code, query.Phone, query.AccessTokens, cancellationToken);
        return order.Id;
    }
}

internal static class PublicOrderAccess
{
    /// <summary>Sai mã, sai số điện thoại, token sai/hết hạn/của đơn khác và đơn không tồn tại đều trả cùng một 404 (không lộ tồn tại, K5).</summary>
    public static async Task<Order> FindAsync(IOrderStore store, IOrderAccessGrants grants, string code, string? phone,
        IReadOnlyList<string> accessTokens, CancellationToken cancellationToken)
    {
        Order? order = await store.FindByCodeAsync(OrderCodes.Normalize(code), cancellationToken);
        bool phoneMatches = !string.IsNullOrWhiteSpace(phone) && PhoneNumbers.SameNumber(order?.CustomerPhone ?? "0000000000", phone);
        bool tokenMatches = await grants.AllowsAsync(order?.Id ?? Guid.Empty, accessTokens, cancellationToken);
        return order is not null && (phoneMatches || tokenMatches) ? order : throw new NotFoundException();
    }
}

internal sealed class GetOrderQueryHandler(IOrderStore store, IOrderAccessGrants grants, IPaymentQrService qr, TimeProvider clock)
    : IQueryHandler<GetOrderQuery, OrderTrackingDto>
{
    public async Task<OrderTrackingDto> Handle(GetOrderQuery query, CancellationToken cancellationToken)
    {
        Order order = await PublicOrderAccess.FindAsync(store, grants, query.Code, query.Phone, query.AccessTokens, cancellationToken);
        OrderBranchInfo branch = (await store.BranchesAsync([order.BranchId], cancellationToken))[order.BranchId];
        string? bank = order.PaymentBankCode ?? branch.BankCode;
        string? account = order.PaymentAccountNo ?? branch.BankAccountNo;
        PaymentDto? payment = order.IsPaymentOpen(clock.GetUtcNow()) && bank is not null && account is not null
            ? new(qr.CreateQrUrl(bank, account, order.ItemsTotal, PaymentTransfer.ContentFor(order.Code), branch.QrProvider),
                order.ItemsTotal, PaymentTransfer.ContentFor(order.Code), order.ExpiresAt)
            : null;
        return new(order.ToDto(branch.Name, includeCustomer: false), payment);
    }
}

internal sealed class GrantOrderAccessCommandHandler(IOrderStore store, IOrderAccessGrants grants, IUnitOfWork unitOfWork)
    : ICommandHandler<GrantOrderAccessCommand, IssuedOrderAccess>
{
    public async Task<IssuedOrderAccess> Handle(GrantOrderAccessCommand command, CancellationToken cancellationToken)
    {
        // Chỉ nhận phone, không nhận token: không cho dùng cookie đang có để đổi lấy cookie khác.
        Order order = await PublicOrderAccess.FindAsync(store, grants, command.Code, command.Phone, [], cancellationToken);
        IssuedOrderAccess access = grants.Issue(order.Id);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return access;
    }
}

internal sealed class CancelOrderCommandHandler(IOrderStore store, IOrderAccessGrants grants, IUnitOfWork unitOfWork, TimeProvider clock)
    : ICommandHandler<CancelOrderCommand, OrderDto>
{
    public async Task<OrderDto> Handle(CancelOrderCommand command, CancellationToken cancellationToken)
    {
        Order? result = null;
        await unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            await store.LockOrderAsync(OrderCodes.Normalize(command.Code), ct);
            Order order = await PublicOrderAccess.FindAsync(store, grants, command.Code, command.Phone, command.AccessTokens, ct);
            try { order.CancelByCustomer(clock.GetUtcNow()); }
            catch (DomainRuleException) { throw new ConflictException("status", "Đơn này không còn hủy được. Liên hệ cơ sở nếu cần đổi."); }
            await unitOfWork.SaveChangesAsync(ct);
            result = order;
        }, cancellationToken);
        Order order = result!;
        OrderBranchInfo branch = (await store.BranchesAsync([order.BranchId], cancellationToken))[order.BranchId];
        return order.ToDto(branch.Name, includeCustomer: false);
    }
}

/// <summary>Trang đơn cho danh sách admin: lọc ngày theo giờ Việt Nam, tìm theo mã đơn, số điện thoại, tên khách.</summary>
public sealed record SearchOrdersQuery(Guid? BranchId, OrderStatus? Status, PaymentStatus? PaymentStatus, DateOnly? From, DateOnly? To,
    string? Q, int Skip, int Take) : IQuery<OrderPageDto>;

internal sealed class SearchOrdersQueryHandler(ICurrentUser currentUser, IBranchRepository branches, IOrderStore store)
    : IQueryHandler<SearchOrdersQuery, OrderPageDto>
{
    public async Task<OrderPageDto> Handle(SearchOrdersQuery query, CancellationToken cancellationToken)
    {
        Guid? branchId = await ListOrdersQueryHandler.ScopeAsync(currentUser, branches, query.BranchId, cancellationToken);
        OrderSearch search = new(branchId, query.Status, query.PaymentStatus, StartOf(query.From), StartOf(query.To?.AddDays(1)), query.Q);
        (IReadOnlyList<Order> orders, int total) = await store.SearchAsync(search, query.Skip, query.Take, cancellationToken);
        IReadOnlyDictionary<Guid, OrderBranchInfo> names = await store.BranchesAsync(orders.Select(order => order.BranchId).Distinct(), cancellationToken);
        return new([.. orders.Select(order => order.ToDto(names.TryGetValue(order.BranchId, out OrderBranchInfo? info) ? info.Name : "", includeCustomer: true))],
            total);
    }

    private static DateTimeOffset? StartOf(DateOnly? day)
    {
        if (day is not DateOnly value) return null;
        DateTimeOffset local = OpeningHours.ToLocal(DateTimeOffset.UtcNow);
        DateTimeOffset start = new(value.ToDateTime(TimeOnly.MinValue), local.Offset);
        return start.ToUniversalTime();
    }
}

internal sealed class ListOrdersQueryHandler(ICurrentUser currentUser, IBranchRepository branches, IOrderStore store)
    : IQueryHandler<ListOrdersQuery, IReadOnlyList<OrderDto>>
{
    private const int _pageSize = 20;

    public async Task<IReadOnlyList<OrderDto>> Handle(ListOrdersQuery query, CancellationToken cancellationToken)
    {
        Guid? branchId = await ScopeAsync(currentUser, branches, query.BranchId, cancellationToken);
        IReadOnlyList<Order> orders = await store.ListAsync(branchId, query.Status, query.PaymentStatus, Math.Max(1, query.Page), _pageSize, cancellationToken);
        IReadOnlyDictionary<Guid, OrderBranchInfo> names = await store.BranchesAsync(orders.Select(order => order.BranchId).Distinct(), cancellationToken);
        return [.. orders.Select(order => order.ToDto(names.TryGetValue(order.BranchId, out OrderBranchInfo? info) ? info.Name : "", includeCustomer: true))];
    }

    /// <summary>Quản lý bị khóa vào cơ sở mình; Owner chỉ chọn được cơ sở của mình (khác → 403).</summary>
    internal static async Task<Guid?> ScopeAsync(ICurrentUser currentUser, IBranchRepository branches, Guid? requested,
        CancellationToken cancellationToken)
    {
        if (currentUser.BranchId is Guid managerBranch) return managerBranch;
        Guid ownerId = currentUser.OwnerId ?? throw new ForbiddenException();
        if (requested is Guid id)
        {
            Branch? branch = await branches.FindAsync(id, cancellationToken);
            if (branch is null || branch.OwnerId != ownerId) throw new ForbiddenException();
        }
        return requested;
    }
}
