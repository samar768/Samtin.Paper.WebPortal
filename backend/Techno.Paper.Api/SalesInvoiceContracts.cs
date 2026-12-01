namespace Techno.Paper.Api;

/// <summary>Paper attributes of a Reel or Sheet row (Windows FrmSaleInvoiceReel / FrmSaleInvoiceSheet grid). Null on Other rows.</summary>
public sealed record SalesInvoicePaper(string? BfCode, string? BfName, string? GsmCode, string? GsmName, string? Size,
    string? Height, string? SizeUnit, string? SizeCm, string? SizeInch, string? ReelNo, string? ReelFromDocId,
    string? Sheets, string? Reams, string? ReamWeight, string? CalculatedWeight, string? Grain);

/// <summary>
/// One invoice item row. Pack is SaleDetail.Reel (Other pack, Reel reel count, Sheet bundles) and Qty is SaleDetail.Qty
/// (Other quantity, Reel/Sheet weight).
/// </summary>
public sealed record SalesInvoiceLine(string? LineNumber, string? OrdDocId, string? OrderNo, string? ItemCode, string? ItemName,
    string? ItemType, bool OrderRequired, string? Description, string? Pack, string? Qty, string? Unit, string? Rate,
    string? Amount, bool Service, IReadOnlyList<Dictionary<string, string?>> Expenses, SalesInvoicePaper? Paper = null);

/// <summary>Running totals under the grid: pack/reels/bundles, quantity or weight, goods amount, and the bill amount.</summary>
public sealed record SalesInvoiceTotals(string Count, string Quantity, string Amount, string NetAmount);

/// <summary>Buyer credit position: posted ledger balance, limit (including a same-day temporary limit) and the remaining limit.</summary>
public sealed record SalesInvoiceCredit(string Balance, string Limit, string Document, string Available);

/// <summary>Document numbers. On a new invoice these are provisional until Save allocates them.</summary>
public sealed record SalesInvoiceNumbers(string? VoucherNumber, string? Reference, string? SerialNumber, string? BookNumber,
    bool Final, bool ReferenceConfigured, bool BookNumbersShown);

/// <summary>Audit details shown in the transaction footer.</summary>
public sealed record SalesInvoiceRecordInfo(string? CreatedBy, string? ModifiedBy, string? ApprovedBy, string? EnteredOn);

/// <summary>Recorded e-invoice registration. The portal never calls the government service.</summary>
public sealed record SalesInvoiceEInvoice(string? Irn, bool Cancelled);

/// <summary>Actions the current user may take on this document. ManualReelNo: Enviro.MaintainReelNo lets a fresh reel row carry a typed reel number.</summary>
public sealed record SalesInvoiceCapabilities(bool Edit, bool Delete, bool Print, bool ChangeDate, bool ManualReelNo = false);

/// <summary>A confirmation the user must accept before Save, matching a Windows Yes/No prompt.</summary>
public sealed record SalesInvoiceConfirmation(string Code, string Message);

/// <summary>Editable Sales Invoice aggregate for the Other, Reel or Sheet entry profile.</summary>
public sealed record SalesInvoiceDocument(string Profile, string? Id, string? Version, Dictionary<string, string?> Header,
    IReadOnlyList<SalesInvoiceLine> Lines, IReadOnlyList<Dictionary<string, string?>> HeaderExpenses,
    IReadOnlyList<ExpenseAllocation> HeaderAllocations, IReadOnlyList<Dictionary<string, string?>> Terms,
    SalesInvoiceTotals Totals, SalesInvoiceCredit? Credit, SalesInvoiceNumbers Numbers, string? LockReason,
    SalesInvoiceRecordInfo? RecordInfo, SalesInvoiceEInvoice? EInvoice, SalesInvoiceCapabilities Capabilities,
    IReadOnlyList<SalesInvoiceConfirmation> Confirmations, IReadOnlyList<string> Notices);

