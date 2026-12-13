using MaiaManager.Core;
using Xunit;

namespace Tests;

/// <summary>In-memory FAT: directories are arrays of 32-byte slots, long names take several, and gaps get reused.</summary>
public sealed class FakeFat(bool tailFirst, int clusterSlots = 32) : ICardFs
{
    private sealed class Node
    {
        public string Name = "";
        public string? Data;                    // null for a directory
        public readonly List<Node?> Slots = []; // each child fills consecutive slots
        public IEnumerable<Node> Kids => Slots.OfType<Node>().Distinct();
    }

    private readonly Node _root = new();
    public Dictionary<string, string> Pc { get; } = new();
    public int FailAfterMoves = int.MaxValue;
    public bool FailCopy;

    public bool ListsInDiskOrder => true;
    public long FreeSpace { get; set; } = 1_000_000_000;

    private Node? Find(string path)
    {
        var n = _root;
        foreach (var part in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            n = n.Kids.FirstOrDefault(k => k.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (n is null) return null;
        }
        return n;
    }

    private Node Get(string path) => Find(path) ?? throw new FileNotFoundException(path);

    private static int SlotsFor(string name) =>
        name == name.ToUpperInvariant() && Path.GetFileNameWithoutExtension(name).Length <= 8 ? 1 : 1 + (name.Length + 12) / 13;

    private void Add(string path, Node node)
    {
        if (Find(path) is not null) throw new IOException("exists: " + path);
        var dir = Get(Path.GetDirectoryName(path)!);
        node.Name = Path.GetFileName(path);
        var need = SlotsFor(node.Name);
        var capacity = Math.Max(1, (dir.Slots.Count + clusterSlots - 1) / clusterSlots) * clusterSlots;
        var at = dir.Slots.Count;
        if (!tailFirst || at + need > capacity)
            for (var i = 0; i + need <= dir.Slots.Count; i++)
                if (dir.Slots.Skip(i).Take(need).All(s => s is null)) { at = i; break; }
        while (dir.Slots.Count < at + need) dir.Slots.Add(null);
        for (var i = 0; i < need; i++) dir.Slots[at + i] = node;
    }

    private void Remove(string path)
    {
        var dir = Get(Path.GetDirectoryName(path)!);
        var n = Get(path);
        for (var i = 0; i < dir.Slots.Count; i++) if (dir.Slots[i] == n) dir.Slots[i] = null;
    }

    public void Put(string path, string data)
    {
        var dir = Path.GetDirectoryName(path)!;
        if (Find(dir) is null) CreateDir(dir);
        Add(path, new Node { Data = data });
    }

    public IReadOnlyList<Entry> List(string dir) => Get(dir).Kids.Select(k => new Entry(k.Name, k.Data is null)).ToList();
    public bool FileExists(string path) => Find(path)?.Data is not null;
    public bool DirExists(string path) => Find(path) is { Data: null };
    public void CreateDir(string path) => Add(path, new Node());
    public void CreateEmptyFile(string path) => Put(path, "");
    public void WriteText(string path, string text) => Put(path, text);
    public string ReadText(string path) => Get(path).Data!;

    public void Move(string from, string to, bool isDir)
    {
        if (FailAfterMoves-- <= 0) throw new IOException("card pulled out");
        var n = Get(from);
        Assert.Equal(isDir, n.Data is null);
        Remove(from);
        Add(to, n);
    }

    public void Delete(string path, bool isDir)
    {
        Assert.Equal(isDir, Get(path).Data is null);
        Remove(path);
    }

    public void CopyIn(string source, string dest)
    {
        if (FailCopy) throw new IOException("copy failed");
        Put(dest, source.StartsWith("E:") ? Get(source).Data! : Pc[source]);
    }

    public void CopyOut(string source, string dest, bool isDir)
    {
        if (!isDir) { Pc[dest] = Get(source).Data!; return; }
        foreach (var e in List(source)) CopyOut(Path.Combine(source, e.Name), Path.Combine(dest, e.Name), e.IsDir);
    }

    public long SizeOf(string source) => 100;

    public string Dump(string dir = "E:\\") => string.Join(" ", List(dir).Select(e =>
        e.IsDir ? $"{e.Name}[{Dump(Path.Combine(dir, e.Name))}]" : $"{e.Name}={Get(Path.Combine(dir, e.Name)).Data}"));

    public IEnumerable<string> AllData() => Walk(_root).Where(d => d.Length > 0);
    private static IEnumerable<string> Walk(Node n) => n.Data is not null ? [n.Data] : n.Kids.SelectMany(Walk);
}
