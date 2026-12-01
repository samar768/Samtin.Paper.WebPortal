using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

public static class UserAdministrationRules
{
    public const string Master = "MnuUserMaster";
    public const string Permission = "MnuUserPermission";
    public const string Module = "Utility";
    public const string ArchivedCredential = "!";

    public static string? MenuHref(string key) => key.ToUpperInvariant() switch
    {
        "UTILITY:MNUUSERMASTER" => "/dashboard/manage-users/users",
        "UTILITY:MNUUSERPERMISSION" => "/dashboard/manage-users/permissions",
        _ => null
    };

    public static bool Protected(string username, PocOptions options) =>
        new[] { "SA", "SUPER", options.UserAdministrationAdministrator, options.MetadataAdministrator }
            .Contains(username, StringComparer.OrdinalIgnoreCase);

    public static string PermissionMask(bool add, bool edit, bool delete, bool print) =>
        new([add ? 'A' : '*', edit ? 'E' : '*', delete ? 'D' : '*', print ? 'P' : '*']);

    public static string Version<T>(T state) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));

    public static string EncodePassword(string username, string password)
    {
        if (password.Length is < 12 or > 39 || password.Any(c => c is < '!' or > '~') ||
            !password.Any(char.IsLetter) || !password.Any(char.IsDigit) ||
            password.Contains(username, StringComparison.OrdinalIgnoreCase))
            throw new ApiFault(400, "password_policy", "Use 12-39 printable ASCII characters without spaces, including a letter and number. Do not include the login name.");
        // Match Windows CODIFY while avoiding undefined Windows-1252 bytes.
        var input = (username + password).ToUpperInvariant();
        var offsets = Enumerable.Range(28, 99)
            .Where(offset => input.All(c => c + offset <= 255 && c + offset is not (129 or 141 or 143 or 144 or 157)))
            .ToArray();
        if (offsets.Length == 0)
            throw new ApiFault(400, "password_policy", "This password cannot be stored in the Windows-compatible format.");
        var shift = offsets[RandomNumberGenerator.GetInt32(offsets.Length)];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252).GetString([(byte)shift, .. input.Select(c => (byte)(c + shift))]);
    }
}
