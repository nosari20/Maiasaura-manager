using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MaiaManager.Core;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One audio file. The player plays .mp3 and ignores .mp0, which is how a song is hidden.</summary>
public sealed class Song : Observable
{
    private string _name;
    private bool _hidden, _playing;

    /// <param name="name">File name without extension.</param>
    /// <param name="sourcePath">Where the audio currently is (on the card or on the PC).</param>
    /// <param name="originalPath">Its path on the card when loaded, or null if it is not on the card yet.</param>
    /// <param name="hidden">True when the player should skip it.</param>
    public Song(string name, string sourcePath, string? originalPath = null, bool hidden = false)
    {
        _name = name;
        SourcePath = sourcePath;
        OriginalPath = originalPath;
        _hidden = hidden;
    }

    public string SourcePath { get; }
    public string? OriginalPath { get; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public bool Hidden
    {
        get => _hidden;
        set { Set(ref _hidden, value); Raise(nameof(Enabled)); }
    }

    public bool Enabled { get => !Hidden; set => Hidden = !value; }

    public bool IsNew => OriginalPath is null;

    /// <summary>True while the app is playing it on the PC.</summary>
    public bool Playing { get => _playing; set => Set(ref _playing, value); }

    public string FileName => FileNames.Clean(Name) + (Hidden ? ".mp0" : ".mp3");

    /// <summary>Screen readers announce list items with this.</summary>
    public override string ToString() => Name;

    public Song Copy() => new(Name, SourcePath, null, Hidden);
}

public sealed class Folder : Observable
{
    private string _name;
    private Song? _intro;

    public Folder(string name, string? originalPath = null, Folder? parent = null)
    {
        _name = name;
        OriginalPath = originalPath;
        Parent = parent;
        Songs.CollectionChanged += (_, _) => Raise(nameof(Summary));
    }

    public string? OriginalPath { get; }
    public Folder? Parent { get; }
    public ObservableCollection<Song> Songs { get; } = [];
    public List<Folder> Children { get; } = [];

    public string Name { get => _name; set { Set(ref _name, value); Raise(nameof(Title)); } }

    /// <summary>Spoken clip, always written as the first track of the folder.</summary>
    public Song? Intro { get => _intro; set { Set(ref _intro, value); Raise(nameof(Summary)); } }

    public bool IsRoot => Parent is null;
    public string Title => IsRoot ? Strings.Get("CardOutsideFolders") : Name;
    public int Depth => Parent is null || Parent.IsRoot ? 0 : Parent.Depth + 1;

    public string Summary =>
        Intro is null ? Strings.Songs(Songs.Count) : Strings.Get("WithIntro", Strings.Songs(Songs.Count));

    /// <summary>Screen readers announce list items with this.</summary>
    public override string ToString() => $"{Title}, {Summary}";

    public IEnumerable<Song> AllSongs => Intro is null ? Songs : Songs.Prepend(Intro);

    /// <summary>This folder and everything below it, in card order.</summary>
    public IEnumerable<Folder> Flatten() => Children.SelectMany(c => c.Flatten()).Prepend(this);
}

public static class FileNames
{
    /// <summary>Not translated, so that a card made in one language is understood in another.</summary>
    public const string Intro = "000 - Voice intro";

    private static readonly char[] Illegal = Path.GetInvalidFileNameChars();

    public static string Clean(string name)
    {
        var s = new string(name.Select(c => Illegal.Contains(c) ? '-' : c).ToArray());
        // Names starting with these characters are treated as system files.
        s = s.TrimStart(' ', '.', '~', '$').TrimEnd(' ', '.');
        if (s.Length > 200) s = s[..200].TrimEnd(' ', '.');
        return s.Length == 0 ? Strings.Get("Untitled") : s;
    }

    /// <summary>Reserves a name in <paramref name="used"/>, adding " (2)" and so on when it is taken.</summary>
    public static string Unique(string fileName, HashSet<string> used)
    {
        var ext = Path.GetExtension(fileName) is ".mp3" or ".mp0" ? fileName[^4..] : "";
        var stem = fileName[..^ext.Length];
        var candidate = fileName;
        for (var i = 2; !used.Add(candidate); i++) candidate = $"{stem} ({i}){ext}";
        return candidate;
    }

    /// <summary>"0.Ma Playlist" or "01 - Calm" becomes the part worth speaking aloud.</summary>
    public static string Spoken(string name)
    {
        var rest = name.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (rest.Length == name.Length || rest.Length == 0) return name;
        var spoken = rest.TrimStart(' ', '.', '-', '_');
        return spoken.Length == 0 || spoken.Length == rest.Length ? name : spoken;
    }
}
