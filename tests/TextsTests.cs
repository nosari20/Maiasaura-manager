using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MaiaManager.Core;
using Xunit;

namespace Tests;

[Collection("texts")]
public partial class TextsTests
{
    /// <summary>The other tests expect English, whatever the language of the PC.</summary>
    [ModuleInitializer]
    internal static void UseEnglish() => Strings.Culture = CultureInfo.GetCultureInfo("en");

    private static string Source([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "src");

    private static Dictionary<string, string> Read(string file) =>
        XDocument.Load(file).Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);

    public static TheoryData<string> Translations() =>
        new(Directory.GetFiles(Path.Combine(Source(), "Core"), "Texts.*.resx").Select(f => Path.GetFileName(f)));

    [Theory, MemberData(nameof(Translations))]
    public void Translation_is_complete_and_keeps_the_placeholders(string file)
    {
        var english = Read(Path.Combine(Source(), "Core", "Texts.resx"));
        var other = Read(Path.Combine(Source(), "Core", file));
        Assert.Equal(english.Keys.Order(), other.Keys.Order());
        foreach (var (key, text) in english)
            Assert.True(Holes(text).SetEquals(Holes(other[key])), $"{file}: {key} has different placeholders");
    }

    private static HashSet<string> Holes(string text) => Hole().Matches(text).Select(m => m.Value).ToHashSet();

    [Fact]
    public void Every_text_used_exists_and_every_text_is_used()
    {
        var english = Read(Path.Combine(Source(), "Core", "Texts.resx")).Keys.ToHashSet();
        var code = Directory.GetFiles(Source(), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Select(File.ReadAllText).ToList();
        var used = code.SelectMany(c => Use().Matches(c)).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Empty(used.Except(english));
        var unused = english.Where(k => !used.Contains(k) && !code.Any(c => c.Contains($"\"{k}\""))).ToList();
        Assert.Empty(unused);
    }

    [Fact]
    public void French_is_served_with_its_own_plural()
    {
        var before = Strings.Culture;
        try
        {
            Strings.Culture = CultureInfo.GetCultureInfo("fr-CA");
            Assert.Equal("0 titre", Strings.Songs(0));
            Assert.Equal("2 titres", Strings.Songs(2));
            Assert.Equal("Enregistrer sur la carte", Strings.Get("SaveToCard"));
            Strings.Culture = CultureInfo.GetCultureInfo("de");
            Assert.Equal("Save to card", Strings.Get("SaveToCard"));
        }
        finally { Strings.Culture = before; }
    }

    [GeneratedRegex(@"\{\d+(:[^}]+)?\}")]
    private static partial Regex Hole();

    [GeneratedRegex(@"(?:Strings\.Get\(""|local:Str Key=)(\w+)")]
    private static partial Regex Use();
}
