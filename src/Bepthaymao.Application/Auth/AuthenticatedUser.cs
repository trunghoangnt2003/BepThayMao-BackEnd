namespace Bepthaymao.Application.Auth;

public sealed record AuthenticatedUser(Guid Id, string UserName, UserRole Role, Guid? OwnerId, Guid? BranchId, long AccessVersion = 0, StaffAccessDto? Access = null);
