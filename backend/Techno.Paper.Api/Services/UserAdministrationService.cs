using System.Data;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;
using static Techno.Paper.Api.Services.UserAdministrationRules;

namespace Techno.Paper.Api.Services;

public interface IUserAdministrationService
{
    Task<ManagedUsersResponse> ListAsync(SessionResponse session, bool permissions, string? search, int page, CancellationToken ct);
    Task<ManagedUser> GetAsync(SessionResponse session, string user, CancellationToken ct);
    Task<ManagedUser> CreateAsync(SessionResponse session, CreateManagedUserRequest request, CancellationToken ct);
    Task<ManagedUser> UpdateAsync(SessionResponse session, string user, UpdateManagedUserRequest request, CancellationToken ct);
    Task ResetAsync(SessionResponse session, string user, ResetManagedPasswordRequest request, CancellationToken ct);
    Task DeleteAsync(SessionResponse session, string user, DeleteManagedUserRequest request, CancellationToken ct);
    Task<ManagedGrant[]> GrantsAsync(SessionResponse session, string user, CancellationToken ct);
    Task UpdateGrantAsync(SessionResponse session, string user, UpdateManagedGrantRequest request, CancellationToken ct);
}

public sealed class UserAdministrationService(Database database, PocOptions options, IWebHostEnvironment host) : IUserAdministrationService
{
    private const string UsersSql = """
        WITH Users AS (
            SELECT u.User_Name,u.Code,u.Description,u.Admin,u.UserName_Linked,s.SiteList,
                CASE WHEN u.PassWD=@archive AND DATALENGTH(u.PassWD)=1 THEN 1 ELSE 0 END AS Archived,
                ROW_NUMBER() OVER (ORDER BY u.User_Name) AS RowNumber
            FROM dbo.UserMast u LEFT JOIN dbo.UserSite s ON s.User_Name=u.User_Name AND s.CompCode=@company
            WHERE (@user IS NULL OR u.User_Name=@user)
              AND (@search IS NULL OR CHARINDEX(@search,u.User_Name)>0 OR CHARINDEX(@search,u.Description)>0)
        )
        SELECT User_Name,Code,Description,Admin,UserName_Linked,SiteList,Archived
        FROM Users WHERE RowNumber > @skip AND RowNumber <= @skip+@take ORDER BY RowNumber
        """;
    private const int PageSize = 25;

    private const string GrantsSql = """
        SELECT Comp_Code,MnuModule,MnuName,MnuText,Parent,SNo,MnuLevel,ReportFor,Active,Permission
        FROM dbo.User_Permission WHERE UserName=@user AND Comp_Code IN (@company,'')
        ORDER BY SNo,MnuModule,MnuName,Comp_Code
        """;

    private static ApiFault Denied() => new(403, "user_administration_denied", "This user administration operation is not permitted.");
    private static ApiFault Stale() => new(409, "user_administration_stale", "The record changed. Reload it before saving again.");
    private static string Text(Dictionary<string, string?> row, string column) => row[column]?.Trim() ?? "";
    private bool CredentialWrites => host.IsDevelopment() && options.EnableLegacyUserPasswordWrites;

    private Task<MasterCapabilitiesResponse> ReadRights(SessionResponse session, string menu, CancellationToken ct) =>
        MasterAccess.ReadAsync(database, options, session, Module, menu, ct,
            featureWritesApproved: menu == Permission && host.IsDevelopment() && options.EnableUserPermissionWrites);

