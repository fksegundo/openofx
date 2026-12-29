using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenOfx.Core.Validation;

public static partial class BrazilianNumberParser
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly Dictionary<string, int> PtMonths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAN"] = 1, ["JANEIRO"] = 1,
        ["FEV"] = 2, ["FEVEREIRO"] = 2,
        ["MAR"] = 3, ["MARCO"] = 3, ["MARÇO"] = 3,
        ["ABR"] = 4, ["ABRIL"] = 4,
        ["MAI"] = 5, ["MAIO"] = 5,
        ["JUN"] = 6, ["JUNHO"] = 6,
        ["JUL"] = 7, ["JULHO"] = 7,
        ["AGO"] = 8, ["AGOSTO"] = 8,
        ["SET"] = 9, ["SETEMBRO"] = 9,
        ["OUT"] = 10, ["OUTUBRO"] = 10,
        ["NOV"] = 11, ["NOVEMBRO"] = 11,
        ["DEZ"] = 12, ["DEZEMBRO"] = 12
    };

    public static bool TryParseAmount(string? raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = raw.Trim().Replace('\u2212', '-').Replace('\u2013', '-');
        var negative = false;
        var positive = false;

        if (s.EndsWith("(-)", StringComparison.Ordinal))
        {
            negative = true;
            s = s[..^3].Trim();
        }
        else if (s.EndsWith("(+)", StringComparison.Ordinal))
        {
            positive = true;
            s = s[..^3].Trim();
        }
        else if (s.EndsWith('D') || s.EndsWith('d'))
        {
            negative = true;
            s = s[..^1].Trim();
        }
        else if (s.EndsWith('C') || s.EndsWith('c'))
        {
            positive = true;
            s = s[..^1].Trim();
        }

        if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..].Trim();
        }
        else if (s.StartsWith('+'))
        {
            positive = true;
            s = s[1..].Trim();
        }

        s = s.Replace("R$", "", StringComparison.OrdinalIgnoreCase).Trim();

        if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..].Trim();
        }
        else if (s.StartsWith('+'))
        {
            positive = true;
            s = s[1..].Trim();
        }
        else if (s.EndsWith('-'))
        {
            negative = true;
            s = s[..^1].Trim();
        }

        s = s.Replace(" ", "");
        if (s.Length == 0)
            return false;

        var lastComma = s.LastIndexOf(',');
        var lastDot = s.LastIndexOf('.');

        string normalized;
        if (lastComma > lastDot)
            normalized = s.Replace(".", "").Replace(',', '.');
        else if (lastDot > lastComma && lastComma >= 0)
            normalized = s.Replace(",", "");
        else if (lastDot >= 0 && s.Length - lastDot - 1 == 3)
            normalized = s.Replace(".", "");
        else
            normalized = s;

        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            return false;

        if (negative && parsed > 0) parsed = -parsed;
        else if (positive && parsed < 0) parsed = -parsed;

        value = parsed;
        return true;
    }

    public static bool TryParseDate(string? raw, out DateOnly date, int? fallbackYear = null)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = raw.Trim().Replace('\u2212', '-').Replace('\u2013', '-');
        // Strip trailing time like "28/12/2026 23:40" or "28/12/2026 23:40:00"
        var spaceIdx = s.IndexOf(' ');
        if (spaceIdx > 0 && s[..spaceIdx].Contains('/'))
            s = s[..spaceIdx];

        string[] fullFormats = ["dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yy"];
        if (DateOnly.TryParseExact(s, fullFormats, PtBr, DateTimeStyles.None, out date))
            return true;

        // PT-BR month name: "10 NOV 2026" or "11 NOV"
        var monthMatch = PtMonthDateRegex().Match(raw.Trim());
        if (monthMatch.Success &&
            int.TryParse(monthMatch.Groups["day"].Value, out var d) &&
            PtMonths.TryGetValue(monthMatch.Groups["mon"].Value, out var m))
        {
            var y = monthMatch.Groups["year"].Success && int.TryParse(monthMatch.Groups["year"].Value, out var parsedY)
                ? parsedY
                : (fallbackYear ?? DateTime.Now.Year);
            try
            {
                date = new DateOnly(y, m, d);
                return true;
            }
            catch { return false; }
        }

        if (fallbackYear.HasValue)
        {
            var shortMatch = ShortDateRegex().Match(s);
            if (shortMatch.Success &&
                int.TryParse(shortMatch.Groups[1].Value, out var day) &&
                int.TryParse(shortMatch.Groups[2].Value, out var month))
            {
                try
                {
                    date = new DateOnly(fallbackYear.Value, month, day);
                    return true;
                }
                catch { return false; }
            }
        }

        return false;
    }

    public static string RemoveDiacritics(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"^(\d{1,2})[/\-\.](\d{1,2})$")]
    private static partial Regex ShortDateRegex();

    [GeneratedRegex(@"^(?<day>\d{1,2})\s+(?:de\s+)?(?<mon>[A-Za-zÇç]{3,9})(?:\s+(?:de\s+)?(?<year>\d{4}))?$", RegexOptions.IgnoreCase)]
    private static partial Regex PtMonthDateRegex();
}
