using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Tabular;

public sealed class CsvStatementReader
{
    static CsvStatementReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ParseResult Read(Stream stream, CsvImportOptions? options = null)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Read(ms.ToArray(), options);
    }

    public ParseResult Read(byte[] bytes, CsvImportOptions? options = null)
    {
        var text = DecodeBestEffort(bytes);
        return ReadString(text, options);
    }

    public ParseResult ReadString(string content, CsvImportOptions? options = null)
    {
        options ??= new CsvImportOptions();
        var delimiter = options.Delimiter ?? DetectDelimiter(content);

        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null,
            TrimOptions = TrimOptions.Trim
        };

        using var reader = new StringReader(content);
        using var csv = new CsvReader(reader, config);

        if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is null)
            throw new FormatException("Arquivo CSV vazio ou sem cabeçalho.");

        var headers = csv.HeaderRecord;
        var dateIdx = FindColumn(headers, options.DateColumn, ["data", "date", "dtposted", "dia"]);
        var descIdx = FindColumn(headers, options.DescriptionColumn, ["lançamento", "lancamento", "histórico", "historico", "descrição", "descricao", "memo", "description"]);
        var detailsIdx = FindColumn(headers, options.DetailsColumn, ["detalhes", "details", "complemento"]);
        var amountIdx = FindColumn(headers, options.AmountColumn, ["valor", "amount", "trnamt", "quantia"]);
        var typeIdx = FindColumn(headers, options.TypeColumn, ["tipo lançamento", "tipo lancamento", "tipo", "type", "trntype"]);
        var docIdx = FindColumn(headers, options.DocumentColumn, ["n° documento", "nº documento", "documento", "doc", "checknum", "refnum"]);
        var fitIdIdx = FindColumn(headers, null, ["fitid", "identificador", "id"]);

        if (dateIdx < 0 || amountIdx < 0)
            throw new FormatException("Não foi possível identificar as colunas de Data e Valor no CSV.");

        var statement = new BankStatement();
        var warnings = new List<string>();

        // Detect BB CSV preset
        var isBbCsv = headers.Any(h => h.Contains("Lançamento", StringComparison.OrdinalIgnoreCase))
                      && headers.Any(h => h.Contains("Tipo Lançamento", StringComparison.OrdinalIgnoreCase));
        var isNubankCsv = headers.Any(h => h.Equals("Identificador", StringComparison.OrdinalIgnoreCase))
                          && headers.Any(h => h.Equals("Data", StringComparison.OrdinalIgnoreCase))
                          && headers.Any(h => h.Equals("Valor", StringComparison.OrdinalIgnoreCase));
        if (isBbCsv)
        {
            statement.BankCode = "001";
            statement.BankName = "Banco do Brasil";
        }
        else if (isNubankCsv)
        {
            statement.BankCode = "260";
            statement.BankName = "Nubank";
        }

        var rowNumber = 1;
        while (csv.Read())
        {
            rowNumber++;
            var rawDate = SafeGet(csv, dateIdx);
            var rawDesc = descIdx >= 0 ? SafeGet(csv, descIdx) : string.Empty;
            var rawDetails = detailsIdx >= 0 ? SafeGet(csv, detailsIdx) : string.Empty;
            var rawAmount = SafeGet(csv, amountIdx);
            var rawType = typeIdx >= 0 ? SafeGet(csv, typeIdx) : string.Empty;
            var rawDoc = docIdx >= 0 ? SafeGet(csv, docIdx) : string.Empty;
            var rawFitId = fitIdIdx >= 0 ? SafeGet(csv, fitIdIdx) : string.Empty;

            if (string.IsNullOrWhiteSpace(rawDate) && string.IsNullOrWhiteSpace(rawDesc) && string.IsNullOrWhiteSpace(rawAmount))
                continue;

            var descNormalized = BrazilianNumberParser.RemoveDiacritics(rawDesc).Trim().ToUpperInvariant();

            // Handle summary balance rows (e.g., Banco do Brasil CSV)
            if (descNormalized.Contains("SALDO ANTERIOR"))
            {
                if (BrazilianNumberParser.TryParseAmount(rawAmount, out var openBal))
                    statement.OpeningBalance = openBal;
                continue;
            }

            if (descNormalized is "SALDO DO DIA" or "S A L D O" or "SALDO" or "SALDO ATUAL" or "SALDO FINAL")
            {
                if (BrazilianNumberParser.TryParseAmount(rawAmount, out var closeBal))
                    statement.ClosingBalance = closeBal;
                continue;
            }

            if (!BrazilianNumberParser.TryParseDate(rawDate, out var date))
            {
                warnings.Add($"Linha {rowNumber} ignorada: data inválida '{rawDate}'.");
                continue;
            }

            if (!BrazilianNumberParser.TryParseAmount(rawAmount, out var amount))
            {
                warnings.Add($"Linha {rowNumber} ignorada: valor inválido '{rawAmount}'.");
                continue;
            }

            // Apply sign from Type column if amount came unsigned
            if (amount > 0 && (rawType.Contains("Saída", StringComparison.OrdinalIgnoreCase) ||
                               rawType.Contains("Saida", StringComparison.OrdinalIgnoreCase) ||
                               rawType.Equals("D", StringComparison.OrdinalIgnoreCase) ||
                               rawType.Equals("DEBIT", StringComparison.OrdinalIgnoreCase)))
            {
                amount = -amount;
            }

            var memo = string.IsNullOrWhiteSpace(rawDetails)
                ? rawDesc.Trim()
                : string.IsNullOrWhiteSpace(rawDesc)
                    ? rawDetails.Trim()
                    : $"{rawDesc.Trim()} - {rawDetails.Trim()}";

            statement.Transactions.Add(new Transaction
            {
                FitId = rawFitId.Trim(),
                DatePosted = date,
                Amount = amount,
                Memo = memo,
                CheckNum = string.IsNullOrWhiteSpace(rawDoc) ? null : rawDoc.Trim(),
                Type = InferType(memo, amount),
                SourceLine = rowNumber
            });
        }

        FitIdGenerator.EnsureFitIds(statement);

        if (statement.Transactions.Count > 0)
        {
            statement.PeriodStart = statement.Transactions.Min(t => t.DatePosted);
            statement.PeriodEnd = statement.Transactions.Max(t => t.DatePosted);
        }

        return new ParseResult
        {
            Statement = statement,
            Diagnostics = new ParseDiagnostics
            {
                SourceFormat = "CSV",
                DetectedParser = isBbCsv ? "CSV (Banco do Brasil)" : (isNubankCsv ? "CSV (Nubank)" : "CSV (Genérico)"),
                DetectionConfidence = (isBbCsv || isNubankCsv) ? 95 : 80,
                BalanceCheck = BalanceValidator.Validate(statement),
                Warnings = warnings,
                PotentialDuplicates = DuplicateDetector.Detect(statement),
                AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(content.Replace("\r\n", "\n").Split('\n'), 25)
            }
        };
    }

    private static string DetectDelimiter(string content)
    {
        var firstLine = content.Split('\n', 2)[0];
        var semicolons = firstLine.Count(c => c == ';');
        var commas = firstLine.Count(c => c == ',');
        return semicolons > commas ? ";" : ",";
    }

    private static int FindColumn(string[] headers, string? explicitName, string[] candidates)
    {
        if (!string.IsNullOrWhiteSpace(explicitName))
        {
            for (var i = 0; i < headers.Length; i++)
                if (headers[i].Trim().Equals(explicitName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
        }

        for (var i = 0; i < headers.Length; i++)
        {
            var normalized = BrazilianNumberParser.RemoveDiacritics(headers[i]).Trim().ToLowerInvariant();
            if (candidates.Any(c => normalized == BrazilianNumberParser.RemoveDiacritics(c).ToLowerInvariant()))
                return i;
        }

        for (var i = 0; i < headers.Length; i++)
        {
            var normalized = BrazilianNumberParser.RemoveDiacritics(headers[i]).Trim().ToLowerInvariant();
            if (candidates.Any(c => normalized.Contains(BrazilianNumberParser.RemoveDiacritics(c).ToLowerInvariant())))
                return i;
        }

        return -1;
    }

    private static string SafeGet(CsvReader csv, int index)
    {
        if (index < 0) return string.Empty;
        return csv.TryGetField<string>(index, out var val) ? (val ?? string.Empty) : string.Empty;
    }

    private static TransactionType InferType(string memo, decimal amount)
    {
        if (memo.Contains("PIX", StringComparison.OrdinalIgnoreCase)) return TransactionType.Pix;
        if (memo.Contains("JUROS", StringComparison.OrdinalIgnoreCase)) return TransactionType.Interest;
        if (memo.Contains("IOF", StringComparison.OrdinalIgnoreCase) || memo.Contains("TARIFA", StringComparison.OrdinalIgnoreCase)) return TransactionType.Fee;
        if (memo.Contains("PAGAMENTO", StringComparison.OrdinalIgnoreCase)) return TransactionType.Payment;
        return amount >= 0 ? TransactionType.Credit : TransactionType.Debit;
    }

    private static string DecodeBestEffort(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }
}