/// <summary>Submitted paper attributes. A picked reel or bundle is identified by ReelFromDocId and ReelNo; the server reads its attributes from stock.</summary>
public sealed record SalesInvoicePaperInput
{
    public string? BfCode { get; init; }
    public string? GsmCode { get; init; }
    public string? Size { get; init; }
    public string? Height { get; init; }
    public string? SizeUnit { get; init; }
    public string? ReelNo { get; init; }
    public string? ReelFromDocId { get; init; }
    public string? Sheets { get; init; }
    public string? Reams { get; init; }
    public string? Grain { get; init; }
}

/// <summary>One submitted item row. LineNumber identifies a saved row so its stored tax structure is kept.</summary>
public sealed record SalesInvoiceLineInput
{
    public string? LineNumber { get; init; }
    public string? OrdDocId { get; init; }
    public string? ItemCode { get; init; }
    public string? Description { get; init; }
    public string? Pack { get; init; }
    public string? Qty { get; init; }
    public string? Rate { get; init; }
    public string? Amount { get; init; }
    public SalesInvoicePaperInput? Paper { get; init; }
    public IReadOnlyList<Dictionary<string, string?>>? Expenses { get; init; }
}

/// <summary>One row of a head's multi-account split (Windows FrmStructureMA).</summary>
public sealed record SalesInvoiceAccountSplitInput
{
    public string? Account { get; init; }
    public string? Amount { get; init; }
}

/// <summary>
/// Posting account chosen in Show (Windows FrmStructure) for a header head whose configuration allows it: a debit/credit side and
/// AcEditable other than N. Allocations replace that head's split; an empty list posts the single account.
/// </summary>
public sealed record SalesInvoiceHeaderAccountInput
{
    public string? SNo { get; init; }
    public string? Account { get; init; }
    public IReadOnlyList<SalesInvoiceAccountSplitInput> Allocations { get; init; } = [];
}

/// <summary>Calculate or save payload for a Sales Invoice.</summary>
public sealed record SalesInvoiceRequest
{
    public string? IdempotencyKey { get; init; }
    public string? Version { get; init; }
    public required Dictionary<string, string?> Header { get; init; }
    public required IReadOnlyList<SalesInvoiceLineInput> Lines { get; init; }
    public IReadOnlyList<Dictionary<string, string?>> HeaderExpenses { get; init; } = [];
    public IReadOnlyList<Dictionary<string, string?>> Terms { get; init; } = [];
    public bool AutomaticReference { get; init; } = true;
    public IReadOnlyList<string> Confirmations { get; init; } = [];
    /// <summary>Additions excluded from the landed-value head (Windows Exclude From Costing); null leaves the formula as stored.</summary>
    public IReadOnlyList<string>? ExcludedCostingHeads { get; init; }
    /// <summary>Recalculate a saved invoice on the voucher's current header structure (Windows Refresh).</summary>
    public bool TemplateHeaderStructure { get; init; }
    /// <summary>Header posting accounts and splits changed in Show; heads not listed keep their configured or saved accounts.</summary>
    public IReadOnlyList<SalesInvoiceHeaderAccountInput> HeaderAccounts { get; init; } = [];
}

/// <summary>Delete payload carrying the loaded version.</summary>
public sealed record DeleteSalesInvoiceRequest(string Version);

/// <summary>An approved sales order with an open balance for the buyer.</summary>
public sealed record SalesInvoiceOrder(string DocId, string OrderNo, string? Date);

/// <summary>Order selection payload; the voucher decides the line tax structure.</summary>
public sealed record SalesInvoiceOrderLinesRequest(string VoucherType, IReadOnlyList<string> Orders);

/// <summary>Defaults applied when a related reference is selected (Windows lookup side effects).</summary>
public sealed record SalesInvoiceReferenceDefaults(Dictionary<string, string?> Header, SalesInvoiceCredit? Credit,
    IReadOnlyList<SalesInvoiceOrder>? Orders);

/// <summary>Values copied from a reference invoice for a supplementary invoice.</summary>
public sealed record SalesInvoiceSupplementary(Dictionary<string, string?> Header, IReadOnlyList<SalesInvoiceLine> Lines,
    IReadOnlyList<Dictionary<string, string?>> HeaderExpenses);
