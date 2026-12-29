namespace OpenOfx.Core.Models;

public enum OfxVersion
{
    Ofx102 = 0,
    Ofx103 = 1,
    Ofx220 = 2
}

public enum OfxEncodingOption
{
    Windows1252 = 0,
    Utf8 = 1,
    AsciiSanitized = 2
}

public enum OfxDateFormatOption
{
    DateTimeBrt = 0,   // YYYYMMDD120000[-3:BRT]
    DateOnly = 1       // YYYYMMDD
}

public sealed class OfxExportOptions
{
    public OfxVersion Version { get; set; } = OfxVersion.Ofx102;
    public OfxEncodingOption Encoding { get; set; } = OfxEncodingOption.Windows1252;
    public OfxDateFormatOption DateFormat { get; set; } = OfxDateFormatOption.DateTimeBrt;
    public bool ForceBankAccountStructure { get; set; } = false;
    public bool RegenerateFitIds { get; set; } = false;
    public int MaxMemoLength { get; set; } = 255;
}

public sealed class CsvExportOptions
{
    public string Delimiter { get; set; } = ";";
    public bool BrazilianNumberFormat { get; set; } = true;
    public bool IncludeUtf8Bom { get; set; } = true;
}

public sealed class CsvImportOptions
{
    public string? Delimiter { get; set; }
    public string? DateColumn { get; set; }
    public string? DescriptionColumn { get; set; }
    public string? DetailsColumn { get; set; }
    public string? AmountColumn { get; set; }
    public string? TypeColumn { get; set; }
    public string? DocumentColumn { get; set; }
}

public sealed class XlsxExportOptions
{
    public string SheetName { get; set; } = "Extrato";
    public bool IncludeSummary { get; set; } = true;
}

public sealed class PdfExportOptions
{
    public string? CustomTitle { get; set; }
    public bool IncludeSummary { get; set; } = true;
}
