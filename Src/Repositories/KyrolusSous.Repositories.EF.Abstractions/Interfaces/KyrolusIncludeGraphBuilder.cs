namespace KyrolusSous.Repositories.EF.Abstractions.Interfaces;

public static class KyrolusIncludeGraphBuilder
{
    public static IncludeGraph<TEntity> FromPaths<TEntity>(params string[]? paths)
    {
        var includes = new List<Expression<Func<TEntity, object?>>>();
        if (paths is null || paths.Length == 0)
            return new IncludeGraph<TEntity>();
        var limit = Math.Min(paths.Length, KyrolusEFRepositoryBase<TEntity>.MaxIncludePaths);
        for (var i = 0; i < limit; i++)
        {
            var path = paths[i];
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                var expr = KyrolusEFRepositoryBase<TEntity>.BuildIncludeExpression(path);
                if (expr is not null) includes.Add(expr);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Reflection.AmbiguousMatchException)
            {
                // Ignore invalid or shadowed include paths gracefully in builder
            }
        }
        return new IncludeGraph<TEntity>([.. includes]);
    }
}
