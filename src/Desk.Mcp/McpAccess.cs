namespace Desk.Mcp;

public static class McpAccess
{
    public const string HeaderName = "X-Api-Key";

    public static bool Allows(string? configuredKey, string? headerKey, string? authorization)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            return true;
        }
        if (!string.IsNullOrEmpty(headerKey) && FixedEquals(headerKey, configuredKey))
        {
            return true;
        }
        const string prefix = "Bearer ";
        if (!string.IsNullOrEmpty(authorization)
            && authorization.StartsWith(prefix, StringComparison.Ordinal)
            && FixedEquals(authorization[prefix.Length..], configuredKey))
        {
            return true;
        }
        return false;
    }

    private static bool FixedEquals(string left, string right)
    {
        var a = System.Text.Encoding.UTF8.GetBytes(left);
        var b = System.Text.Encoding.UTF8.GetBytes(right);
        if (a.Length != b.Length)
        {
            return false;
        }
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }
}
