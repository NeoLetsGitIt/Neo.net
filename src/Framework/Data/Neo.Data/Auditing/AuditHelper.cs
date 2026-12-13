using Neo.Core.Abstractions;
using Neo.Core.Domain;

namespace Neo.Data.Auditing;

/// <summary>모든 저장소 구현이 공유하는 감사/소프트 삭제 처리.</summary>
public static class AuditHelper
{
    public static void OnCreated(object entity, IClock clock, ICurrentUser user)
    {
        if (entity is not IAuditable a) return;
        a.CreatedAtUtc = clock.UtcNow;
        a.CreatedBy = user.UserId;
    }

    public static void OnUpdated(object entity, IClock clock, ICurrentUser user)
    {
        if (entity is not IAuditable a) return;
        a.UpdatedAtUtc = clock.UtcNow;
        a.UpdatedBy = user.UserId;
    }

    /// <summary>엔터티가 소프트 삭제 대상이면 표시하고 true 를 반환한다.</summary>
    public static bool TrySoftDelete(object entity, IClock clock, ICurrentUser user)
    {
        if (entity is not ISoftDeletable s) return false;
        s.IsDeleted = true;
        s.DeletedAtUtc = clock.UtcNow;
        s.DeletedBy = user.UserId;
        return true;
    }
}
