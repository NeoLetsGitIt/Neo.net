using System.Linq.Expressions;

namespace Neo.Core.Specifications;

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
    int? Skip { get; }
    int? Take { get; }
    bool AsNoTracking { get; }
}

public abstract class Specification<T> : ISpecification<T>
{
    private readonly List<Expression<Func<T, object>>> _includes = new();
    private readonly List<string> _includeStrings = new();
    private Func<T, bool>? _compiled;

    public Expression<Func<T, bool>>? Criteria { get; private set; }
    public IReadOnlyList<Expression<Func<T, object>>> Includes => _includes;
    public IReadOnlyList<string> IncludeStrings => _includeStrings;
    public Expression<Func<T, object>>? OrderBy { get; private set; }
    public Expression<Func<T, object>>? OrderByDescending { get; private set; }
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
    public static IQueryable<T> Apply<T>(IQueryable<T> query, ISpecification<T>? spec, bool applyPaging = true)
    {
        if (spec is null) return query;

        if (spec.Criteria is not null)
            query = query.Where(spec.Criteria);

        if (spec.OrderBy is not null)
            query = query.OrderBy(spec.OrderBy);
        else if (spec.OrderByDescending is not null)
            query = query.OrderByDescending(spec.OrderByDescending);

        if (applyPaging)
        {
            if (spec.Skip is { } skip) query = query.Skip(skip);
            if (spec.Take is { } take) query = query.Take(take);
        }

        return query;
    }
}
