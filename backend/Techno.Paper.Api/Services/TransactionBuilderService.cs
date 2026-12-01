using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Infrastructure;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

/// <summary>Approved extension binding and its visibility policy.</summary>
public sealed record BuilderField(string Section, string Column, string Label, string Permission);

/// <summary>One typed condition and action for a Sales Order field.</summary>
public sealed record BuilderRule(string Event, string Section, string Field, string Operator, string? Value, string? Message);

/// <summary>Complete draft to publish against the last observed revision.</summary>
public sealed record PublishBuilderRequest(int Revision, IReadOnlyList<BuilderField> Fields, IReadOnlyList<BuilderRule> Rules);

/// <summary>Catalog entry with its current builder configuration.</summary>
public sealed record BuilderColumn(string Section, string Name, string SqlType, int Length, int Precision, int Scale,
    bool Nullable, bool Protected, string? DefaultDefinition, bool Eligible, bool Core, string? Label, string? Permission,
    string? Description);

/// <summary>Current Sales Order builder revision, catalog and rules.</summary>
public sealed record BuilderResponse(int Revision, IReadOnlyList<BuilderColumn> Fields, IReadOnlyList<BuilderRule> Rules);

/// <summary>One draft rule and a sample field value for a non-writing evaluation.</summary>
public sealed record PreviewBuilderRuleRequest(BuilderField Field, BuilderRule Rule, string? Sample);

/// <summary>Result of evaluating a sample without publishing or saving a document.</summary>
public sealed record BuilderRulePreview(string? Value, string? Rejection);

public interface ITransactionBuilderService
{
    Task<BuilderResponse> GetAsync(SessionResponse session, CancellationToken ct);
    Task<BuilderResponse> PublishAsync(SessionResponse session, PublishBuilderRequest request, CancellationToken ct);
    Task<BuilderRulePreview> PreviewAsync(SessionResponse session, PreviewBuilderRuleRequest request, CancellationToken ct);
}

public sealed class TransactionBuilderService(Database database, IMetadataService metadata, PocOptions options) : ITransactionBuilderService
{
    private const string Model = "sales-order";

    internal sealed record Snapshot(int Revision, IReadOnlyList<BuilderField> Fields, IReadOnlyList<BuilderRule> Rules);

    internal static bool CanAccess(SessionResponse session) =>
        session.Capabilities.View && session.Capabilities.MetadataAdministration && !session.ReadOnly;

    private static void Authorize(SessionResponse session)
    {
        if (!CanAccess(session))
            throw new ApiFault(403, "metadata_denied", "Transaction Builder requires Sales metadata administration access.");
    }

    internal static async Task LockAsync(SqlConnection connection, SqlTransaction transaction, bool publishing, CancellationToken ct)
    {
        await Database.ExecuteAsync(connection, transaction,
            """
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode=@mode,@LockOwner='Transaction',@LockTimeout=5000;
            IF @result<0 THROW 50000,'Transaction definition lock unavailable.',1;
            """, ct, ("@resource", "webpoc-definition:" + Model), ("@mode", publishing ? "Exclusive" : "Shared"));
    }

