using System.Text.Json;
using System.Text.RegularExpressions;

namespace MaiaManager.Core;

public sealed record SaveProgress(string Message, double Fraction);

/// <summary>
/// Reads and writes a MAIASAURA card. The player follows the order of entries in each FAT
/// directory, so saving a new order means taking the entries out and putting them back one by one.
/// Moves stay on the card, so no audio is rewritten. Everything in transit sits in a staging
/// folder with a journal, so an interrupted save can be finished next time.
/// </summary>
public sealed class Card(string root, ICardFs fs)
{
    public const string Staging = "~maia-tmp";
    private const string JournalName = "journal.json";

    private sealed record Item(string Staged, string Final, bool IsDir);

    private sealed record Placement(Song? Song, Folder? Folder, string FileName)
    {
        public string? Original => Song?.OriginalPath ?? Folder?.OriginalPath;
        public bool IsDir => Folder is not null;
    }

    private readonly string _staging = Path.Combine(root, Staging);

    public string Root => root;

    public static Card Open(string root) => new(root, new RealCardFs(root));

    // ---------- Load ----------

    public Folder Load() => LoadFolder(root, "", null);

    private Folder LoadFolder(string path, string name, Folder? parent)
    {
        var folder = new Folder(name, path, parent);
        foreach (var e in fs.List(path).Where(IsManaged))
        {
            var full = Path.Combine(path, e.Name);
            if (e.IsDir)
            {
                folder.Children.Add(LoadFolder(full, e.Name, folder));
                continue;
            }
            var song = new Song(e.Name[..^4], full, full, e.Name.EndsWith(".mp0", StringComparison.OrdinalIgnoreCase));
            if (song.Name == FileNames.Intro && folder.Intro is null) folder.Intro = song;
            else folder.Songs.Add(song);
        }
        return folder;
    }

