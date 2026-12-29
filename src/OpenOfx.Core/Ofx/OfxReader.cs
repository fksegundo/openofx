using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Ofx;

public sealed partial class OfxReader
{
    static OfxReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ParseResult Read(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Read(ms.ToArray());
    }

    public ParseResult Read(byte[] bytes)
    {
        var encoding = DetectEncoding(bytes);
        var content = encoding.GetString(bytes);
        return ReadString(content);
    }

    public ParseResult ReadString(string content)
    {
        var statement = new BankStatement();
        var warnings = new List<string>();

        var ofxStart = content.IndexOf("<OFX>", StringComparison.OrdinalIgnoreCase);
        if (ofxStart < 0)
        {
            throw new FormatException("Arquivo OFX inválido: tag <OFX> não encontrada.");
        }

        var body = content[ofxStart..];
        var isCreditCard = body.Contains("<CREDITCARDMSGSRSV1>", StringComparison.OrdinalIgnoreCase)
                           || body.Contains("<CCSTMTRS>", StringComparison.OrdinalIgnoreCase);
        statement.Kind = isCreditCard ? StatementKind.CreditCard : StatementKind.BankAccount;

        statement.BankName = ReadFirstTag(body, "ORG") ?? string.Empty;
        statement.BankCode = NormalizeBankCode(ReadFirstTag(body, "BANKID") ?? ReadFirstTag(body, "FID") ?? string.Empty);
        statement.BranchId = ReadFirstTag(body, "BRANCHID") ?? string.Empty;
        statement.AccountId = ReadFirstTag(body, "ACCTID") ?? string.Empty;
        statement.Currency = ReadFirstTag(body, "CURDEF") ?? "BRL";

        var acctType = ReadFirstTag(body, "ACCTTYPE")?.ToUpperInvariant();
        statement.AccountType = acctType switch
        {
            "SAVINGS" => AccountType.Savings,
            "CREDITLINE" => AccountType.CreditLine,
            _ => AccountType.Checking
        };

        if (TryParseOfxDate(ReadFirstTag(body, "DTSTART"), out var dtStart))
            statement.PeriodStart = dtStart;
        if (TryParseOfxDate(ReadFirstTag(body, "DTEND"), out var dtEnd))
            statement.PeriodEnd = dtEnd;

        var ledgerBlock = ExtractBlock(body, "LEDGERBAL");
        if (ledgerBlock is not null &&
            decimal.TryParse(ReadFirstTag(ledgerBlock, "BALAMT"), NumberStyles.Any, CultureInfo.InvariantCulture, out var balAmt))
        {
            if (isCreditCard)
                statement.InvoiceTotal = Math.Abs(balAmt);
            else
                statement.ClosingBalance = balAmt;
        }

        // Parse transactions
        foreach (var trnBlock in ExtractAllBlocks(body, "STMTTRN"))
        {
            var dtRaw = ReadFirstTag(trnBlock, "DTPOSTED");
            var amtRaw = ReadFirstTag(trnBlock, "TRNAMT");
            var fitId = ReadFirstTag(trnBlock, "FITID") ?? string.Empty;
            var trnType = ReadFirstTag(trnBlock, "TRNTYPE") ?? string.Empty;
            var memo = ReadFirstTag(trnBlock, "MEMO") ?? string.Empty;
            var name = ReadFirstTag(trnBlock, "NAME");
            var checkNum = ReadFirstTag(trnBlock, "CHECKNUM");
            var refNum = ReadFirstTag(trnBlock, "REFNUM");

            if (!TryParseOfxDate(dtRaw, out var datePosted))
            {
                warnings.Add($"Transação ignorada por data inválida: '{dtRaw}'.");
                continue;
            }

            if (!decimal.TryParse(amtRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount))
            {
                warnings.Add($"Transação ignorada por valor inválido: '{amtRaw}'.");
                continue;
            }

            var finalMemo = string.IsNullOrWhiteSpace(memo) ? (name ?? string.Empty) : memo;
            statement.Transactions.Add(new Transaction
            {
                FitId = fitId.Trim(),
                DatePosted = datePosted,
                Amount = amount,
                Type = MapTransactionType(trnType, amount, finalMemo),
                Memo = finalMemo.Trim(),
                Payee = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
                CheckNum = string.IsNullOrWhiteSpace(checkNum) ? null : checkNum.Trim(),
                RefNum = string.IsNullOrWhiteSpace(refNum) ? null : refNum.Trim()
            });
        }

        FitIdGenerator.EnsureFitIds(statement);

        if (statement.Transactions.Count > 0)
        {
            statement.PeriodStart ??= statement.Transactions.Min(t => t.DatePosted);
            statement.PeriodEnd ??= statement.Transactions.Max(t => t.DatePosted);
        }

        var diagnostics = new ParseDiagnostics
        {
            SourceFormat = "OFX",
            DetectedParser = isCreditCard ? "OFX (Cartão de Crédito)" : "OFX (Conta Corrente)",
            DetectionConfidence = 100,
            BalanceCheck = BalanceValidator.Validate(statement),
            Warnings = warnings,
            PotentialDuplicates = DuplicateDetector.Detect(statement),
            AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(content.Replace("\r\n", "\n").Split('\n'), 25)
        };

        return new ParseResult
        {
            Statement = statement,
            Diagnostics = diagnostics
        };
    }

