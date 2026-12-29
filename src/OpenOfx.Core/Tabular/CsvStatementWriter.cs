using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Tabular;

public sealed class CsvStatementWriter
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public byte[] Write(BankStatement statement, CsvExportOptions? options = null)
    {
        options ??= new CsvExportOptions();
        FitIdGenerator.EnsureFitIds(statement);

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, new UTF8Encoding(options.IncludeUtf8Bom), leaveOpen: true);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = string.IsNullOrEmpty(options.Delimiter) ? ";" : options.Delimiter
        };

        using var csv = new CsvWriter(writer, config);
        csv.WriteField("Data");
        csv.WriteField("Tipo");
        csv.WriteField("Descrição");
        csv.WriteField("Documento");
        csv.WriteField("Valor");
        csv.WriteField("FITID");
        csv.NextRecord();

        var culture = options.BrazilianNumberFormat ? PtBr : CultureInfo.InvariantCulture;

        foreach (var tx in statement.Transactions)
        {
            csv.WriteField(tx.DatePosted.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            csv.WriteField(tx.Amount >= 0 ? "Entrada" : "Saída");
            csv.WriteField(tx.Memo);
            csv.WriteField(tx.CheckNum ?? tx.RefNum ?? string.Empty);
            csv.WriteField(tx.Amount.ToString("F2", culture));
            csv.WriteField(tx.FitId);
            csv.NextRecord();
        }

        writer.Flush();
        return ms.ToArray();
    }
}