    private async Task<MasterCapabilitiesResponse> Access(SessionResponse session, string menu, char? action, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.UserAdministrationAdministrator) ||
            !session.Username.Equals(options.UserAdministrationAdministrator, StringComparison.OrdinalIgnoreCase))
            throw Denied();
        var rights = await ReadRights(session, menu, ct);
        if (!rights.View || action == 'A' && (!rights.Add || !CredentialWrites) ||
            action == 'E' && (!rights.Edit || !host.IsDevelopment()) || action == 'D' && (!rights.Delete || !CredentialWrites))
            throw Denied();
        return rights;
    }

    private ManagedUser User(Dictionary<string, string?> row)
    {
        var user = Text(row, "User_Name");
        var admin = Text(row, "Admin").Equals("Y", StringComparison.OrdinalIgnoreCase);
        return new(user, row["Code"], row["Description"], admin, admin || Protected(user, options),
            CompanyContextRules.ParseSites(Text(row, "SiteList")).ToArray(), Version(row), Text(row, "Archived") == "1",
            Text(row, "UserName_Linked").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => value.Trim('|')).Where(value => value.Length > 0).ToArray());
    }

    private async Task<ManagedUser?> ReadUser(SqlConnection connection, SqlTransaction? tx, SessionResponse session,
        string username, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Length > 10)
            throw new ApiFault(400, "invalid_username", "Provide a login name of at most 10 characters.");
        var rows = await Database.QueryAsync(connection, tx, UsersSql, ct,
            ("@company", session.Company), ("@user", username), ("@search", null), ("@skip", 0), ("@take", 1),
            ("@archive", ArchivedCredential));
        return rows.Count == 0 ? null : User(rows.Single());
    }

    private async Task<ManagedUser> RequireUser(SqlConnection connection, SqlTransaction? tx, SessionResponse session,
        string username, bool writable, CancellationToken ct)
    {
        var user = await ReadUser(connection, tx, session, username, ct)
            ?? throw new ApiFault(404, "user_not_found", "The selected user does not exist.");
        if (writable && user.Protected) throw Denied();
        if (writable && user.Archived) throw new ApiFault(409, "user_archived", "This shared ERP account has been removed.");
        return user;
    }

    private async Task<ManagedSite[]> Sites(CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(false, ct);
        return (await Database.QueryAsync(connection, null, "SELECT Code,Name FROM dbo.SiteMast ORDER BY Name,Code", ct))
            .Select(row => new ManagedSite(Text(row, "Code"), Text(row, "Name"))).ToArray();
    }

    private async Task<string> SiteList(string[] sites, CancellationToken ct)
    {
        if (sites.Length > 62 || sites.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 2))
            throw new ApiFault(400, "invalid_sites", "Choose valid sites for the current company.");
        if (sites.Length == 0) return "";
        var catalog = await Sites(ct);
        var codes = sites.Select(code => catalog.SingleOrDefault(site => site.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.Code
            ?? throw new ApiFault(400, "invalid_sites", "Choose valid sites for the current company."));
        var result = string.Join(",", codes.Distinct().Order(StringComparer.Ordinal).Select(code => $"|{code}|"));
        return result.Length <= 250 ? result : throw new ApiFault(400, "invalid_sites", "Too many sites for the Windows site list.");
    }

    private static string Description(string value)
    {
        value = value.Trim();
        if (value.Length is < 1 or > 50 || value.Any(char.IsControl))
            throw new ApiFault(400, "invalid_description", "Enter a description between 1 and 50 characters.");
        return value;
    }

    private static Task SetSites(SqlConnection connection, SqlTransaction tx, string company, string user, string sites, CancellationToken ct) =>
        Database.ExecuteAsync(connection, tx, """
            IF @sites='' AND NOT EXISTS (SELECT 1 FROM dbo.UserSite WHERE CompCode=@company AND User_Name=@user AND ISNULL(LinkedURL,'')<>'')
                DELETE dbo.UserSite WHERE CompCode=@company AND User_Name=@user;
            ELSE
            BEGIN
                UPDATE dbo.UserSite SET SiteList=@sites WHERE CompCode=@company AND User_Name=@user;
                IF @@ROWCOUNT=0 INSERT dbo.UserSite(CompCode,User_Name,SiteList) VALUES(@company,@user,@sites);
            END
            """, ct, ("@company", company), ("@user", user), ("@sites", sites));

    private static Task Audit(SqlConnection connection, SqlTransaction tx, SessionResponse session, string user,
        string operation, string? before, string? after, CancellationToken ct) =>
        Database.ExecuteAsync(connection, tx, """
            INSERT webpoc.UserAdministrationAudit(Actor,Company,Site,TargetUser,Operation,BeforeValue,AfterValue)
            VALUES(@actor,@company,@site,@user,@operation,@before,@after)
            """, ct, ("@actor", session.Username), ("@company", session.Company), ("@site", session.Site),
            ("@user", user), ("@operation", operation), ("@before", before), ("@after", after));

    public async Task<ManagedUsersResponse> ListAsync(SessionResponse session, bool permissions, string? search, int page, CancellationToken ct)
    {
        var rights = await Access(session, permissions ? Permission : Master, null, ct);
        if (search?.Length > 50 || page is < 0 or > 100000)
            throw new ApiFault(400, "invalid_search", "Provide a valid page and search using at most 50 characters.");
        var grantRights = permissions ? rights : await ReadRights(session, Permission, ct);
        await using var connection = await database.OpenAsync(true, ct);
        var rows = await Database.QueryAsync(connection, null, UsersSql, ct,
            ("@company", session.Company), ("@user", null), ("@search", string.IsNullOrWhiteSpace(search) ? null : search.Trim()),
            ("@skip", page * PageSize), ("@take", PageSize + 1), ("@archive", ArchivedCredential));
        return new(rows.Take(PageSize).Select(User).ToArray(), permissions ? [] : await Sites(ct), rights.Edit && host.IsDevelopment(),
            !permissions && rights.Add && CredentialWrites, !permissions && rights.Edit && CredentialWrites,
            !permissions && rights.Delete && CredentialWrites, rows.Count > PageSize, grantRights.Edit && host.IsDevelopment());
    }

    public async Task<ManagedUser> GetAsync(SessionResponse session, string user, CancellationToken ct)
    {
        await Access(session, Master, null, ct);
        await using var connection = await database.OpenAsync(true, ct);
        return await RequireUser(connection, null, session, user, false, ct);
    }

    public async Task<ManagedUser> CreateAsync(SessionResponse session, CreateManagedUserRequest request, CancellationToken ct)
    {
        await Access(session, Master, 'A', ct);
        var user = request.Username.Trim().ToUpperInvariant();
        if (user.Length is < 1 or > 10 || user.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')) || Protected(user, options))
            throw new ApiFault(400, "invalid_username", "Choose a non-reserved login of 1-10 letters, numbers, dots, underscores or hyphens.");
        var description = Description(request.Description);
        var password = EncodePassword(user, request.Password);
        var sites = await SiteList(request.Sites, ct);
        await using var connection = await database.OpenAsync(true, ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var numbering = await Database.QueryAsync(connection, tx, """
            SELECT ISNULL(MAX(CAST(CASE WHEN Code NOT LIKE '%[^0-9]%' AND LEN(Code) BETWEEN 1 AND 5 THEN Code END AS int)),0)+1 AS NextCode
            FROM dbo.UserMast WITH (UPDLOCK)
            """, ct);
        var code = numbering.Single()["NextCode"]!;
        if (int.Parse(code, System.Globalization.CultureInfo.InvariantCulture) > short.MaxValue)
            throw new ApiFault(409, "user_numbering", "Windows user numbering has reached its limit.");
        if (await ReadUser(connection, tx, session, user, ct) is not null)
            throw new ApiFault(409, "user_exists", "That login already exists.");
        await Database.ExecuteAsync(connection, tx, """
            INSERT dbo.UserMast(Code,User_Name,Description,PassWd,Admin) VALUES(@code,@user,@description,@password,'N')
            """, ct, ("@code", code), ("@user", user), ("@description", description), ("@password", password));
        await SetSites(connection, tx, session.Company, user, sites, ct);
        var result = await RequireUser(connection, tx, session, user, false, ct);
        await Audit(connection, tx, session, user, "create", null, System.Text.Json.JsonSerializer.Serialize(result), ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<ManagedUser> UpdateAsync(SessionResponse session, string user, UpdateManagedUserRequest request, CancellationToken ct)
    {
        await Access(session, Master, 'E', ct);
        var description = Description(request.Description);
        var sites = await SiteList(request.Sites, ct);
        await using var connection = await database.OpenAsync(true, ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var before = await RequireUser(connection, tx, session, user, true, ct);
        if (before.Version != request.Version) throw Stale();
        if (!string.Equals(before.Description, description, StringComparison.Ordinal))
            await Database.ExecuteAsync(connection, tx, "UPDATE dbo.UserMast SET Description=@description WHERE User_Name=@user",
                ct, ("@description", description), ("@user", before.Username));
        if (!before.Sites.Order(StringComparer.Ordinal).SequenceEqual(CompanyContextRules.ParseSites(sites).Order(StringComparer.Ordinal)))
            await SetSites(connection, tx, session.Company, before.Username, sites, ct);
        var result = await RequireUser(connection, tx, session, before.Username, false, ct);
        if (before.Version != result.Version)
            await Audit(connection, tx, session, before.Username, "update", System.Text.Json.JsonSerializer.Serialize(before),
                System.Text.Json.JsonSerializer.Serialize(result), ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task ResetAsync(SessionResponse session, string user, ResetManagedPasswordRequest request, CancellationToken ct)
    {
        await Access(session, Master, 'E', ct);
        if (!CredentialWrites) throw Denied();
        await using var connection = await database.OpenAsync(true, ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var target = await RequireUser(connection, tx, session, user, true, ct);
        var password = EncodePassword(target.Username, request.Password);
        await Database.ExecuteAsync(connection, tx, """
            UPDATE dbo.UserMast SET PassWd=@password WHERE User_Name=@user;
            DELETE webpoc.Session WHERE Username=@user;
            """, ct, ("@password", password), ("@user", target.Username));
        await Audit(connection, tx, session, target.Username, "password-reset", null, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(SessionResponse session, string user, DeleteManagedUserRequest request, CancellationToken ct)
    {
        await Access(session, Master, 'D', ct);
        await using var connection = await database.OpenAsync(true, ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var target = await RequireUser(connection, tx, session, user, true, ct);
        if (target.Version != request.Version) throw Stale();
        // The shared login key is retained because historical documents reference it without foreign keys.
        await Database.ExecuteAsync(connection, tx, """
            UPDATE dbo.UserMast SET PassWd=@archive WHERE User_Name=@user;
            DELETE webpoc.Session WHERE Username=@user;
            """, ct, ("@archive", ArchivedCredential), ("@user", target.Username));
        await Audit(connection, tx, session, target.Username, "archive", null, null, ct);
        await tx.CommitAsync(ct);
    }

    private sealed record GrantRow(ManagedGrant Grant, Dictionary<string, string?> Catalog);

    private static async Task<GrantRow[]> LoadGrants(SqlConnection connection, SqlTransaction? tx, string company,
        ManagedUser user, CancellationToken ct)
    {
        var parameters = new (string, object?)[] { ("@company", company), ("@user", user.Username) };
        var grants = await Database.QueryAsync(connection, tx, GrantsSql, ct, parameters);
        var catalog = await Database.QueryAsync(connection, tx, GrantsSql, ct, ("@company", company), ("@user", "SA"));
        var restrictions = await Database.QueryAsync(connection, tx, "SELECT MnuModule,MnuName FROM dbo.Form_Restrict_System", ct);
        static string Key(Dictionary<string, string?> row) => $"{Text(row, "MnuModule")}:{Text(row, "MnuName")}";
        var byKey = grants.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
        var restricted = restrictions.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var definitions = catalog.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
        return definitions.Select(group =>
        {
            var definition = group.FirstOrDefault(row => Text(row, "Comp_Code") == company) ?? group.First();
            var existing = byKey[group.Key];
            var current = existing.FirstOrDefault(row => Text(row, "Comp_Code") == company) ?? existing.FirstOrDefault();
            var label = Text(definition, "MnuText").Replace("&", "");
            var locked = user.Protected || user.Archived || existing.Any(row => Text(row, "Comp_Code") == "") ||
                group.Count() > 1 || restricted.Contains(group.Key) || Text(definition, "ReportFor") == "" ||
                Text(definition, "MnuModule").Equals(Module, StringComparison.OrdinalIgnoreCase) ||
                Text(definition, "ReportFor").Equals(Module, StringComparison.OrdinalIgnoreCase) ||
                Text(definition, "Active") == "N";
            return new GrantRow(new(Text(definition, "MnuModule"), Text(definition, "MnuName"), label,
                Text(definition, "Parent"), Text(definition, "ReportFor"), current is null ? null : current["Active"] is null or "Y",
                current is null ? null : Text(current, "Permission"), locked, Version(new { definition, current, locked })), definition);
        }).ToArray();
    }

    public async Task<ManagedGrant[]> GrantsAsync(SessionResponse session, string user, CancellationToken ct)
    {
        await Access(session, Permission, null, ct);
        await using var connection = await database.OpenAsync(true, ct);
        var target = await RequireUser(connection, null, session, user, false, ct);
        return (await LoadGrants(connection, null, session.Company, target, ct)).Select(row => row.Grant).ToArray();
    }

    public async Task UpdateGrantAsync(SessionResponse session, string user, UpdateManagedGrantRequest request, CancellationToken ct)
    {
        await Access(session, Permission, 'E', ct);
        await using var connection = await database.OpenAsync(true, ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var target = await RequireUser(connection, tx, session, user, true, ct);
        var rows = await LoadGrants(connection, tx, session.Company, target, ct);
        var match = rows.SingleOrDefault(row => row.Grant.Module.Equals(request.Module, StringComparison.OrdinalIgnoreCase) &&
            row.Grant.Name.Equals(request.Name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ApiFault(404, "menu_not_found", "This menu is not in the Windows menu catalog.");
        var grant = match.Grant;
        if (grant.Locked) throw Denied();
        if (grant.Version != request.Version) throw Stale();
        var mask = PermissionMask(request.Add, request.Edit, request.Delete, request.Print);
        if (grant.Active != request.Active || request.Active is not null && grant.Rights != mask)
        {
            await Database.ExecuteAsync(connection, tx, """
                IF @active IS NULL
                    DELETE dbo.User_Permission WHERE Comp_Code=@company AND UserName=@user AND MnuModule=@module AND MnuName=@menu;
                ELSE
                BEGIN
                    UPDATE dbo.User_Permission SET Permission=@mask,Active=@active
                    WHERE Comp_Code=@company AND UserName=@user AND MnuModule=@module AND MnuName=@menu;
                    IF @@ROWCOUNT=0
                        INSERT dbo.User_Permission(Comp_Code,UserName,MnuModule,MnuName,MnuText,SNo,MnuLevel,Parent,ReportFor,Active,Permission)
                        VALUES(@company,@user,@module,@menu,@text,@order,@level,@parent,@placement,@active,@mask);
                END
                """, ct, ("@company", session.Company), ("@user", target.Username), ("@module", grant.Module),
                ("@menu", grant.Name), ("@active", request.Active switch { true => "Y", false => "N", _ => null }),
                ("@mask", mask), ("@text", match.Catalog["MnuText"]), ("@order", match.Catalog["SNo"]),
                ("@level", match.Catalog["MnuLevel"]), ("@parent", match.Catalog["Parent"]), ("@placement", match.Catalog["ReportFor"]));
            if (request.Active == true && !NavigationRules.HasVisibleMenu(
                await NavigationService.ReadAccessAsync(connection, tx, target.Username, session.Company, ct), grant.Module, grant.Name))
                throw new ApiFault(409, "grant_parent_required", "Grant active access to the parent menus before granting this menu.");
            await Audit(connection, tx, session, target.Username, "menu-grant",
                $"{grant.Module}:{grant.Name} {grant.Active}/{grant.Rights}", $"{grant.Module}:{grant.Name} {request.Active}/{mask}", ct);
        }
        await tx.CommitAsync(ct);
    }
}