    /// <summary>Songs and normal folders. System folders, dot-files and other file types are left alone.</summary>
    private static bool IsManaged(Entry e)
    {
        if (e.Name[0] is '.' or '~' or '$') return false;
        if (e.IsDir) return !e.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);
        return e.Name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            || e.Name.EndsWith(".mp0", StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Recover ----------

    /// <summary>Finishes a save that was cut short. Returns true if there was one.</summary>
    public bool Recover()
    {
        if (!fs.DirExists(_staging)) return false;
        var journal = Path.Combine(_staging, JournalName);
        if (fs.FileExists(journal))
        {
            var items = JsonSerializer.Deserialize<List<Item>>(fs.ReadText(journal)) ?? [];
            // Check everything before moving anything: the card may have been prepared by someone else.
            if (!items.All(IsSafe)) throw new InvalidDataException(Strings.Get("BadJournal", Staging));
            foreach (var i in items)
            {
                var staged = Path.Combine(_staging, i.Staged);
                if (!(i.IsDir ? fs.DirExists(staged) : fs.FileExists(staged))) continue;
                var final = Path.Combine(root, i.Final);
                var dir = Path.GetDirectoryName(final)!;
                EnsureDir(dir);
                var used = new HashSet<string>(fs.List(dir).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
                fs.Move(staged, Path.Combine(dir, FileNames.Unique(Path.GetFileName(final), used)), i.IsDir);
            }
        }
        // Without a journal nothing had been moved yet: the folder only holds unfinished copies.
        fs.Delete(_staging, true);
        RemoveFillers(root);
        return true;
    }

    /// <summary>True if a journal entry is one that <see cref="Save"/> could have written, and stays on the card.</summary>
    private static bool IsSafe(Item? i)
    {
        if (i?.Staged is null || i.Final is null || !Regex.IsMatch(i.Staged, @"\A[mn][0-9]{5,9}\z")) return false;
        // Save never writes a name ending in a dot or space. Windows drops them, so ".. " could still mean "..".
        if (i.Final.Split('\\', '/').Any(part => part.Length == 0 || part[^1] is '.' or ' ' || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return false;
        return i.IsDir || i.Final.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                       || i.Final.EndsWith(".mp0", StringComparison.OrdinalIgnoreCase);
    }

    private void EnsureDir(string dir)
    {
        if (fs.DirExists(dir)) return;
        EnsureDir(Path.GetDirectoryName(dir)!);
        fs.CreateDir(dir);
    }

    private void RemoveFillers(string dir)
    {
        foreach (var e in fs.List(dir))
        {
            if (e.IsDir && IsManaged(e)) RemoveFillers(Path.Combine(dir, e.Name));
            else if (!e.IsDir && IsFiller(e.Name)) fs.Delete(Path.Combine(dir, e.Name), false);
        }
    }

    // ---------- Save ----------

    /// <param name="wanted">The edited tree returned by <see cref="Load"/>.</param>
    /// <param name="removedTo">PC folder that receives a copy of everything deleted from the card.</param>
    /// <param name="progress">Optional progress reports.</param>
    /// <returns>True when the card was read back and is in exactly the requested order.</returns>
    public bool Save(Folder wanted, string removedTo, IProgress<SaveProgress>? progress = null)
    {
        if (fs.DirExists(_staging))
            throw new InvalidOperationException(Strings.Get("SaveInterrupted"));

        var plan = new Dictionary<Folder, List<Placement>>();
        Plan(wanted, plan);
        var dirty = plan.Where(p => IsDirty(p.Key, p.Value)).Select(p => p.Key).ToHashSet();

        var kept = plan.Values.SelectMany(v => v).Select(p => p.Original).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = new List<(string Path, bool IsDir)>();
        FindRemoved(Load(), kept, removed);

        var copies = plan.Values.SelectMany(v => v).Where(p => p.Song is { IsNew: true }).ToList();
        var needed = copies.Sum(c => fs.SizeOf(c.Song!.SourcePath)) + 2_000_000;
        if (copies.Count > 0 && needed > fs.FreeSpace)
            throw new IOException(Strings.Get("NoSpace", needed / 1_000_000, fs.FreeSpace / 1_000_000));

        // 1. Copy new audio. If this fails, the card's own files have not been touched.
        var staged = new Dictionary<Placement, string>(ReferenceEqualityComparer.Instance);
        var items = new List<Item>();
        fs.CreateDir(_staging);
        try
        {
            for (var i = 0; i < copies.Count; i++)
            {
                progress?.Report(new(Strings.Get("Copying", copies[i].Song!.Name), 0.8 * i / copies.Count));
                staged[copies[i]] = $"n{i:00000}";
                fs.CopyIn(copies[i].Song!.SourcePath, Path.Combine(_staging, staged[copies[i]]));
            }
            AddToJournal(wanted, "");
            fs.WriteText(Path.Combine(_staging, JournalName), JsonSerializer.Serialize(items));
        }
        catch
        {
            try { fs.Delete(_staging, true); } catch { /* card unplugged: Recover() clears it next time */ }
            throw;
        }

        // 2. Take out everything that changes place, deepest first so the original paths stay valid.
        progress?.Report(new(Strings.Get("ArrangingSongs"), 0.85));
        foreach (var (p, name) in staged.Where(s => s.Key.Original is not null)
                     .OrderByDescending(s => s.Key.Original!.Count(c => c == Path.DirectorySeparatorChar)).ToList())
            fs.Move(p.Original!, Path.Combine(_staging, name), p.IsDir);

        // 3. Delete what was removed, after copying it to the PC.
        foreach (var (path, isDir) in removed)
        {
            progress?.Report(new(Strings.Get("Removing", Path.GetFileName(path)), 0.88));
            var now = CurrentPath(path, staged);
            fs.CopyOut(now, Path.Combine(removedTo, Path.GetRelativePath(root, path)), isDir);
            fs.Delete(now, isDir);
        }

        // 4. Put everything back in order.
        var done = 0;
        PutBack(wanted, root);
        fs.Delete(_staging, true);

        progress?.Report(new(Strings.Get("CheckingOrder"), 0.98));
        return fs.ListsInDiskOrder && Matches(wanted, root);

        void AddToJournal(Folder f, string finalDir)
        {
            foreach (var p in plan[f])
            {
                var final = Path.Combine(finalDir, p.FileName);
                if (dirty.Contains(f) && p.Original is not null) staged[p] = $"m{items.Count:00000}";
                if (staged.TryGetValue(p, out var s)) items.Add(new(s, final, p.IsDir));
                if (p.Folder is not null) AddToJournal(p.Folder, final);
            }
        }

        void PutBack(Folder f, string dir)
        {
            var fillers = new List<string>();
            foreach (var p in plan[f])
            {
                var target = Path.Combine(dir, p.FileName);
                if (staged.TryGetValue(p, out var s))
                {
                    progress?.Report(new(Strings.Get("Arranging", p.FileName), 0.9 + 0.08 * done++ / staged.Count));
                    MoveInLast(Path.Combine(_staging, s), target, p.IsDir, fillers);
                }
                else if (p.Folder is { OriginalPath: null })
                {
                    var made = Path.Combine(_staging, "newdir");
                    fs.CreateDir(made);
                    MoveInLast(made, target, true, fillers);
                }
            }
            foreach (var x in fillers) fs.Delete(x, false);
            foreach (var p in plan[f].Where(p => p.IsDir)) PutBack(p.Folder!, Path.Combine(dir, p.FileName));
        }

        bool Matches(Folder f, string dir) =>
            Managed(dir).SequenceEqual(plan[f].Select(p => p.FileName))
            && plan[f].Where(p => p.IsDir).All(p => Matches(p.Folder!, Path.Combine(dir, p.FileName)));
    }

    /// <summary>
    /// FAT may put an entry in a gap left by a deleted one, ahead of files that must come first.
    /// If that happens, plug the gap with empty temporary files and try again.
    /// </summary>
    private void MoveInLast(string from, string to, bool isDir, List<string> fillers)
    {
        fs.Move(from, to, isDir);
        if (!fs.ListsInDiskOrder) return;
        var dir = Path.GetDirectoryName(to)!;
        var name = Path.GetFileName(to);
        for (var attempt = 0; attempt < 4000; attempt++)
        {
            var last = fs.List(dir).Last(e => !IsFiller(e.Name)).Name;
            if (last.Equals(name, StringComparison.OrdinalIgnoreCase)) return;
            fs.Move(to, from, isDir);
            var filler = Path.Combine(dir, $"~F{fillers.Count:00000}.TMP");
            fs.CreateEmptyFile(filler);
            fillers.Add(filler);
            fs.Move(from, to, isDir);
        }
        // Give up here: the final check reports that the order is not as requested.
    }

    private static bool IsFiller(string name) =>
        name.Length == 11 && name.StartsWith("~F", StringComparison.Ordinal) && name.EndsWith(".TMP", StringComparison.Ordinal);

    private static void Plan(Folder f, Dictionary<Folder, List<Placement>> plan)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Placement>();
        if (f.Intro is { } intro)
            list.Add(new(intro, null, FileNames.Unique(FileNames.Intro + (intro.Hidden ? ".mp0" : ".mp3"), used)));
        foreach (var s in f.Songs) list.Add(new(s, null, FileNames.Unique(s.FileName, used)));
        foreach (var c in f.Children) list.Add(new(null, c, FileNames.Unique(FileNames.Clean(c.Name), used)));
        plan[f] = list;
        foreach (var c in f.Children) Plan(c, plan);
    }

    /// <summary>A folder needs rebuilding unless its remaining entries already have the right names and order.</summary>
    private bool IsDirty(Folder f, List<Placement> wanted)
    {
        if (f.OriginalPath is null) return wanted.Count > 0;
        foreach (var p in wanted)
            if (p.Original is not { } o
                || !string.Equals(Path.GetDirectoryName(o), f.OriginalPath, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(o) != p.FileName)
                return true;
        var names = wanted.Select(p => p.FileName).ToList();
        return !Managed(f.OriginalPath).Where(names.Contains).SequenceEqual(names);
    }

    /// <summary>Songs first, then folders: the order between the two does not affect playback.</summary>
    private IEnumerable<string> Managed(string dir)
    {
        var all = fs.List(dir).Where(IsManaged).ToList();
        return all.Where(e => !e.IsDir).Concat(all.Where(e => e.IsDir)).Select(e => e.Name);
    }

    private static void FindRemoved(Folder onCard, HashSet<string> kept, List<(string, bool)> removed)
    {
        foreach (var s in onCard.AllSongs.Where(s => !kept.Contains(s.OriginalPath!)))
            removed.Add((s.OriginalPath!, false));
        foreach (var c in onCard.Children)
        {
            if (kept.Contains(c.OriginalPath!)) FindRemoved(c, kept, removed);
            else removed.Add((c.OriginalPath!, true));
        }
    }

    /// <summary>A removed item inside a folder that is itself being moved has travelled with that folder.</summary>
    private string CurrentPath(string original, Dictionary<Placement, string> staged)
    {
        for (var dir = Path.GetDirectoryName(original); dir is not null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
            foreach (var (p, name) in staged)
                if (p.IsDir && string.Equals(p.Original, dir, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(_staging, name, Path.GetRelativePath(dir, original));
        return original;
    }

    /// <summary>Copies all songs and folders of the card to a PC folder.</summary>
    public void Backup(string dest, IProgress<SaveProgress>? progress = null)
    {
        var entries = fs.List(root).Where(IsManaged).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            progress?.Report(new(Strings.Get("BackingUp", entries[i].Name), (double)i / entries.Count));
            fs.CopyOut(Path.Combine(root, entries[i].Name), Path.Combine(dest, entries[i].Name), entries[i].IsDir);
        }
    }
}
