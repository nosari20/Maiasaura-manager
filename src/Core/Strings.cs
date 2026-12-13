using System.Globalization;
using System.Resources;

namespace MaiaManager.Core;

/// <summary>Texts of the app. English is in Texts.resx; each other language has its own Texts.xx.resx.</summary>
public static class Strings
{
    private static readonly ResourceManager Texts = new("MaiaManager.Core.Texts", typeof(Strings).Assembly);

    public static CultureInfo Culture { get; set; } = CultureInfo.CurrentUICulture;

    public static string Get(string key, params object?[] args)
    {
        var text = Texts.GetString(key, Culture) ?? throw new ArgumentException($"No text named {key}.");
        return args.Length == 0 ? text : string.Format(Culture, text, args);
    }

    /// <summary>"1 song", "2 songs". French also uses the singular for zero.</summary>
    public static string Songs(int count) =>
        Get(count == 1 || (count == 0 && Culture.TwoLetterISOLanguageName == "fr") ? "SongsOne" : "SongsMany", count);
}
