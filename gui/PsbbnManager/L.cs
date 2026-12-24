using System.Globalization;
using System.Windows.Markup;

namespace PsbbnManager;

/// <summary>Two-language texts: German when Windows runs in German, English otherwise.</summary>
public static class L
{
    public static bool German { get; set; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    public static string T(string de, string en) => German ? de : en;

    /// <summary>The language code the installer scripts expect, taken from the Windows language.</summary>
    public static string ScriptLanguage()
    {
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "ja" => "jpn",
            "fr" => "fre",
            "es" => "spa",
            "de" => "ger",
            "it" => "ita",
            "pt" => "por",
            "hu" => "hun",
            "ru" => "rus",
            _ => "eng",
        };
    }

    public static string Size(long bytes)
    {
        if (bytes >= 1L << 40) return $"{bytes / (double)(1L << 40):0.00} TB";
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.0} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0} MB";
        return $"{bytes / 1024.0:0} KB";
    }
}

/// <summary>XAML: Text="{l:T De=Spiele, En=Games}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public string De { get; set; } = "";
    public string En { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(De, En);
}
