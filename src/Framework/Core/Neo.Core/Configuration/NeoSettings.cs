namespace Neo.Core.Configuration;

/// <summary>
/// 서비스를 끄지 않고 다시 읽는 설정 파일들 (업무 값 · 문구). 모두 읽어 검사한 뒤 한꺼번에 바꾼다 —
/// 하나라도 잘못되었으면 아무것도 바꾸지 않고 쓰던 값으로 계속 돈다.
/// 웹 서버에서는 AddNeoRules · AddNeoTexts 가 스스로 등록하고, 이 클래스를 주입받아 <see cref="Reload"/> 를 부른다.
/// </summary>
public sealed class NeoSettings
{
    /// <summary>읽어서 검사까지 마친 파일. <paramref name="Apply"/> 는 바꿔 끼우기만 하고 실패하지 않아야 한다.</summary>
    /// <param name="Changed">지금 쓰는 내용과 다른지</param>
    /// <param name="Apply">새 내용으로 바꾼다</param>
    public sealed record Prepared(bool Changed, Action Apply);

    /// <param name="Applied">바꾼 파일 (달라진 것만). <see cref="Check"/> 에서는 바꿀 파일</param>
    /// <param name="Problems">잘못된 곳. 하나라도 있으면 바꾼 것이 없다</param>
    public sealed record Result(IReadOnlyList<string> Applied, IReadOnlyList<string> Problems)
    {
        public bool Succeeded => Problems.Count == 0;
    }

    private readonly Lock _lock = new();
    private readonly List<(string Name, Func<Prepared> Prepare)> _files = [];

    /// <param name="name">결과에 적을 파일 이름</param>
    /// <param name="prepare">파일을 읽고 검사한다. 잘못되었으면 까닭을 적은 예외를 던진다</param>
    public void Add(string name, Func<Prepared> prepare)
    {
        lock (_lock) _files.Add((name, prepare));
    }

    /// <summary>모두 다시 읽어 검사하고, 잘못된 것이 없을 때만 바꾼다.</summary>
    public Result Reload() => Run(apply: true);

    /// <summary>읽고 검사만 한다.</summary>
    public Result Check() => Run(apply: false);

    private Result Run(bool apply)
    {
        lock (_lock)
        {
            var ready = new List<(string Name, Action Apply)>();
            var problems = new List<string>();
            foreach (var (name, prepare) in _files)
            {
                try
                {
                    var file = prepare();
                    if (file.Changed) ready.Add((name, file.Apply));
                }
                catch (Exception e)
                {
                    var reason = e.GetBaseException().Message;
                    problems.Add(reason.Contains(name, StringComparison.Ordinal) ? reason : $"{name}: {reason}");
                }
            }

            if (problems.Count > 0) return new([], problems);
            if (apply)
                foreach (var file in ready) file.Apply();
            return new([.. ready.Select(f => f.Name)], []);
        }
    }
}
