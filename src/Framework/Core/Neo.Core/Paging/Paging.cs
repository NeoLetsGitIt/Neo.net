namespace Neo.Core.Paging;

/// <summary>페이지 요청. Page 는 1부터 시작한다.</summary>
public sealed record PageRequest(int Page = 1, int Size = 20)
{
    public const int MaxSize = 500;

    public int Page { get; init; } = Page < 1 ? 1 : Page;

    public int Size { get; init; } = Size < 1 ? 20 : Math.Min(Size, MaxSize);

    public int Skip => (Page - 1) * Size;
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int Size, long TotalCount)
{
    public int TotalPages => Size == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)Size);

    public bool HasPrevious => Page > 1;

    public bool HasNext => Page < TotalPages;

    public PagedResult<TOut> Map<TOut>(Func<T, TOut> map)
        => new(Items.Select(map).ToList(), Page, Size, TotalCount);

    public static PagedResult<T> Empty(PageRequest request) => new(Array.Empty<T>(), request.Page, request.Size, 0);
}
