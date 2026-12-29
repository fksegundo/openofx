using System.Text;
using System.Text.RegularExpressions;

namespace OpenOfx.Core.Validation;

public static partial class DiagnosticSanitizer
{
    public static string BuildSkeleton(IEnumerable<string> rawLines, int maxLines = 40)
    {
        var sb = new StringBuilder();
        var count = 0;
        foreach (var raw in rawLines)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            sb.AppendLine(SanitizeLine(raw));
            if (++count >= maxLines) break;
        }
        return sb.ToString().TrimEnd();
    }

    public static string SanitizeLine(string line)
    {
        var s = line.Trim();
        s = PersonalPrefixRegex().Replace(s, "$1 [MASKED]");
        s = CpfRegex().Replace(s, "CPF_MASKED");
        s = CnpjRegex().Replace(s, "CNPJ_MASKED");
        s = FullDateRegex().Replace(s, "DD/MM/YYYY");
        s = ShortDateRegex().Replace(s, "DD/MM");
        s = MoneyRegex().Replace(s, m =>
        {
            var sign = m.Groups["sign"].Value;
            var suffix = m.Groups["suffix"].Value;
            return $"{sign}__AMT__{suffix}";
        });
        s = DigitsRegex().Replace(s, m => new string('9', Math.Min(m.Length, 4)));
        s = s.Replace("__AMT__", "0,00");
        return s;
    }

    [GeneratedRegex(@"\b\d{3}\.\d{3}\.\d{3}-\d{2}\b")]
    private static partial Regex CpfRegex();

    [GeneratedRegex(@"\b\d{2}\.\d{3}\.\d{3}/\d{4}-\d{2}\b")]
    private static partial Regex CnpjRegex();

    [GeneratedRegex(@"\b\d{2}[/\-\.]\d{2}[/\-\.]\d{2,4}\b")]
    private static partial Regex FullDateRegex();

    [GeneratedRegex(@"\b\d{2}/\d{2}\b")]
    private static partial Regex ShortDateRegex();

    [GeneratedRegex(@"(?<sign>[+-]?)\s*\d{1,3}(?:\.\d{3})*,\d{2}(?<suffix>\s*(?:\([+-]\)|[DCdc])?)")]
    private static partial Regex MoneyRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"(Cliente|Titular|Nome|Correntista|Agência|Conta|CPF|CNPJ)(\s*[:\-]?\s*).+", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalPrefixRegex();
}
