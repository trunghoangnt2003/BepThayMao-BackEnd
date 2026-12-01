using System.Text;
using Bepthaymao.Domain.Common;

namespace Bepthaymao.Domain.Staff;

public sealed class StaffRole
{
    private StaffRole() { }
    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public string? DefaultKind { get; private set; }
    public string[] Permissions { get; private set; } = [];
    /// <summary>Xóa mềm: giữ dòng để vai trò mặc định không bị tạo lại.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    public void Delete(DateTimeOffset at) => DeletedAt ??= at.ToUniversalTime();

    public static StaffRole Create(Guid ownerId, string name, IReadOnlyList<string> permissions, string? defaultKind = null)
    {
        if (ownerId == Guid.Empty) throw new DomainRuleException("ownerId", "Chủ chuỗi không hợp lệ.");
        StaffRole role = new() { Id = Guid.CreateVersion7(), OwnerId = ownerId, DefaultKind = defaultKind };
        role.Update(name, permissions);
        return role;
    }

    public void Update(string name, IReadOnlyList<string> permissions)
    {
        string value = (name?.Trim() ?? "").Normalize(NormalizationForm.FormKC);
        if (value.Length is 0 or > 60 || value.Any(char.IsControl)) throw new DomainRuleException("name", "Tên vai trò dài từ 1 đến 60 ký tự.");
        Name = value;
        NormalizedName = value.ToUpperInvariant();
        Permissions = [.. permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}

public sealed class StaffBranchAssignment
{
    public Guid UserId { get; init; }
    public Guid BranchId { get; init; }
}

/// <summary>Không ghi mật khẩu hoặc token trong audit phân quyền.</summary>
public sealed class StaffAccessAudit
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public Guid ActorUserId { get; init; }
    public Guid TargetId { get; init; }
    public string Action { get; init; } = "";
    public string Before { get; init; } = "{}";
    public string After { get; init; } = "{}";
    public DateTimeOffset CreatedAt { get; init; }
}
