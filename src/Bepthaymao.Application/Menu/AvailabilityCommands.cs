using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Application.Abstractions.Security;
using Bepthaymao.Application.Branches;
using Bepthaymao.Domain.Branches;
using Bepthaymao.Domain.Menu;

namespace Bepthaymao.Application.Menu;

/// <summary>Quản lý: món chung kèm tình trạng ở cơ sở trong claim. Owner: một cơ sở của mình (FR-003a).</summary>
public sealed record ListBranchDishesQuery(Guid? BranchId) : IQuery<IReadOnlyList<BranchDishDto>>;

public sealed record SetDishAvailabilityCommand(Guid? BranchId, Guid DishId, bool IsAvailable) : ICommand<BranchDishDto>;

/// <summary>Kiểu hẹn tự bật lại khi tắt hàng loạt.</summary>
public enum ReenableMode { None, NextOpening, At }

/// <summary>
/// Bật/tắt nhiều món ở một cơ sở: các món chỉ định, hoặc cả nhóm món, hoặc toàn bộ món (không chỉ định gì).
/// Tắt có thể hẹn tự bật lại lúc mở cửa lần tới hoặc tại một mốc giờ.
/// </summary>
public sealed record SetDishesAvailabilityCommand(Guid? BranchId, IReadOnlyList<Guid>? DishIds, Guid? CategoryId, bool IsAvailable,
    ReenableMode Reenable, DateTimeOffset? ReenableAt) : ICommand<BulkAvailabilityResult>;

public sealed record BulkAvailabilityResult(int Changed, DateTimeOffset? ReenableAt);

internal sealed class ListBranchDishesQueryHandler(ICurrentUser currentUser, IBranchRepository branches, IMenuStore store)
    : IQueryHandler<ListBranchDishesQuery, IReadOnlyList<BranchDishDto>>
{
    public async Task<IReadOnlyList<BranchDishDto>> Handle(ListBranchDishesQuery query, CancellationToken cancellationToken)
    {
        Branch branch = await BranchAccess.ResolveAsync(currentUser, branches, query.BranchId, cancellationToken);
        IReadOnlyList<Dish> dishes = await store.ListDishesAsync(branch.OwnerId, cancellationToken);
        Dictionary<Guid, BranchDish> states = (await store.ListBranchStatesAsync(branch.Id, cancellationToken))
            .ToDictionary(state => state.DishId);
        return [.. MenuRules.Ordered(dishes).Select(dish => ToDto(branch.Id, dish, states.GetValueOrDefault(dish.Id)))];
    }

    internal static BranchDishDto ToDto(Guid branchId, Dish dish, BranchDish? state) =>
        new(dish.Id, branchId, dish.Name, dish.Price, dish.ImageUrl, dish.Category, state?.IsAvailable ?? true, OwnerDishMapper.Category(dish),
            state is { IsAvailable: false } ? state.ReenableAt : null);
}