    internal static async Task<Snapshot?> ReadPublishedAsync(SqlConnection connection, SqlTransaction? transaction,
        CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction,
            """
            IF OBJECT_ID(N'webpoc.TransactionDefinition',N'U') IS NOT NULL
                SELECT TOP (1) Revision,Fields,Rules FROM webpoc.TransactionDefinition
                WHERE ModelId=@model ORDER BY Revision DESC;
            """, ct, ("@model", Model));
        if (rows.Count == 0) return null;
        var row = rows.Single();
        return new Snapshot(int.Parse(row["Revision"]!, CultureInfo.InvariantCulture),
            JsonSerializer.Deserialize<BuilderField[]>(row["Fields"]!) ?? throw new InvalidOperationException("Missing published fields."),
            JsonSerializer.Deserialize<BuilderRule[]>(row["Rules"]!) ?? throw new InvalidOperationException("Missing published rules."));
    }

    internal static async Task<bool> IsInstalledAsync(SqlConnection connection, SqlTransaction? transaction, CancellationToken ct) =>
        (await Database.QueryAsync(connection, transaction,
            "SELECT OBJECT_ID(N'webpoc.TransactionDefinition',N'U') AS TableId", ct)).Single()["TableId"] is not null;

    internal static async Task<IReadOnlyList<BuilderField>> ReadLegacyFieldsAsync(SqlConnection connection, SqlTransaction? transaction,
        CancellationToken ct) =>
        (await Database.QueryAsync(connection, transaction,
            "SELECT Section,ColumnName,Label,Permission FROM webpoc.Field ORDER BY Section,ColumnName", ct))
        .Select(row => new BuilderField(row["Section"]!, row["ColumnName"]!, row["Label"]!, row["Permission"]!)).ToArray();

    private static BuilderResponse Describe(IReadOnlyList<ColumnSpec> columns, Snapshot snapshot) =>
        new(snapshot.Revision, columns.Select(column =>
        {
            var field = snapshot.Fields.SingleOrDefault(f => f.Section == column.Section && f.Column == column.Name);
            return new BuilderColumn(column.Section, column.Name, column.SqlType, column.Length, column.Precision, column.Scale,
                column.Nullable, column.Protected, column.DefaultDefinition, MetadataService.Eligible(column),
                MetadataService.IsCore(column), field?.Label, field?.Permission, column.Description);
        }).ToArray(), snapshot.Rules);

    public async Task<BuilderResponse> GetAsync(SessionResponse session, CancellationToken ct)
    {
        Authorize(session);
        await using var connection = await database.OpenAsync(false, ct);
        var snapshot = await ReadPublishedAsync(connection, null, ct) ??
            new Snapshot(0, await ReadLegacyFieldsAsync(connection, null, ct), []);
        return Describe(await metadata.DiscoverAsync(ct), snapshot);
    }

    private static Dictionary<(string Section, string Column), (BuilderField Field, ColumnSpec Column)> Bind(
        IReadOnlyList<BuilderField> requestedFields, IReadOnlyList<ColumnSpec> columns)
    {
        var fields = new Dictionary<(string Section, string Column), (BuilderField Field, ColumnSpec Column)>();
        foreach (var field in requestedFields)
        {
            var column = columns.SingleOrDefault(c => c.Section == field?.Section && c.Name == field?.Column);
            if (field is null || column is null || !MetadataService.Eligible(column) ||
                string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > 100 || field.Permission is not ("A" or "M") ||
                !fields.TryAdd((field.Section, field.Column), (field with { Label = field.Label.Trim() }, column)))
                throw new ApiFault(422, "invalid_definition", "Use unique eligible existing columns, a label of up to 100 characters and an approved permission.");
            _ = MetadataService.LiteralDefault(column.DefaultDefinition, column.SqlType);
        }
        return fields;
    }

    public async Task<BuilderRulePreview> PreviewAsync(SessionResponse session, PreviewBuilderRuleRequest request, CancellationToken ct)
    {
        Authorize(session);
        var fields = Bind([request.Field], await metadata.DiscoverAsync(ct));
        TransactionRules.Validate([request.Rule], fields);
        var rule = request.Rule;
        var bound = fields[(rule.Section, rule.Field)];
        var typed = MetadataService.Validate(MetadataService.ExtensionField(bound.Column, bound.Field.Label), request.Sample);
        if (rule.Event == "LoadDefaults")
        {
            var sample = new Dictionary<string, string?> { [rule.Field] = request.Sample };
            TransactionRules.ApplyDefaults([rule], rule.Section, sample);
            return new BuilderRulePreview(sample[rule.Field], null);
        }
        var values = new Dictionary<string, object?> { [rule.Field] = typed };
        try { TransactionRules.CheckSave([rule], rule.Section, values, rule.Section); }
        catch (ApiFault fault) when (fault.Code == "field_rule")
        {
            return new BuilderRulePreview(request.Sample, fault.Message);
        }
        return new BuilderRulePreview(request.Sample, null);
    }

    public async Task<BuilderResponse> PublishAsync(SessionResponse session, PublishBuilderRequest request, CancellationToken ct)
    {
        Authorize(session);
        if (!options.DevelopmentWritesApproved)
            throw new ApiFault(403, "writes_not_approved", "Development database writes are disabled.");
        if (request.Fields is null || request.Rules is null || request.Fields.Count > 128 || request.Rules.Count > 32)
            throw new ApiFault(422, "invalid_definition", "A definition supports up to 128 extensions and 32 rules.");
        var columns = await metadata.DiscoverAsync(ct);
        var fields = Bind(request.Fields, columns);
        TransactionRules.Validate(request.Rules, fields);
        await using var connection = await database.OpenAsync(false, ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockAsync(connection, transaction, true, ct);
        if (!await IsInstalledAsync(connection, transaction, ct))
            throw new ApiFault(409, "builder_schema_missing", "Deploy the Transaction Builder database script before publishing.");
        var previous = await ReadPublishedAsync(connection, transaction, ct);
        if ((previous?.Revision ?? 0) != request.Revision)
            throw new ApiFault(409, "definition_changed", "The definition changed. Reload before publishing.");
        var snapshot = new Snapshot(request.Revision + 1, fields.Values.Select(pair => pair.Field)
            .OrderBy(f => f.Section, StringComparer.Ordinal).ThenBy(f => f.Column, StringComparer.Ordinal).ToArray(), request.Rules);
        await Database.ExecuteAsync(connection, transaction,
            """
            INSERT webpoc.TransactionDefinition(ModelId,Revision,Fields,Rules,PublishedBy)
            VALUES(@model,@revision,@fields,@rules,@actor);
            """, ct, ("@model", Model), ("@revision", snapshot.Revision), ("@fields", JsonSerializer.Serialize(snapshot.Fields)),
            ("@rules", JsonSerializer.Serialize(snapshot.Rules)), ("@actor", session.Username));
        await transaction.CommitAsync(ct);
        return Describe(columns, snapshot);
    }
}
