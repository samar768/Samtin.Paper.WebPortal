using System.Globalization;
using Microsoft.Data.SqlClient;
using Techno.Paper.Api.Domain;
using Techno.Paper.Api.Middleware;

namespace Techno.Paper.Api.Infrastructure;

/// <summary>
/// Persists configured voucher structures the way the Windows CommonStructure library does:
/// DMStructure (header heads, SaveIn fields, CMN totals, multi-account rows and Ledger),
/// DMStructureLine (per-line heads and SaveIn fields) and DMTermNCondition (terms and SaveIn fields).
/// Every transaction that posts should use this rather than its own copy.
/// </summary>
internal static class VoucherPosting
{
    internal sealed record LedgerContext(string DocumentId, string Site, string VoucherNumber, string Reference,
        string VoucherType, int Prefix, DateTime Date, string Narration, string? ReferenceNumber, DateTime? ReferenceDate);

    /// <summary>One aggregated Ledger row. A positive amount is a debit, a negative amount a credit.</summary>
    internal sealed record LedgerLine(string SubCode, string ContraCode, string ContraName, decimal Amount);

    // Business identity and audit columns are owned by the transaction service, never by configured SaveIn mappings.
    private static readonly HashSet<string> ProtectedColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "DocId", "V_Type", "V_No", "V_Prefix", "V_SNo", "V_Date", "Site_Code", "RecId", "SerialNo", "BookNo", "EntryType",
        "SaleType", "PartyCode", "ItemCode", "PreparedBy", "ModifiedBy", "ApprovedBy", "U_Name", "U_EntDt", "U_AE",
        "Transfered", "TransferedDate", "CMN_Addition", "CMN_Deduction", "OrdDocId"
    };

    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase)
    { "float", "real", "decimal", "numeric", "money", "smallmoney", "int", "bigint", "smallint", "tinyint" };

    internal sealed record ColumnShape(string Name, string Type, int Length);

    /// <summary>Writable columns of a document table, keyed case-insensitively as Windows configurations spell them.</summary>
    internal static async Task<IReadOnlyDictionary<string, ColumnShape>> ColumnsAsync(SqlConnection connection,
        SqlTransaction? transaction, string table, CancellationToken ct)
    {
        var rows = await Database.QueryAsync(connection, transaction, """
            SELECT c.name,TYPE_NAME(c.system_type_id) AS SqlType,c.max_length AS ByteLength
            FROM sys.columns c WHERE c.object_id=OBJECT_ID(@table) AND c.is_computed=0 AND c.is_identity=0
            """, ct, ("@table", $"dbo.{table}"));
        return rows.Where(row => !ProtectedColumns.Contains(row["name"]!))
            .ToDictionary(row => row["name"]!, row => new ColumnShape(row["name"]!, row["SqlType"]!,
                int.Parse(row["ByteLength"]!, CultureInfo.InvariantCulture) / (row["SqlType"]!.StartsWith('n') ? 2 : 1)),
                StringComparer.OrdinalIgnoreCase);
    }

    private static ApiFault Configuration(string message) => new(409, "posting_configuration", message);

    private static decimal Number(Dictionary<string, string?> row, string key) => ExpenseCalculator.Number(row, key);
    private static string? Text(Dictionary<string, string?> row, string key) => row.GetValueOrDefault(key);
    private static object? Key(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>SaveIn values a structure writes into its document table (later heads win, as successive Windows updates do).</summary>
    internal static Dictionary<string, decimal> SaveInValues(IEnumerable<Dictionary<string, string?>> rows, string table,
        IReadOnlyDictionary<string, ColumnShape> columns)
    {
        var values = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
            foreach (var (mapping, source) in new[] { ("Per_SaveIn", "Per"), ("Amt_SaveIn", "Amount") })
            {
                var field = Text(row, mapping)?.Trim();
                if (string.IsNullOrEmpty(field)) continue;
                if (!string.Equals(Text(row, "TableName")?.Trim(), table, StringComparison.OrdinalIgnoreCase))
                    throw Configuration($"Expense {Text(row, "ExpShortCode")} saves into an unsupported table.");
                if (!columns.TryGetValue(field, out var column) || !NumericTypes.Contains(column.Type))
                    throw Configuration($"Expense {Text(row, "ExpShortCode")} saves into an unsupported field {field}.");
                values[column.Name] = Number(row, source);
            }
        return values;
    }

    /// <summary>Heads without an amount field accumulate into CMN_Addition/CMN_Deduction by expense type.</summary>
    internal static (decimal Addition, decimal Deduction) CommonTotals(IEnumerable<Dictionary<string, string?>> rows)
    {
        decimal addition = 0, deduction = 0;
        foreach (var row in rows.Where(row => string.IsNullOrWhiteSpace(Text(row, "Amt_SaveIn"))))
        {
            var type = Text(row, "ExpType")?.Trim().ToUpperInvariant();
            if (type == "A") addition += Number(row, "Amount");
            else if (type == "D") deduction += Number(row, "Amount");
        }
        return (addition, deduction);
    }

    /// <summary>DMStructure.FSaveHeads/FPrepareSQLLedger: aggregate by (account, contra account) in first-seen order.</summary>
    internal static List<LedgerLine> BuildLedger(IReadOnlyList<Dictionary<string, string?>> rows,
        IReadOnlyList<ExpenseAllocation> allocations)
    {
        var entries = new List<LedgerLine>();
        foreach (var row in rows)
        {
            var account = Text(row, "Account") ?? "";
            var split = allocations.Where(allocation => string.Equals(allocation.ExpenseCode.Trim(),
                Text(row, "ExpCode")?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var direction = Text(row, "DrCr")?.Trim().ToUpperInvariant() ?? "";
            if (account.Trim().Length == 0 && split.Count == 0 || direction.Length == 0) continue;
            var contra = "";
            var contraName = "";
            var contraHead = Text(row, "ContraExp")?.Trim();
            if (!string.IsNullOrEmpty(contraHead))
            {
                var target = rows.FirstOrDefault(other => string.Equals(Text(other, "ExpShortCode")?.Trim(), contraHead,
                    StringComparison.OrdinalIgnoreCase));
                if (target is not null)
                {
                    contra = Text(target, "Account")?.Trim() ?? "";
                    var name = Text(target, "AccountName")?.Trim() ?? "";
                    contraName = name.Length > 50 ? name[..50] : name;
                }
            }
            if (split.Count > 0)
                foreach (var allocation in split)
                    Accumulate(entries, allocation.AccountCode, contra, contraName,
                        decimal.Parse(allocation.Amount ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture), direction);
            else Accumulate(entries, account, contra, contraName, Number(row, "Amount"), direction);
        }
        return entries;
    }

    private static void Accumulate(List<LedgerLine> entries, string account, string contra, string contraName, decimal amount, string direction)
    {
        var index = entries.FindIndex(entry => string.Equals(entry.SubCode.Trim(), account.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.ContraCode.Trim(), contra.Trim(), StringComparison.OrdinalIgnoreCase));
        var current = index < 0 ? 0 : entries[index].Amount;
        var next = direction switch { "D" => current + amount, "C" => current - amount, _ => current };
        var entry = new LedgerLine(account, contra, contraName, next);
        if (index < 0) entries.Add(entry); else entries[index] = entry;
        if (next == 0) entries.RemoveAt(index < 0 ? entries.Count - 1 : index);
    }

    /// <summary>FPrepareContraText: name padded to 37, amount right-aligned in 18, then Dr/Cr of the contra side.</summary>
    internal static string ContraText(string name, decimal amount, string side)
    {
        var shortName = name.Trim();
        shortName = shortName.Length > 35 ? shortName[..35] : shortName;
        var formatted = Math.Abs(amount).ToString("#,##0.00", IndianNumbers);
        return shortName.PadRight(37) + formatted.PadLeft(18) + " " + side;
    }

    // Windows formats with the workstation culture; recent GST postings in the ERP data use Indian digit grouping.
    private static readonly CultureInfo IndianNumbers = CultureInfo.GetCultureInfo("en-IN");

    internal static async Task DeleteHeaderAsync(SqlConnection connection, SqlTransaction transaction, string id, CancellationToken ct) =>
        await Database.ExecuteAsync(connection, transaction,
            "DELETE dbo.Ledger WHERE DocId=@id; DELETE dbo.SPExpenseMA WHERE DocId=@id; DELETE dbo.SPExpense WHERE DocId=@id;",
            ct, ("@id", id));

    internal static async Task DeleteLinesAsync(SqlConnection connection, SqlTransaction transaction, string id, CancellationToken ct) =>
        await Database.ExecuteAsync(connection, transaction, "DELETE dbo.SPExpenseLine WHERE DocId=@id", ct, ("@id", id));

    internal static async Task DeleteTermsAsync(SqlConnection connection, SqlTransaction transaction, string id, CancellationToken ct) =>
        await Database.ExecuteAsync(connection, transaction, "DELETE dbo.Term_Cond_Trans WHERE Ref_DocId=@id", ct, ("@id", id));

    /// <summary>DMStructure.FSaveHeads with ledger posting.</summary>
    internal static async Task SaveHeaderAsync(SqlConnection connection, SqlTransaction transaction, string table,
        IReadOnlyList<Dictionary<string, string?>> rows, IReadOnlyList<ExpenseAllocation> allocations,
        IReadOnlyDictionary<string, ColumnShape> columns, LedgerContext? ledger, CancellationToken ct)
    {
        var id = ledger?.DocumentId ?? throw new ArgumentNullException(nameof(ledger));
        await DeleteHeaderAsync(connection, transaction, id, ct);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var split = allocations.Where(allocation => string.Equals(allocation.ExpenseCode.Trim(),
                Text(row, "ExpCode")?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            await Database.ExecuteAsync(connection, transaction, """
                INSERT dbo.SPExpense(DocId,SNo,ExpCode,Per,Account,ExpType,DrCr,FormulaString,Site_Code,Per_SaveIn,Amt_SaveIn,
                  TableName,PerEditable,AmtEditable,ExpShortCode,Amount,FullValue,AcEditable,RoundOff,ContraExp,MA_YN,
                  ActualFormula,ExcludeFormula,CalLValOn,UniqueId,MandatoryPer,MandatoryAmt)
                VALUES(@id,@sno,@code,@per,@account,@type,@drcr,@formula,@site,@perIn,@amtIn,@table,@perEdit,@amtEdit,@short,
                  @amount,@full,@acEdit,@round,@contra,@ma,@actual,@exclude,@landed,@unique,@mandPer,@mandAmt)
                """, ct, ("@id", id), ("@sno", index + 1), ("@code", Key(Text(row, "ExpCode"))), ("@per", Number(row, "Per")),
                ("@account", Key(Text(row, "Account"))), ("@type", Text(row, "ExpType") ?? ""), ("@drcr", Text(row, "DrCr") ?? ""),
                ("@formula", Text(row, "FormulaString") ?? ""), ("@site", ledger.Site), ("@perIn", Key(Text(row, "Per_SaveIn"))),
                ("@amtIn", Key(Text(row, "Amt_SaveIn"))), ("@table", Text(row, "TableName") ?? ""),
                ("@perEdit", Text(row, "PerEditable") ?? ""), ("@amtEdit", Text(row, "AmtEditable") ?? ""),
                ("@short", Text(row, "ExpShortCode") ?? ""), ("@amount", Number(row, "Amount")), ("@full", Text(row, "FullValue") ?? ""),
                ("@acEdit", Text(row, "AcEditable") ?? ""), ("@round", Text(row, "RoundOff") ?? ""),
                ("@contra", Text(row, "ContraExp")?.Trim() ?? ""), ("@ma", split.Count > 0 ? "Y" : "N"),
                ("@actual", Text(row, "ActualFormula") ?? ""), ("@exclude", Text(row, "ExcludeFormula") ?? ""),
                ("@landed", Text(row, "CalLValOn") ?? ""), ("@unique", Text(row, "UniqueId") ?? ""),
                ("@mandPer", Text(row, "MandatoryPer") ?? ""), ("@mandAmt", Text(row, "MandatoryAmt") ?? ""));
            for (var position = 0; position < split.Count; position++)
                await Database.ExecuteAsync(connection, transaction, """
                    INSERT dbo.SPExpenseMA(DocId,SNo,ExpCode,Account,Site_Code,ExpShortCode,Amount)
                    VALUES(@id,@sno,@code,@account,@site,@short,@amount)
                    """, ct, ("@id", id), ("@sno", position), ("@code", Key(Text(row, "ExpCode"))),
                    ("@account", Key(split[position].AccountCode)), ("@site", ledger.Site), ("@short", Text(row, "ExpShortCode") ?? ""),
                    ("@amount", decimal.Parse(split[position].Amount ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture)));
        }
        var saveIn = SaveInValues(rows, table, columns);
        var (addition, deduction) = CommonTotals(rows);
        saveIn["CMN_Addition"] = addition;
        saveIn["CMN_Deduction"] = deduction;
        await UpdateAsync(connection, transaction, table, saveIn, [("DocId", id)], ct);
        var entries = BuildLedger(rows, allocations);
        var narration = ledger.Narration.Length > 200 ? ledger.Narration[..200] : ledger.Narration;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            await Database.ExecuteAsync(connection, transaction, """
                INSERT dbo.Ledger(DocId,Site_Code,V_No,RecId,V_SNo,Narration,V_Type,V_Prefix,SubCode,ContraSub,ContraText,
                  AmtDr,AmtCr,V_Date,RefNo,RefDate,Chq_No,Chq_Date)
                VALUES(@id,@site,@number,@reference,@sno,@narration,@voucher,@prefix,@sub,@contra,@contraText,
                  @debit,@credit,@date,@refNo,@refDate,NULL,NULL)
                """, ct, ("@id", id), ("@site", ledger.Site), ("@number", long.Parse(ledger.VoucherNumber, CultureInfo.InvariantCulture)),
                ("@reference", ledger.Reference), ("@sno", index + 1), ("@narration", narration), ("@voucher", ledger.VoucherType),
                ("@prefix", ledger.Prefix), ("@sub", Key(entry.SubCode)), ("@contra", Key(entry.ContraCode)),
                ("@contraText", ContraText(entry.ContraName, entry.Amount, entry.Amount > 0 ? "Cr" : "Dr")),
                ("@debit", entry.Amount > 0 ? entry.Amount : 0m), ("@credit", entry.Amount < 0 ? -entry.Amount : 0m),
                ("@date", ledger.Date), ("@refNo", Key(ledger.ReferenceNumber)), ("@refDate", ledger.ReferenceDate));
        }
    }

    /// <summary>DMStructureLine.FSaveHeads: line heads are numbered by line position and update that detail row.</summary>
    internal static async Task SaveLinesAsync(SqlConnection connection, SqlTransaction transaction, string id, string site,
        string table, IReadOnlyList<IReadOnlyList<Dictionary<string, string?>>> lines,
        IReadOnlyDictionary<string, ColumnShape> columns, CancellationToken ct)
    {
        await DeleteLinesAsync(connection, transaction, id, ct);
        for (var line = 0; line < lines.Count; line++)
        {
            var rows = lines[line];
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                await Database.ExecuteAsync(connection, transaction, """
                    INSERT dbo.SPExpenseLine(DocId,V_SNo,SNo,ExpCode,Per,ExpType,FormulaString,Site_Code,Per_SaveIn,Amt_SaveIn,
                      TableName,PerEditable,AmtEditable,ExpShortCode,Amount,FullValue,RoundOff,MandatoryAmt,MandatoryPer)
                    VALUES(@id,@line,@sno,@code,@per,@type,@formula,@site,@perIn,@amtIn,@table,@perEdit,@amtEdit,@short,
                      @amount,@full,@round,@mandAmt,@mandPer)
                    """, ct, ("@id", id), ("@line", line + 1), ("@sno", index + 1), ("@code", Key(Text(row, "ExpCode"))),
                    ("@per", Number(row, "Per")), ("@type", Text(row, "ExpType") ?? ""), ("@formula", Text(row, "FormulaString") ?? ""),
                    ("@site", site), ("@perIn", Key(Text(row, "Per_SaveIn"))), ("@amtIn", Key(Text(row, "Amt_SaveIn"))),
                    ("@table", Text(row, "TableName") ?? ""), ("@perEdit", Text(row, "PerEditable") ?? ""),
                    ("@amtEdit", Text(row, "AmtEditable") ?? ""), ("@short", Text(row, "ExpShortCode") ?? ""),
                    ("@amount", Number(row, "Amount")), ("@full", Text(row, "FullValue") ?? ""), ("@round", Text(row, "RoundOff") ?? ""),
                    ("@mandAmt", Text(row, "MandatoryAmt") ?? ""), ("@mandPer", Text(row, "MandatoryPer") ?? ""));
            }
            await UpdateAsync(connection, transaction, table, SaveInValues(rows, table, columns),
                [("DocId", id), ("V_SNo", line + 1)], ct);
        }
    }

    /// <summary>DMTermNCondition.FSaveHeads: snapshot rows numbered by position, then typed SaveIn fields.</summary>
    internal static async Task SaveTermsAsync(SqlConnection connection, SqlTransaction transaction, string id, string voucher,
        string table, IReadOnlyList<Dictionary<string, string?>> terms, IReadOnlyDictionary<string, ColumnShape> columns,
        CancellationToken ct)
    {
        await DeleteTermsAsync(connection, transaction, id, ct);
        var updates = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < terms.Count; index++)
        {
            var term = terms[index];
            var saveIn = Text(term, "SaveIn")?.Trim();
            await Database.ExecuteAsync(connection, transaction, """
                INSERT dbo.Term_Cond_Trans(TCMast_Code,V_SNo,TCManualCode,Ref_DocId,Value,SaveIn,TableName,TCFieldDataType,VType,ValueCode)
                VALUES(@code,@sno,@manual,@id,@value,@saveIn,@table,@type,@voucher,@valueCode)
                """, ct, ("@code", Key(Text(term, "Code"))), ("@sno", index + 1), ("@manual", Text(term, "TCManualCode") ?? ""),
                ("@id", id), ("@value", Text(term, "Value") ?? ""), ("@saveIn", Key(saveIn)), ("@table", table),
                ("@type", Text(term, "TCFieldDataType") ?? ""), ("@voucher", voucher), ("@valueCode", Key(Text(term, "ValueCode")?.Trim())));
            if (string.IsNullOrEmpty(saveIn)) continue;
            if (!columns.TryGetValue(saveIn, out var column))
                throw Configuration($"Term {Text(term, "Label")} saves into an unsupported field {saveIn}.");
            var value = Text(term, "Value")?.Trim() ?? "";
            updates[column.Name] = Text(term, "TCFieldDataType") switch
            {
                "1" or "2" => ExpenseCalculator.Number(new() { ["Value"] = value.Length == 0 ? null : value }, "Value"),
                "0" => value.Length == 0 ? null : DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "5" => Key(Text(term, "ValueCode")?.Trim()),
                _ => value
            };
            if (updates[column.Name] is string text && text.Length > column.Length && column.Length > 0)
                throw ApiFault.At(422, "term_length", $"{Text(term, "Label")} must not exceed {column.Length} characters.", $"terms[{index}].Value");
        }
        await UpdateAsync(connection, transaction, table, updates, [("DocId", id)], ct);
    }

    internal static async Task UpdateAsync<T>(SqlConnection connection, SqlTransaction transaction, string table,
        IReadOnlyDictionary<string, T> values, (string Column, object? Value)[] keys, CancellationToken ct)
    {
        if (values.Count == 0) return;
        static string Identifier(string name) => "[" + name.Replace("]", "]]") + "]";
        var parameters = values.Select((pair, index) => ($"@v{index}", (object?)pair.Value)).ToList();
        parameters.AddRange(keys.Select((pair, index) => ($"@k{index}", pair.Value)));
        var sql = $"UPDATE dbo.{Identifier(table)} SET {string.Join(",", values.Keys.Select((name, index) => $"{Identifier(name)}=@v{index}"))} " +
            $"WHERE {string.Join(" AND ", keys.Select((pair, index) => $"{Identifier(pair.Column)}=@k{index}"))}";
        if (await Database.ExecuteAsync(connection, transaction, sql, ct, [.. parameters]) != 1)
            throw new ApiFault(409, "write_conflict", "The record changed. Reload and retry.");
    }
}