internal sealed class SetDishAvailabilityCommandHandler(ICurrentUser currentUser, IBranchRepository branches, IMenuStore store,
    IUnitOfWork unitOfWork, TimeProvider clock) : ICommandHandler<SetDishAvailabilityCommand, BranchDishDto>
{
    public async Task<BranchDishDto> Handle(SetDishAvailabilityCommand command, CancellationToken cancellationToken)
    {
        Branch branch = await BranchAccess.ResolveAsync(currentUser, branches, command.BranchId, cancellationToken);
        Dish? dish = await store.FindDishAsync(command.DishId, cancellationToken);
        if (dish is null || dish.OwnerId != branch.OwnerId) throw new NotFoundException();
        DateTimeOffset now = clock.GetUtcNow();
        BranchDish? state = await store.FindBranchStateAsync(branch.Id, dish.Id, cancellationToken);
        if (state is null) store.AddBranchState(state = BranchDish.Create(branch.Id, dish.Id, command.IsAvailable, now));
        else state.SetAvailable(command.IsAvailable, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return ListBranchDishesQueryHandler.ToDto(branch.Id, dish, state);
    }
}

internal sealed class SetDishesAvailabilityCommandHandler(ICurrentUser currentUser, IBranchRepository branches, IMenuStore store,
    IUnitOfWork unitOfWork, TimeProvider clock) : ICommandHandler<SetDishesAvailabilityCommand, BulkAvailabilityResult>
{
    private static readonly TimeSpan _maxDelay = TimeSpan.FromDays(31);

    public async Task<BulkAvailabilityResult> Handle(SetDishesAvailabilityCommand command, CancellationToken cancellationToken)
    {
        Branch branch = await BranchAccess.ResolveAsync(currentUser, branches, command.BranchId, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset? reenableAt = command.IsAvailable ? null : command.Reenable switch
        {
            ReenableMode.NextOpening => NextOpening(branch.OpenTime, now),
            ReenableMode.At when command.ReenableAt is { } at && at > now && at - now <= _maxDelay => at.ToUniversalTime(),
            ReenableMode.At => throw new ValidationException(new Dictionary<string, string[]>
            { ["reenableAt"] = ["Giờ tự bật lại phải ở tương lai và trong vòng 31 ngày."] }),
            _ => null,
        };
        IReadOnlyList<Dish> dishes = await store.ListDishesAsync(branch.OwnerId, cancellationToken);
        HashSet<Guid>? ids = command.DishIds is { Count: > 0 } chosen ? [.. chosen] : null;
        List<Dish> targets = [.. dishes.Where(dish => (ids is null || ids.Contains(dish.Id))
            && (command.CategoryId is not Guid category || dish.CategoryId == category))];
        if (ids is not null && targets.Count != ids.Count) throw new NotFoundException();
        Dictionary<Guid, BranchDish> states = (await store.ListBranchStatesAsync(branch.Id, cancellationToken)).ToDictionary(state => state.DishId);
        foreach (Dish dish in targets)
        {
            if (states.TryGetValue(dish.Id, out BranchDish? state)) state.SetAvailable(command.IsAvailable, now, reenableAt);
            else
            {
                BranchDish created = BranchDish.Create(branch.Id, dish.Id, command.IsAvailable, now);
                created.SetAvailable(command.IsAvailable, now, reenableAt);
                store.AddBranchState(created);
            }
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new(targets.Count, reenableAt);
    }

    /// <summary>Giờ mở cửa kế tiếp theo giờ Việt Nam: hôm nay nếu chưa tới giờ mở, ngược lại ngày mai.</summary>
    internal static DateTimeOffset NextOpening(TimeOnly open, DateTimeOffset now)
    {
        DateTimeOffset local = Orders.OpeningHours.ToLocal(now);
        DateTime candidate = DateOnly.FromDateTime(local.DateTime).ToDateTime(open);
        if (candidate <= local.DateTime) candidate = candidate.AddDays(1);
        return new DateTimeOffset(candidate, local.Offset).ToUniversalTime();
    }
}

internal static class BranchAccess
{
    /// <summary>
    /// Quản lý luôn dùng cơ sở trong claim (không nhận branchId). Owner phải chỉ định cơ sở và cơ sở phải thuộc mình:
    /// filter BranchScope trả null cho cơ sở của Owner khác nên kết quả là 404, khớp D-13.
    /// </summary>
    public static async Task<Branch> ResolveAsync(ICurrentUser user, IBranchRepository branches, Guid? requestedBranchId,
        CancellationToken cancellationToken)
    {
        if (user.BranchId is Guid managerBranch && requestedBranchId is null)
            return await branches.FindAsync(managerBranch, cancellationToken) ?? throw new NotFoundException();
        Guid ownerId = user.OwnerId ?? throw new ForbiddenException();
        Guid branchId = requestedBranchId ?? throw new ForbiddenException();
        Branch branch = await branches.FindAsync(branchId, cancellationToken) ?? throw new NotFoundException();
        return branch.OwnerId == ownerId ? branch : throw new ForbiddenException();
    }
}
