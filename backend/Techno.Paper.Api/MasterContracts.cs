namespace Techno.Paper.Api;

public sealed record MasterCapabilitiesResponse(bool View, bool Add, bool Edit, bool Delete, bool Print, bool Audit);
public sealed record MasterDefinitionResponse(string Id, string Title, int Revision, string Version,
    IReadOnlyList<FieldResponse> Fields, Dictionary<string, string?> Defaults, MasterCapabilitiesResponse Capabilities,
    IReadOnlyList<string> LookupIds, string Scope, bool CaptureAuditValues);
public sealed record MasterRecordResponse(string Id, string Version, string MetadataVersion,
    Dictionary<string, string?> Values, RecordInfoResponse RecordInfo);
public sealed record MasterFormResponse(MasterDefinitionResponse Definition, MasterRecordResponse? Record,
    ItemDetailsResponse? ItemDetails = null);
public sealed record MasterListResponse(MasterDefinitionResponse Definition, IReadOnlyList<MasterRecordResponse> Records,
    int Page, bool HasMore);
public sealed record SaveMasterRequest(string MetadataVersion, string? Version, string IdempotencyKey,
    Dictionary<string, string?> Values,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ItemDetailsChange? ItemDetails = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? FromLookupId = null);
/// <summary>Approved vendor and its item-specific rates and remark.</summary>
public sealed record ItemVendor(string Code, string? PurchaseRate, string? LandedRate, string? Remark);
/// <summary>An item specification and its default value.</summary>
public sealed record ItemSpecification(string Code, string Value);
/// <summary>Current child rows and authorization for the stock report.</summary>
public sealed record ItemDetailsResponse(IReadOnlyList<ItemVendor> Vendors, IReadOnlyList<ItemSpecification> Specifications,
    bool CanViewStock);
/// <summary>Null leaves a section untouched; an empty array explicitly removes its rows.</summary>
public sealed record ItemDetailsChange(IReadOnlyList<ItemVendor>? Vendors = null, IReadOnlyList<ItemSpecification>? Specifications = null);
/// <summary>Current-site fiscal-period stock quantities and FIFO values by movement type.</summary>
public sealed record ItemStockResponse(string Site, string FromDate, string ToDate, string? Unit,
    string OpeningQuantity, string OpeningValue, string ReceivedQuantity, string ReceivedValue,
    string IssuedQuantity, string IssuedValue, string ClosingQuantity, string ClosingValue);
public sealed record MasterPrintResponse(MasterDefinitionResponse Definition, IReadOnlyList<MasterRecordResponse> Records);
/// <summary>Inline create from a lookup. FieldValueHelp narrows a master field's help (e.g. ItemGroup) to records the source lookup lists.</summary>
public sealed record LookupCreateResponse(string MasterId, string Title, IReadOnlyDictionary<string, string>? FieldValueHelp = null);
public sealed record MasterAuditEntryResponse(string Id, string RecordId, string Username, string Operation,
    string OccurredAt, string? CompanyCode, string? SiteCode, int? MetadataRevision, bool ValuesCaptured,
    Dictionary<string, string?>? Before, Dictionary<string, string?>? After);
public sealed record MasterAuditResponse(MasterDefinitionResponse Definition, IReadOnlyList<MasterAuditEntryResponse> Entries,
    int Page, bool HasMore);
