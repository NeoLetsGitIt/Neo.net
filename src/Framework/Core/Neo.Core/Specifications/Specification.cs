using System.Linq.Expressions;

namespace Neo.Core.Specifications;

/// <summary>두 번째부터의 정렬 기준.</summary>
public sealed record ThenByClause<T>(Expression<Func<T, object>> Key, bool Descending);

/// <summary>
/// 조회 조건(필터, 정렬, 포함, 페이징)을 캡슐화한다.
/// 저장소 구현(EF/메모리/파일)과 무관하게 동일한 조회 로직을 재사용할 수 있다.
/// </summary>
public interface ISpecification<T>
{
    Expression<Func<T, bool>>? Criteria { get; }
    IReadOnlyList<Expression<Func<T, object>>> Includes { get; }
    IReadOnlyList<string> IncludeStrings { get; }
    Expression<Func<T, object>>? OrderBy { get; }
    Expression<Func<T, object>>? OrderByDescending { get; }

    /// <summary><see cref="OrderBy"/> · <see cref="OrderByDescending"/> 값이 같을 때의 정렬 기준 (차례대로).</summary>
    IReadOnlyList<ThenByClause<T>> ThenBy => [];
    int? Skip { get; }
    int? Take { get; }
    bool AsNoTracking { get; }
}

public abstract class Specification<T> : ISpecification<T>
{
    private readonly List<Expression<Func<T, object>>> _includes = new();
    private readonly List<string> _includeStrings = new();
    private readonly List<ThenByClause<T>> _thenBy = new();
    private Func<T, bool>? _compiled;

    public Expression<Func<T, bool>>? Criteria { get; private set; }
    public IReadOnlyList<Expression<Func<T, object>>> Includes => _includes;
    public IReadOnlyList<string> IncludeStrings => _includeStrings;
    public Expression<Func<T, object>>? OrderBy { get; private set; }
    public Expression<Func<T, object>>? OrderByDescending { get; private set; }
    public IReadOnlyList<ThenByClause<T>> ThenBy => _thenBy;
    public int? Skip { get; private set; }
    public int? Take { get; private set; }
    public bool AsNoTracking { get; private set; }

    /// <summary>조건을 추가한다. 여러 번 호출하면 AND 로 결합된다.</summary>
    protected void Where(Expression<Func<T, bool>> criteria)
    {
        Criteria = Criteria is null ? criteria : Criteria.AndAlso(criteria);
        _compiled = null;
    }

    protected void Include(Expression<Func<T, object>> include) => _includes.Add(include);

    protected void Include(string navigationPath) => _includeStrings.Add(navigationPath);

    protected void ApplyOrderBy(Expression<Func<T, object>> orderBy) => OrderBy = orderBy;

    protected void ApplyOrderByDescending(Expression<Func<T, object>> orderBy) => OrderByDescending = orderBy;

    /// <summary>앞의 정렬 값이 같을 때의 다음 기준. 여러 번 부르면 차례대로 이어진다 (<see cref="ApplyOrderBy"/> 없이 부르면 첫 기준이 된다). 마지막 기준은 저장소가 키로 넣는다.</summary>
    protected void ApplyThenBy(Expression<Func<T, object>> key) => _thenBy.Add(new ThenByClause<T>(key, Descending: false));

    /// <inheritdoc cref="ApplyThenBy"/>
    protected void ApplyThenByDescending(Expression<Func<T, object>> key) => _thenBy.Add(new ThenByClause<T>(key, Descending: true));

    protected void ApplyPaging(int skip, int take)
    {
        Skip = skip;
        Take = take;
    }

    protected void NoTracking() => AsNoTracking = true;

    /// <summary>메모리상의 객체가 조건을 만족하는지 검사한다.</summary>
    public bool IsSatisfiedBy(T entity)
    {
        if (Criteria is null) return true;
        _compiled ??= Criteria.Compile();
        return _compiled(entity);
    }
}

/// <summary>필터 조건만 필요한 경우를 위한 간단한 명세.</summary>
public sealed class WhereSpecification<T> : Specification<T>
{
    public WhereSpecification(Expression<Func<T, bool>> criteria) => Where(criteria);
}

public static class ExpressionExtensions
{
    public static Expression<Func<T, bool>> AndAlso<T>(this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        var parameter = Expression.Parameter(typeof(T), "x");
        var body = Expression.AndAlso(
            new ParameterReplacer(left.Parameters[0], parameter).Visit(left.Body)!,
            new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body)!);
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterReplacer : ExpressionVisitor
    {
        private readonly ParameterExpression _from;
        private readonly ParameterExpression _to;

        public ParameterReplacer(ParameterExpression from, ParameterExpression to)
        {
            _from = from;
            _to = to;
        }

        protected override Expression VisitParameter(ParameterExpression node) => node == _from ? _to : node;
    }
}

/// <summary>명세를 IQueryable 에 적용한다 (Include 는 EF 전용 평가기에서 처리).</summary>
public static class SpecificationEvaluator
{
    /// <param name="keys">
    /// 키(기본 키 속성들). 정렬하거나 쪽을 나눌 때 마지막 기준으로 붙는다 — 정렬 값이 같은 행의 차례가 조회마다 달라 쪽 사이에서 겹치거나 빠지는 일을 막는다.
    /// </param>
    /// <param name="paged">부르는 쪽이 이어서 쪽을 나눈다 (정렬이 없어도 키로 정렬한다).</param>
    public static IQueryable<T> Apply<T>(IQueryable<T> query, ISpecification<T>? spec, bool applyPaging = true,
        IEnumerable<Expression<Func<T, object>>>? keys = null, bool paged = false)
    {
        if (spec?.Criteria is not null)
            query = query.Where(spec.Criteria);

        IOrderedQueryable<T>? ordered = null;
        if (spec?.OrderBy is not null)
            ordered = query.OrderBy(spec.OrderBy);
        else if (spec?.OrderByDescending is not null)
            ordered = query.OrderByDescending(spec.OrderByDescending);

        foreach (var (key, descending) in spec?.ThenBy ?? [])
        {
            ordered = (ordered, descending) switch
            {
                (null, false) => query.OrderBy(key),
                (null, true) => query.OrderByDescending(key),
                (_, false) => ordered.ThenBy(key),
                (_, true) => ordered.ThenByDescending(key),
            };
        }

        if (ordered is not null || paged || (applyPaging && spec is { Skip: not null } or { Take: not null }))
        {
            foreach (var key in keys ?? [])
                ordered = ordered is null ? query.OrderBy(key) : ordered.ThenBy(key);
        }

        query = ordered ?? query;
        if (spec is null) return query;

        if (applyPaging)
        {
            if (spec.Skip is { } skip) query = query.Skip(skip);
            if (spec.Take is { } take) query = query.Take(take);
        }

        return query;
    }
}
