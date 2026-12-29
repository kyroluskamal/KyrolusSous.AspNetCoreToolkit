using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Repositories.EF.Abstractions.Helpers;

public static class KyrolusExpressionFingerprint
{
    private const int MaxCollectionItems = 256;
    private const int MaxObjectDepth = 4;

    public static string Build(Expression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var sb = new StringBuilder();
        var evaluator = new ClosureValueEvaluator(sb);
        var normalized = evaluator.Visit(expression) ?? expression;
        sb.Append("|expr:");
        sb.Append(normalized);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    private sealed class ClosureValueEvaluator(StringBuilder sink) : ExpressionVisitor
    {
        private int valueIndex;

        protected override Expression VisitMember(MemberExpression node)
        {
            if (TryEvaluate(node, out var value))
            {
                sink.Append($"|v{valueIndex++}:");
                AppendCanonicalValue(sink, value, 0);
                return Expression.Constant(value, node.Type);
            }
            return base.VisitMember(node);
        }

        private static void AppendCanonicalValue(StringBuilder sb, object? value, int depth)
        {
            if (depth > MaxObjectDepth)
            {
                sb.Append("<max-depth>");
                return;
            }

            if (value is null)
            {
                sb.Append("null");
                return;
            }

            var type = value.GetType();
            sb.Append(type.FullName ?? type.Name);
            sb.Append(':');

            switch (value)
            {
                case string s:
                    sb.Append(s.Length).Append(':').Append(s);
                    return;
                case bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or char or Guid or Enum:
                    sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                    return;
                case DateTime dt:
                    sb.Append(dt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
                    return;
                case DateTimeOffset dto:
                    sb.Append(dto.UtcTicks.ToString(CultureInfo.InvariantCulture));
                    return;
                case DateOnly d:
                    sb.Append(d.DayNumber.ToString(CultureInfo.InvariantCulture));
                    return;
                case TimeOnly t:
                    sb.Append(t.Ticks.ToString(CultureInfo.InvariantCulture));
                    return;
                case TimeSpan ts:
                    sb.Append(ts.Ticks.ToString(CultureInfo.InvariantCulture));
                    return;
                case byte[] bytes:
                    sb.Append(bytes.Length).Append(':').Append(Convert.ToHexStringLower(SHA256.HashData(bytes)));
                    return;
                case IEnumerable enumerable:
                    var count = 0;
                    sb.Append('[');
                    foreach (var item in enumerable)
                    {
                        if (count >= MaxCollectionItems)
                        {
                            sb.Append("<truncated>");
                            break;
                        }
                        if (count > 0) sb.Append(',');
                        AppendCanonicalValue(sb, item, depth + 1);
                        count++;
                    }
                    sb.Append(']').Append(count);
                    return;
                default:
                    var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                        .OrderBy(p => p.Name, StringComparer.Ordinal);
                    sb.Append('{');
                    var first = true;
                    foreach (var prop in props)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append(prop.Name).Append('=');
                        try
                        {
                            AppendCanonicalValue(sb, prop.GetValue(value), depth + 1);
                        }
                        catch
                        {
                            sb.Append("<error>");
                        }
                    }
                    sb.Append('}');
                    return;
            }
        }

        private static bool TryEvaluate(MemberExpression node, out object? value)
        {
            value = null;
            if (!TryGetTarget(node.Expression, out var target))
            {
                return false;
            }

            if (node.Expression is not null && target is null)
            {
                return false;
            }

            value = node.Member switch
            {
                FieldInfo field => field.GetValue(target),
                PropertyInfo property => property.GetValue(target),
                _ => null
            };
            return true;
        }

        private static bool TryGetTarget(Expression? expression, out object? target)
        {
            target = null;
            switch (expression)
            {
                case null:
                    return false;
                case ConstantExpression constant:
                    target = constant.Value;
                    return true;
                case MemberExpression memberExpression:
                    if (!TryEvaluate(memberExpression, out var value))
                    {
                        return false;
                    }
                    target = value;
                    return true;
                default:
                    return false;
            }
        }
    }
}
