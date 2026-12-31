using System.Globalization;
using System.Security;
using System.Text;
using GstDeck.Core;

namespace GstDeck.Samples;

/// <summary>Writes XML in the shape of a TallyPrime export. Debits are negative, as in Tally.</summary>
public sealed class TallyWriter(TextWriter w)
{
    private static string X(string s) => SecurityElement.Escape(s);
    private static string A(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);

    public void Start(string company) => w.Write($"<ENVELOPE>\r\n <HEADER><TALLYREQUEST>Import Data</TALLYREQUEST></HEADER>\r\n <BODY><IMPORTDATA><REQUESTDESC><REPORTNAME>All Masters</REPORTNAME><STATICVARIABLES><SVCURRENTCOMPANY>{X(company)}</SVCURRENTCOMPANY></STATICVARIABLES></REQUESTDESC>\r\n <REQUESTDATA>\r\n");
    public void End() => w.Write(" </REQUESTDATA></IMPORTDATA></BODY>\r\n</ENVELOPE>\r\n");
    public void Group(string name, string parent) => w.Write($"  <TALLYMESSAGE xmlns:UDF=\"TallyUDF\"><GROUP NAME=\"{X(name)}\" RESERVEDNAME=\"\"><PARENT>{(parent.Length == 0 ? "&#4; Primary" : X(parent))}</PARENT></GROUP></TALLYMESSAGE>\r\n");
    public void Type(string name, string parent) => w.Write($"  <TALLYMESSAGE xmlns:UDF=\"TallyUDF\"><VOUCHERTYPE NAME=\"{X(name)}\"><PARENT>{X(parent)}</PARENT></VOUCHERTYPE></TALLYMESSAGE>\r\n");
    public void Ledger(string name, string parent, string gstin = "", string head = "") => w.Write($"  <TALLYMESSAGE xmlns:UDF=\"TallyUDF\"><LEDGER NAME=\"{X(name)}\" RESERVEDNAME=\"\"><PARENT>{X(parent)}</PARENT>{(gstin.Length > 0 ? $"<LEDGSTREGDETAILS.LIST><APPLICABLEFROM>20250401</APPLICABLEFROM><GSTIN>{gstin}</GSTIN></LEDGSTREGDETAILS.LIST>" : "")}{(head.Length > 0 ? $"<GSTDUTYHEAD>{head}</GSTDUTYHEAD>" : "")}</LEDGER></TALLYMESSAGE>\r\n");

    /// <param name="lines">Ledger and amount; plus is debit. A bill is "New:ref" or "Agst:ref".</param>
    public void Voucher(string type, string no, DateOnly date, string party, IEnumerable<(string Ledger, decimal Debit, string Bill)> lines, string reference = "", DateOnly? refDate = null, string narration = "", string extra = "", string pos = "")
    {
        var sb = new StringBuilder();
        sb.Append($"  <TALLYMESSAGE xmlns:UDF=\"TallyUDF\"><VOUCHER VCHTYPE=\"{X(type)}\" ACTION=\"Create\"><DATE>{date:yyyyMMdd}</DATE>");
        if (refDate is { } r) sb.Append($"<REFERENCEDATE>{r:yyyyMMdd}</REFERENCEDATE>");
        if (narration.Length > 0) sb.Append($"<NARRATION>{X(narration)}</NARRATION>");
        sb.Append($"<PARTYLEDGERNAME>{X(party)}</PARTYLEDGERNAME><VOUCHERTYPENAME>{X(type)}</VOUCHERTYPENAME>");
        if (reference.Length > 0) sb.Append($"<REFERENCE>{X(reference)}</REFERENCE>");
        if (pos.Length > 0) sb.Append($"<PLACEOFSUPPLY>{X(pos)}</PLACEOFSUPPLY>");
        sb.Append($"<VOUCHERNUMBER>{X(no)}</VOUCHERNUMBER>{extra}\r\n");
        foreach (var (ledger, debit, bill) in lines)
        {
            sb.Append($"   <ALLLEDGERENTRIES.LIST><LEDGERNAME>{X(ledger)}</LEDGERNAME><ISDEEMEDPOSITIVE>{(debit > 0 ? "Yes" : "No")}</ISDEEMEDPOSITIVE><AMOUNT>{A(-debit)}</AMOUNT>");
            if (bill.Length > 0) sb.Append($"<BILLALLOCATIONS.LIST><NAME>{X(bill[(bill.IndexOf(':') + 1)..])}</NAME><BILLTYPE>{(bill.StartsWith("New") ? "New Ref" : "Agst Ref")}</BILLTYPE><AMOUNT>{A(-debit)}</AMOUNT></BILLALLOCATIONS.LIST>");
            sb.Append("</ALLLEDGERENTRIES.LIST>\r\n");
        }
        sb.Append("  </VOUCHER></TALLYMESSAGE>\r\n");
        w.Write(sb);
    }

    public void StandardGroups()
    {
        foreach (var (g, p) in new[] { ("Current Liabilities", ""), ("Duties & Taxes", "Current Liabilities"), ("Sundry Creditors", "Current Liabilities"), ("Current Assets", ""), ("Sundry Debtors", "Current Assets"), ("Bank Accounts", "Current Assets"),
                     ("Purchase Accounts", ""), ("Sales Accounts", ""), ("Direct Expenses", ""), ("Indirect Expenses", ""), ("Fixed Assets", ""), ("Local Suppliers", "Sundry Creditors") }) Group(g, p);
    }
}

public static class BigTally
{
    /// <summary>A long file for checking speed and memory: every voucher is a simple 18% purchase in October 2026.</summary>
    public static void Write(string path, int vouchers)
    {
        using var w = new StreamWriter(path, false, Encoding.Unicode);
        var t = new TallyWriter(w);
        t.Start("Big Sample Company"); t.StandardGroups();
        t.Ledger("Goods Purchase", "Purchase Accounts"); t.Ledger("Input CGST 9%", "Duties & Taxes"); t.Ledger("Input SGST 9%", "Duties & Taxes");
        for (var i = 0; i < 200; i++) t.Ledger($"Supplier {i:000}", "Local Suppliers", SampleSet.MadeUp("29", 5000 + i));
        for (var i = 0; i < vouchers; i++)
        {
            var d = new DateOnly(2026, 10, 1 + i % 31); var s = $"Supplier {i % 200:000}";
            t.Voucher("Purchase", $"B{i}", d, s, [(s, -118, ""), ("Goods Purchase", 100, ""), ("Input CGST 9%", 9, ""), ("Input SGST 9%", 9, "")], $"INV/{i}", d);
        }
        t.End();
    }
}
