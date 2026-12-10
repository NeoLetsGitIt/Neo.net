namespace Neo.Core.Abstractions;

/// <summary>
/// 사용자별 데이터(엔티티 XML 의 소유자 필드 <c>owner="true"</c>)를 다룰 때 지금 누구의 행인지.
/// 생성 저장소(EF · 저장 프로시저)가 이 값으로 추가할 행의 소유자를 정하고 조회 · 수정 · 삭제를 거른다.
/// </summary>
/// <param name="UserId">소유자 — 추가하는 행에 들어가고, 조회는 이 사용자의 행만. <see cref="All"/> 이면 null 일 수 있다.</param>
/// <param name="All">모든 사용자의 행을 다룬다 (관리 기능 · 백그라운드 작업). 추가에는 <paramref name="UserId"/> 가 필요하다.</param>
public readonly record struct DataOwner(string? UserId, bool All)
{
    /// <summary>로그인하지 않았고 범위도 정하지 않았다 — 생성 저장소는 Unauthorized 를 돌려준다.</summary>
    public bool IsAnonymous => !All && UserId is null;
}

/// <summary>
/// 생성 저장소가 따르는 소유자 범위. 기본은 로그인 사용자(<see cref="ICurrentUser.UserId"/>)이고, 손코드가 잠시 바꿀 수 있다:
/// <code>
/// using (owners.All()) { … }          // 관리자 화면 · 집계: 모든 사용자의 행 (권한 검사는 호출한 쪽이 한다)
/// using (owners.As(userId)) { … }     // 시드 · 백그라운드 작업 · 가입 훅: 그 사용자로
/// </code>
/// 범위는 DI 범위(요청) 안에서만 유효하고, 겹쳐 쓰면 안쪽이 이긴다 (Dispose 하면 바깥 범위로 돌아간다).
/// </summary>
public interface IOwnerScope
{
    /// <summary>지금 범위의 소유자.</summary>
    DataOwner Current { get; }

    /// <summary>모든 사용자의 행을 다루는 범위 — 소유자로 거르지 않는다. 이 안에서 추가하려면 <see cref="As"/> 를 겹친다.</summary>
    IDisposable All();

    /// <summary>지정한 사용자(회원 ID)로 다루는 범위 — 로그인하지 않은 작업(시드 · 가입 훅 · 예약 작업)에서 쓴다.</summary>
    IDisposable As(string userId);
}

/// <summary><see cref="IOwnerScope"/> 기본 구현 (Scoped). 범위 밖에서는 <see cref="ICurrentUser"/> 를 따른다.</summary>
public sealed class OwnerScope(ICurrentUser user) : IOwnerScope
{
    private readonly Stack<DataOwner> _scopes = new();

    public DataOwner Current
    {
        get
        {
            lock (_scopes)
            {
                return _scopes.Count > 0 ? _scopes.Peek() : new DataOwner(user.UserId, false);
            }
        }
    }

    public IDisposable All() => Push(new DataOwner(null, true));

    public IDisposable As(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Push(new DataOwner(userId, false));
    }

    private Pop Push(DataOwner owner)
    {
        lock (_scopes)
        {
            _scopes.Push(owner);
            return new Pop(this, _scopes.Count);
        }
    }

    private sealed class Pop(OwnerScope scope, int depth) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (scope._scopes)
            {
                // 바깥 범위를 먼저 닫았더라도 이 범위와 그 안쪽만 걷어 낸다
                while (scope._scopes.Count >= depth) scope._scopes.Pop();
            }
        }
    }
}
