namespace KyrolusSous.Repositories.EF.Runtime.Dynamic;

/// <summary>
/// .NET 11 / EF Core 11 query helpers leveraging native <c>Queryable.FullJoin</c>
/// and tuple-returning outer join overloads.
/// </summary>
public static class KyrolusEf11QueryExtensions
{
    /// <summary>
    /// Performs a .NET 11 / EF Core 11 <c>FULL OUTER JOIN</c> between <paramref name="outer"/> and
    /// <paramref name="inner"/>, projecting matched and unmatched rows through <paramref name="resultSelector"/>.
    /// </summary>
    public static IQueryable<TResult> FullJoinBy<TOuter, TInner, TKey, TResult>(
        this IQueryable<TOuter> outer,
        IEnumerable<TInner> inner,
        Expression<Func<TOuter, TKey>> outerKeySelector,
        Expression<Func<TInner, TKey>> innerKeySelector,
        Expression<Func<TOuter?, TInner?, TResult>> resultSelector)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(outerKeySelector);
        ArgumentNullException.ThrowIfNull(innerKeySelector);
        ArgumentNullException.ThrowIfNull(resultSelector);

        return outer.FullJoin(inner, outerKeySelector, innerKeySelector, resultSelector);
    }

    /// <summary>
    /// Performs a .NET 11 / EF Core 11 <c>FULL OUTER JOIN</c> returning value tuples of <c>(TOuter?, TInner?)</c>.
    /// </summary>
    public static IQueryable<(TOuter? Outer, TInner? Inner)> FullJoinPairs<TOuter, TInner, TKey>(
        this IQueryable<TOuter> outer,
        IEnumerable<TInner> inner,
        Expression<Func<TOuter, TKey>> outerKeySelector,
        Expression<Func<TInner, TKey>> innerKeySelector)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(outerKeySelector);
        ArgumentNullException.ThrowIfNull(innerKeySelector);

        return outer.FullJoin(inner, outerKeySelector, innerKeySelector);
    }

    /// <summary>
    /// Performs a .NET 11 / EF Core 11 <c>LEFT OUTER JOIN</c> returning value tuples of <c>(TOuter, TInner?)</c>.
    /// </summary>
    public static IQueryable<(TOuter Outer, TInner? Inner)> LeftJoinPairs<TOuter, TInner, TKey>(
        this IQueryable<TOuter> outer,
        IEnumerable<TInner> inner,
        Expression<Func<TOuter, TKey>> outerKeySelector,
        Expression<Func<TInner, TKey>> innerKeySelector)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(outerKeySelector);
        ArgumentNullException.ThrowIfNull(innerKeySelector);

        return outer.LeftJoin(inner, outerKeySelector, innerKeySelector);
    }

    /// <summary>
    /// Performs a .NET 11 / EF Core 11 <c>RIGHT OUTER JOIN</c> returning value tuples of <c>(TOuter?, TInner)</c>.
    /// </summary>
    public static IQueryable<(TOuter? Outer, TInner Inner)> RightJoinPairs<TOuter, TInner, TKey>(
        this IQueryable<TOuter> outer,
        IEnumerable<TInner> inner,
        Expression<Func<TOuter, TKey>> outerKeySelector,
        Expression<Func<TInner, TKey>> innerKeySelector)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(outerKeySelector);
        ArgumentNullException.ThrowIfNull(innerKeySelector);

        return outer.RightJoin(inner, outerKeySelector, innerKeySelector);
    }
}
