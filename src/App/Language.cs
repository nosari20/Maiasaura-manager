using System.Globalization;
using MaiaManager.Core;
using Microsoft.UI.Xaml.Markup;

namespace MaiaManager;

/// <summary>{local:Str Key=SaveToCard} puts a translated text in XAML.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Str : MarkupExtension
{
    public string Key { get; set; } = "";
    protected override object ProvideValue() => Strings.Get(Key);
}

/// <summary>The chosen language, kept between runs. Empty means the language of Windows.</summary>
public static class Language
{
    private static readonly CultureInfo Windows = CultureInfo.CurrentUICulture;
    private static readonly string File = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaiaManager", "language.txt");

    public static string Saved { get; private set; } = "";

    public static void Load()
    {
        try { Saved = System.IO.File.ReadAllText(File).Trim() is var code && code is ("en" or "fr") ? code : ""; }
        catch (IOException) { /* first run */ }
        Apply();
    }

    public static void Save(string code)
    {
        Saved = code;
        Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, code);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only lasts for this run */ }
    }

    private static void Apply() => Strings.Culture = Saved.Length == 0 ? Windows : CultureInfo.GetCultureInfo(Saved);
}
