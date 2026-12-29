using System.Globalization;
using System.Text;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Ofx;

public sealed class OfxWriter
{
    static OfxWriter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public byte[] Write(BankStatement statement, OfxExportOptions? options = null)
    {
        options ??= new OfxExportOptions();
        FitIdGenerator.EnsureFitIds(statement, options.RegenerateFitIds);

        var text = WriteString(statement, options);
        var encoding = ResolveEncoding(options.Encoding);
        return encoding.GetBytes(text);
    }

    public string WriteString(BankStatement statement, OfxExportOptions? options = null)
    {
        options ??= new OfxExportOptions();
        FitIdGenerator.EnsureFitIds(statement, options.RegenerateFitIds);

        var isXml = options.Version == OfxVersion.Ofx220;
        var useCreditCard = statement.Kind == StatementKind.CreditCard && !options.ForceBankAccountStructure;

        var sb = new StringBuilder();
        AppendHeader(sb, options);

        var nowStr = FormatDate(DateOnly.FromDateTime(DateTime.UtcNow), options.DateFormat);
        var dtStart = statement.PeriodStart ?? (statement.Transactions.Count > 0 ? statement.Transactions.Min(t => t.DatePosted) : DateOnly.FromDateTime(DateTime.UtcNow));
        var dtEnd = statement.PeriodEnd ?? (statement.Transactions.Count > 0 ? statement.Transactions.Max(t => t.DatePosted) : dtStart);

        sb.AppendLine("<OFX>");
        sb.AppendLine("  <SIGNONMSGSRSV1>");
        sb.AppendLine("    <SONRS>");
        sb.AppendLine("      <STATUS>");
        sb.AppendLine("        <CODE>0</CODE>");
        sb.AppendLine("        <SEVERITY>INFO</SEVERITY>");
        sb.AppendLine("      </STATUS>");
        sb.AppendLine($"      <DTSERVER>{nowStr}</DTSERVER>");
        sb.AppendLine("      <LANGUAGE>POR</LANGUAGE>");
        if (!string.IsNullOrWhiteSpace(statement.BankName) || !string.IsNullOrWhiteSpace(statement.BankCode))
        {
            sb.AppendLine("      <FI>");
            sb.AppendLine($"        <ORG>{SanitizeText(string.IsNullOrWhiteSpace(statement.BankName) ? "OpenOFX" : statement.BankName, options, 64)}</ORG>");
            sb.AppendLine($"        <FID>{SanitizeText(string.IsNullOrWhiteSpace(statement.BankCode) ? "000" : statement.BankCode, options, 32)}</FID>");
            sb.AppendLine("      </FI>");
        }
        sb.AppendLine("    </SONRS>");
        sb.AppendLine("  </SIGNONMSGSRSV1>");

        if (useCreditCard)
        {
            sb.AppendLine("  <CREDITCARDMSGSRSV1>");
            sb.AppendLine("    <CCSTMTTRNRS>");
            sb.AppendLine("      <TRNUID>1</TRNUID>");
            sb.AppendLine("      <STATUS>");
            sb.AppendLine("        <CODE>0</CODE>");
            sb.AppendLine("        <SEVERITY>INFO</SEVERITY>");
            sb.AppendLine("      </STATUS>");
            sb.AppendLine("      <CCSTMTRS>");
            sb.AppendLine($"        <CURDEF>{SanitizeText(statement.Currency, options, 3)}</CURDEF>");
            sb.AppendLine("        <CCACCTFROM>");
            sb.AppendLine($"          <ACCTID>{SanitizeText(string.IsNullOrWhiteSpace(statement.AccountId) ? "0000" : statement.AccountId, options, 32)}</ACCTID>");
            sb.AppendLine("        </CCACCTFROM>");
        }
        else
        {
            sb.AppendLine("  <BANKMSGSRSV1>");
            sb.AppendLine("    <STMTTRNRS>");
            sb.AppendLine("      <TRNUID>1</TRNUID>");
            sb.AppendLine("      <STATUS>");
            sb.AppendLine("        <CODE>0</CODE>");
            sb.AppendLine("        <SEVERITY>INFO</SEVERITY>");
            sb.AppendLine("      </STATUS>");
            sb.AppendLine("      <STMTRS>");
            sb.AppendLine($"        <CURDEF>{SanitizeText(statement.Currency, options, 3)}</CURDEF>");
            sb.AppendLine("        <BANKACCTFROM>");
            sb.AppendLine($"          <BANKID>{SanitizeText(string.IsNullOrWhiteSpace(statement.BankCode) ? "000" : statement.BankCode, options, 12)}</BANKID>");
            if (!string.IsNullOrWhiteSpace(statement.BranchId))
                sb.AppendLine($"          <BRANCHID>{SanitizeText(statement.BranchId, options, 22)}</BRANCHID>");
            sb.AppendLine($"          <ACCTID>{SanitizeText(string.IsNullOrWhiteSpace(statement.AccountId) ? "000000" : statement.AccountId, options, 32)}</ACCTID>");
            sb.AppendLine($"          <ACCTTYPE>{MapAccountType(statement.AccountType)}</ACCTTYPE>");
            sb.AppendLine("        </BANKACCTFROM>");
        }

        sb.AppendLine("        <BANKTRANLIST>");
        sb.AppendLine($"          <DTSTART>{FormatDate(dtStart, options.DateFormat)}</DTSTART>");
        sb.AppendLine($"          <DTEND>{FormatDate(dtEnd, options.DateFormat)}</DTEND>");

        foreach (var tx in statement.Transactions)
        {
            sb.AppendLine("          <STMTTRN>");
            sb.AppendLine($"            <TRNTYPE>{MapOfxTrnType(tx)}</TRNTYPE>");
            sb.AppendLine($"            <DTPOSTED>{FormatDate(tx.DatePosted, options.DateFormat)}</DTPOSTED>");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"            <TRNAMT>{tx.Amount:F2}</TRNAMT>"));
            sb.AppendLine($"            <FITID>{SanitizeText(tx.FitId, options, 64)}</FITID>");
            if (!string.IsNullOrWhiteSpace(tx.CheckNum))
                sb.AppendLine($"            <CHECKNUM>{SanitizeText(tx.CheckNum, options, 32)}</CHECKNUM>");
            if (!string.IsNullOrWhiteSpace(tx.RefNum))
                sb.AppendLine($"            <REFNUM>{SanitizeText(tx.RefNum, options, 32)}</REFNUM>");
            if (!string.IsNullOrWhiteSpace(tx.Payee))
                sb.AppendLine($"            <NAME>{SanitizeText(tx.Payee, options, 32)}</NAME>");
            sb.AppendLine($"            <MEMO>{SanitizeText(tx.Memo, options, options.MaxMemoLength)}</MEMO>");
            sb.AppendLine("          </STMTTRN>");
        }

        sb.AppendLine("        </BANKTRANLIST>");

        var ledgerBalance = useCreditCard
            ? -(statement.InvoiceTotal ?? Math.Abs(statement.NetMovement))
            : (statement.ClosingBalance ?? (statement.OpeningBalance.HasValue ? statement.OpeningBalance.Value + statement.NetMovement : statement.NetMovement));

        sb.AppendLine("        <LEDGERBAL>");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"          <BALAMT>{ledgerBalance:F2}</BALAMT>"));
        sb.AppendLine($"          <DTASOF>{FormatDate(dtEnd, options.DateFormat)}</DTASOF>");
        sb.AppendLine("        </LEDGERBAL>");

        if (useCreditCard)
        {
            sb.AppendLine("      </CCSTMTRS>");
            sb.AppendLine("    </CCSTMTTRNRS>");
            sb.AppendLine("  </CREDITCARDMSGSRSV1>");
        }
        else
        {
            sb.AppendLine("      </STMTRS>");
            sb.AppendLine("    </STMTTRNRS>");
            sb.AppendLine("  </BANKMSGSRSV1>");
        }

        sb.AppendLine("</OFX>");
        _ = isXml;
        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, OfxExportOptions options)
    {
        if (options.Version == OfxVersion.Ofx220)
        {
            var xmlEncoding = options.Encoding == OfxEncodingOption.Windows1252 ? "windows-1252" : "UTF-8";
            sb.AppendLine($"<?xml version=\"1.0\" encoding=\"{xmlEncoding}\"?>");
            sb.AppendLine("<?OFX OFXHEADER=\"200\" VERSION=\"220\" SECURITY=\"NONE\" OLDFILEUID=\"NONE\" NEWFILEUID=\"NONE\"?>");
            sb.AppendLine();
            return;
        }

        var versionStr = options.Version == OfxVersion.Ofx103 ? "103" : "102";
        var (encHeader, charsetHeader) = options.Encoding switch
        {
            OfxEncodingOption.Utf8 => ("UTF-8", "NONE"),
            OfxEncodingOption.AsciiSanitized => ("USASCII", "1252"),
            _ => ("USASCII", "1252")
        };

        sb.AppendLine("OFXHEADER:100");
        sb.AppendLine("DATA:OFXSGML");
        sb.AppendLine($"VERSION:{versionStr}");
        sb.AppendLine("SECURITY:NONE");
        sb.AppendLine($"ENCODING:{encHeader}");
        sb.AppendLine($"CHARSET:{charsetHeader}");
        sb.AppendLine("COMPRESSION:NONE");
        sb.AppendLine("OLDFILEUID:NONE");
        sb.AppendLine("NEWFILEUID:NONE");
        sb.AppendLine();
    }

    private static Encoding ResolveEncoding(OfxEncodingOption option) => option switch
    {
        OfxEncodingOption.Utf8 => new UTF8Encoding(false),
        OfxEncodingOption.AsciiSanitized => Encoding.ASCII,
        _ => Encoding.GetEncoding(1252)
    };

    private static string FormatDate(DateOnly date, OfxDateFormatOption format) => format switch
    {
        OfxDateFormatOption.DateOnly => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        _ => $"{date:yyyyMMdd}120000[-3:BRT]"
    };

    private static string MapAccountType(AccountType type) => type switch
    {
        AccountType.Savings => "SAVINGS",
        AccountType.CreditLine => "CREDITLINE",
        _ => "CHECKING"
    };

    private static string MapOfxTrnType(Transaction tx) => tx.Type switch
    {
        TransactionType.Credit => "CREDIT",
        TransactionType.Debit => "DEBIT",
        TransactionType.Transfer => "XFER",
        TransactionType.Fee => "FEE",
        TransactionType.Interest => "INT",
        TransactionType.Payment => "PAYMENT",
        TransactionType.Pix => tx.Amount >= 0 ? "CREDIT" : "DEBIT",
        _ => tx.Amount >= 0 ? "CREDIT" : "DEBIT"
    };

    private static string SanitizeText(string? value, OfxExportOptions options, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var s = value.Replace("\r", " ").Replace("\n", " ").Trim();
        if (options.Encoding == OfxEncodingOption.AsciiSanitized)
            s = BrazilianNumberParser.RemoveDiacritics(s);

        // Escape XML/SGML special characters
        s = s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        if (s.Length > maxLength)
            s = s[..maxLength];
        return s;
    }
}