    private static Encoding DetectEncoding(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8;

        var headerSample = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 512));
        if (headerSample.Contains("ENCODING:UTF-8", StringComparison.OrdinalIgnoreCase) ||
            headerSample.Contains("CHARSET:UTF-8", StringComparison.OrdinalIgnoreCase) ||
            headerSample.Contains("encoding=\"UTF-8\"", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8;
        }

        if (headerSample.Contains("CHARSET:1252", StringComparison.OrdinalIgnoreCase) ||
            headerSample.Contains("ISO-8859-1", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.GetEncoding(1252);
        }

        // Try strict UTF-8, fallback to Windows-1252
        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes);
            return Encoding.UTF8;
        }
        catch
        {
            return Encoding.GetEncoding(1252);
        }
    }

    private static string? ReadFirstTag(string block, string tagName)
    {
        var regex = new Regex($@"<{tagName}>([^<\r\n]+)", RegexOptions.IgnoreCase);
        var match = regex.Match(block);
        if (!match.Success) return null;
        return WebUtility.HtmlDecode(match.Groups[1].Value.Trim());
    }

    private static string? ExtractBlock(string text, string tagName)
    {
        var open = $"<{tagName}>";
        var close = $"</{tagName}>";
        var start = text.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var end = text.IndexOf(close, start + open.Length, StringComparison.OrdinalIgnoreCase);
        return end < 0 ? text[start..] : text[start..(end + close.Length)];
    }

    private static IEnumerable<string> ExtractAllBlocks(string text, string tagName)
    {
        var open = $"<{tagName}>";
        var close = $"</{tagName}>";
        var pos = 0;
        while (pos < text.Length)
        {
            var start = text.IndexOf(open, pos, StringComparison.OrdinalIgnoreCase);
            if (start < 0) yield break;

            var nextOpen = text.IndexOf(open, start + open.Length, StringComparison.OrdinalIgnoreCase);
            var end = text.IndexOf(close, start + open.Length, StringComparison.OrdinalIgnoreCase);

            if (end >= 0 && (nextOpen < 0 || end < nextOpen))
            {
                yield return text[start..(end + close.Length)];
                pos = end + close.Length;
            }
            else if (nextOpen >= 0)
            {
                yield return text[start..nextOpen];
                pos = nextOpen;
            }
            else
            {
                var listEnd = text.IndexOf("</BANKTRANLIST>", start + open.Length, StringComparison.OrdinalIgnoreCase);
                yield return listEnd >= 0 ? text[start..listEnd] : text[start..];
                yield break;
            }
        }
    }

    private static bool TryParseOfxDate(string? raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var match = OfxDateRegex().Match(raw.Trim());
        if (!match.Success) return false;

        var yyyymmdd = match.Groups[1].Value;
        return DateOnly.TryParseExact(yyyymmdd, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string NormalizeBankCode(string raw)
    {
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        return digits.Length is > 0 and < 3 ? digits.PadLeft(3, '0') : digits;
    }

    private static TransactionType MapTransactionType(string trnType, decimal amount, string memo)
    {
        var upper = trnType.Trim().ToUpperInvariant();
        if (memo.Contains("PIX", StringComparison.OrdinalIgnoreCase))
            return TransactionType.Pix;

        return upper switch
        {
            "CREDIT" or "DEP" => TransactionType.Credit,
            "DEBIT" or "ATM" or "POS" => TransactionType.Debit,
            "XFER" => TransactionType.Transfer,
            "FEE" or "SRVCHG" => TransactionType.Fee,
            "INT" => TransactionType.Interest,
            "PAYMENT" => TransactionType.Payment,
            _ => amount >= 0 ? TransactionType.Credit : TransactionType.Debit
        };
    }

    [GeneratedRegex(@"^(\d{8})")]
    private static partial Regex OfxDateRegex();
}
