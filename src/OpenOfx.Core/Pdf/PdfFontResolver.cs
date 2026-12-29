using System.Reflection;
using PdfSharp.Fonts;

namespace OpenOfx.Core.Pdf;

internal sealed class EmbeddedFontResolver : IFontResolver
{
    private static readonly object LockObj = new();
    private static bool _registered;

    private static readonly Lazy<byte[]> RegularFont = new(() => LoadResource("DejaVuSans.ttf"));
    private static readonly Lazy<byte[]> BoldFont = new(() => LoadResource("DejaVuSans-Bold.ttf"));

    public static void EnsureRegistered()
    {
        if (_registered) return;
        lock (LockObj)
        {
            if (_registered) return;
            GlobalFontSettings.FontResolver ??= new EmbeddedFontResolver();
            _registered = true;
        }
    }

    public byte[]? GetFont(string faceName) => faceName switch
    {
        "OpenOfxSans#Bold" => BoldFont.Value,
        _ => RegularFont.Value
    };

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        return new FontResolverInfo(isBold ? "OpenOfxSans#Bold" : "OpenOfxSans#Regular");
    }

    private static byte[] LoadResource(string fileName)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Recurso de fonte não encontrado: {fileName}");

        using var stream = asm.GetManifestResourceStream(resourceName)!;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
