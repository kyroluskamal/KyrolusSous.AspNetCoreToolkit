namespace KyrolusSous.Auth.MultiTenancy;

internal static class KyrolusTenantIdValidator
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 64)
        {
            return false;
        }

        if (trimmed == "." || trimmed == ".." || trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed[0] == '.' || trimmed[^1] == '.')
        {
            return false;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_' or '.'))
            {
                return false;
            }
        }

        return true;
    }
}
