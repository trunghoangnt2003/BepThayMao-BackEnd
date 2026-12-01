using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Abstractions.Messaging;
using Bepthaymao.Application.Abstractions.Persistence;
using Bepthaymao.Domain.Orders;
using FluentValidation;

namespace Bepthaymao.Application.Orders;

public sealed record SetOrderInternalNoteCommand(Guid OrderId, string? InternalNote) : ICommand<OrderDto>;

internal sealed class SetOrderInternalNoteValidator : AbstractValidator<SetOrderInternalNoteCommand>
{
    public SetOrderInternalNoteValidator() => RuleFor(command => command.InternalNote).MaximumLength(Order.InternalNoteMaxLength);
}

internal sealed class SetOrderInternalNoteHandler(IOrderStore store, IUnitOfWork unitOfWork)
    : ICommandHandler<SetOrderInternalNoteCommand, OrderDto>
{
    public async Task<OrderDto> Handle(SetOrderInternalNoteCommand command, CancellationToken cancellationToken)
    {
        Order order = await store.FindByIdAsync(command.OrderId, cancellationToken) ?? throw new NotFoundException();
        order.SetInternalNote(command.InternalNote);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        IReadOnlyDictionary<Guid, OrderBranchInfo> branches = await store.BranchesAsync([order.BranchId], cancellationToken);
        return order.ToDto(branches.TryGetValue(order.BranchId, out OrderBranchInfo? branch) ? branch.Name : "", includeCustomer: true);
    }
}
