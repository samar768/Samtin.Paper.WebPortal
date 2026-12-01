using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Services;

/// <summary>
/// One Windows invoice entry form (FrmSaleInvoiceOther, FrmSaleInvoiceReel, FrmSaleInvoiceSheet) on the shared invoice engine.
/// The profile names what differs; numbering, references, tax structures, terms, credit and posting are common.
/// </summary>
public sealed class SalesInvoiceProfile
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Menu { get; init; }
    /// <summary>Sale.EntryType written by the Windows form.</summary>
    public required string EntryType { get; init; }
    /// <summary>Lookup offering the items of this form's item help.</summary>
    public required string ItemLookup { get; init; }
    internal InvoiceLineModel Lines { get; init; } = null!;
    /// <summary>Sale.SaleType from the header (Other O, Sheet S, Reel P or S from Item Type).</summary>
    internal Func<IReadOnlyDictionary<string, string?>, string> SaleType { get; init; } = null!;
    /// <summary>Header fields beyond the shared Windows invoice header.</summary>
    public IReadOnlyList<string> ExtraHeaderKeys { get; init; } = [];
    /// <summary>Approved Other-type orders can be ticked to fill lines (FFillOrder). Reel and Sheet have no order panel.</summary>
    public bool PendingOrders { get; init; }
    /// <summary>Kanta (weighbridge) weight is checked against the Enviro excess/shortage allowance.</summary>
    public bool KantaCheck { get; init; }
    /// <summary>Saving writes the buyer onto the selected gate entry.</summary>
    public bool UpdatesGateParty { get; init; }
    /// <summary>Sale.TCSCat records the buyer's active TCS category.</summary>
    public bool StoresTcsCategory { get; init; }
    /// <summary>Sale.Policy_per records the policy insurance percentage.</summary>
    public bool StoresPolicyPercent { get; init; } = true;
    /// <summary>Sale.SaleType a reference (supplementary) invoice must have; null accepts any invoice of the buyer and voucher.</summary>
    public string? ReferenceSaleType { get; init; }
}

public static class SalesInvoiceProfiles
{
    public static readonly SalesInvoiceProfile Other = new()
    {
        Id = "other", Title = "Other", Menu = "MnuSaleInvoiceOther", EntryType = "SBO", ItemLookup = "sio-items",
        Lines = new OtherLineModel(), SaleType = _ => "O", PendingOrders = true, ReferenceSaleType = "O"
    };

    public static readonly SalesInvoiceProfile Reel = new()
    {
        Id = "reel", Title = "Reel", Menu = "MnuSaleInvoiceReel", EntryType = "SB", ItemLookup = "sir-items",
        Lines = new ReelLineModel(), ExtraHeaderKeys = ["SaleType", "KantaWT", "RefOrdDocId"],
        SaleType = header => header.GetValueOrDefault("SaleType") == "S" ? "S" : "P",
        KantaCheck = true, UpdatesGateParty = true, StoresTcsCategory = true
    };

    public static readonly SalesInvoiceProfile Sheet = new()
    {
        Id = "sheet", Title = "Sheet", Menu = "MnuSaleInvoiceSheet", EntryType = "SBS", ItemLookup = "sis-items",
        Lines = new SheetLineModel(), ExtraHeaderKeys = ["KantaWT", "RefOrdDocId"], SaleType = _ => "S",
        KantaCheck = true, UpdatesGateParty = true, StoresPolicyPercent = false, ReferenceSaleType = "S"
    };

    public static IReadOnlyList<SalesInvoiceProfile> All { get; } = [Other, Reel, Sheet];

    public static SalesInvoiceProfile Find(string? id) =>
        All.FirstOrDefault(profile => profile.Id == id) ?? throw new ApiFault(404, "invoice_profile_not_found", "This invoice type is not available.");
}
