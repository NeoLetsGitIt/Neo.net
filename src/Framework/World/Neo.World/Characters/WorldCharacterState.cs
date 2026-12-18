namespace Neo.World.Characters;

/// <summary>
/// 존 서버 메모리의 캐릭터 (§7 "존 서버 메모리 → DB", write-behind). 게임 코드는 <see cref="Update"/> 안에서 바꾼다 — 바뀐 캐릭터만 저장한다.
/// 위치는 존이 갖고 있다가 저장할 때(주기 · 퇴장 · 존 이동) 옮겨 적는다.
/// </summary>
public sealed class WorldCharacterState
{
    private readonly Lock _gate = new();
    private long _changes;
    private long _savedChanges;

    internal WorldCharacterState(CharacterRecord record)
    {
        Id = record.Id;
        UserId = record.UserId;
        Name = record.Name;
        MapId = record.MapId;
        X = record.X;
        Z = record.Z;
        Level = record.Level;
        Exp = record.Exp;
        Progress = CharacterProgress.FromJson(record.Progress);
        Version = record.Version;
    }

    public Guid Id { get; }

    /// <summary>월드 · 원장에서 쓰는 캐릭터 ID (Guid 32자리) — 원장 소유자 ID 이기도 하다.</summary>
    public string CharacterId => Id.ToString("N");

    public string UserId { get; }

    public string Name { get; }

    public int MapId { get; private set; }

    public float X { get; private set; }

    public float Z { get; private set; }

    /// <summary><see cref="Update"/> 안에서만 바꾼다.</summary>
    public int Level { get; set; }

    /// <summary><see cref="Update"/> 안에서만 바꾼다.</summary>
    public long Exp { get; set; }

    /// <summary><see cref="Update"/> 안에서만 바꾼다.</summary>
    public CharacterProgress Progress { get; }

    /// <summary>DB 에 마지막으로 저장된(또는 읽은) 버전.</summary>
    public long Version { get; private set; }

    /// <summary>저장하지 않은 변경이 있다.</summary>
    public bool IsDirty
    {
        get
        {
            lock (_gate)
            {
                return _changes != _savedChanges;
            }
        }
    }

    /// <summary>다른 곳이 먼저 저장해(버전 충돌) 이 서버의 상태를 더는 저장하지 않는다.</summary>
    public bool Conflicted { get; private set; }

    /// <summary>진행을 바꾼다 (레벨 · 경험치 · 퀘스트 · 스킬 · 장비 · 귀속 인벤토리). 다음 저장에 들어간다.</summary>
    public void Update(Action<WorldCharacterState> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            change(this);
            _changes++;
        }
    }

    /// <summary>진행을 읽는다 (다른 스레드가 <see cref="Update"/> 하는 중에도 일관되게 — 바꾸지 않으므로 저장 대상이 되지 않는다).</summary>
    public T Read<T>(Func<WorldCharacterState, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate)
        {
            return read(this);
        }
    }

    /// <summary>퇴장 · 존 이동 · 종료 저장을 시작했다 — 이 서버에서는 더 바꾸지 · 주기 저장하지 않는다 (잠금을 넘긴 뒤 옛 위치로 덮어쓰지 않게).</summary>
    internal bool Closed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    private bool _closed;

    /// <summary>마지막 위치를 적고 닫는다 (퇴장 저장 직전). 위치가 없으면 지금 위치 그대로.</summary>
    internal void Close(int? mapId = null, float x = -1, float z = -1)
    {
        lock (_gate)
        {
            if (mapId is { } map)
            {
                Move(map, x, z);
            }

            _closed = true;
        }
    }

    /// <summary>주기 저장의 위치 — 닫혔으면 무시한다 (false).</summary>
    internal bool TrySetPosition(int mapId, float x, float z)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            Move(mapId, x, z);
            return true;
        }
    }

    internal void SetPosition(int mapId, float x, float z)
    {
        lock (_gate)
        {
            Move(mapId, x, z);
        }
    }

    private void Move(int mapId, float x, float z)
    {
        if (mapId == MapId && x == X && z == Z)
        {
            return;
        }

        MapId = mapId;
        X = x;
        Z = z;
        _changes++;
    }

    internal (CharacterSnapshot Snapshot, long Changes) Snapshot()
    {
        lock (_gate)
        {
            return (new CharacterSnapshot(Id, Version, MapId, X, Z, Level, Exp, Progress.ToJson()), _changes);
        }
    }

    internal void Saved(long version, long changes)
    {
        lock (_gate)
        {
            Version = version;
            _savedChanges = changes;
        }
    }

    internal void MarkConflicted() => Conflicted = true;
}
