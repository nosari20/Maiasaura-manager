using System.Text;

namespace MaiaManager.Core;

public readonly record struct Entry(string Name, bool IsDir);

/// <summary>The few file operations the card needs, so the ordering logic can be tested on a simulated FAT card.</summary>
public interface ICardFs
{
    /// <summary>True when listing returns the raw directory order, which is the order the player uses.</summary>
    bool ListsInDiskOrder { get; }
    long FreeSpace { get; }
    IReadOnlyList<Entry> List(string dir);
    bool FileExists(string path);
    bool DirExists(string path);
    void CreateDir(string path);
    void CreateEmptyFile(string path);
    void WriteText(string path, string text);
    string ReadText(string path);
    void Move(string from, string to, bool isDir);
    void Delete(string path, bool isDir);
    /// <summary>Copies a file from anywhere onto the card.</summary>
    void CopyIn(string source, string dest);
    /// <summary>Copies a file or a whole folder from the card to the PC.</summary>
    void CopyOut(string source, string dest, bool isDir);
    long SizeOf(string source);
}

/// <summary>
/// The real card. FAT has no links, but any USB drive can be opened, so links are never shown
/// or followed: they could lead to files outside the card.
/// </summary>
public sealed class RealCardFs(string root) : ICardFs
{
    private readonly string _root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar); // "D:" for a whole drive
    private readonly DriveInfo _drive = new(Path.GetPathRoot(Path.GetFullPath(root))!);

    public bool ListsInDiskOrder => _drive.DriveFormat.Contains("FAT", StringComparison.OrdinalIgnoreCase);
    public long FreeSpace => _drive.AvailableFreeSpace;

    /// <summary>Returns the path if it is on the card and reached without a link, and throws otherwise.</summary>
    private string Checked(string path)
    {
        var full = Path.GetFullPath(path);
        var top = _root + Path.DirectorySeparatorChar;
        if (full.Equals(_root, StringComparison.OrdinalIgnoreCase)) return full;
        if (!full.StartsWith(top, StringComparison.OrdinalIgnoreCase)) throw new IOException(Strings.Get("NotOnCard", path));
        // From the card down, so that Windows is never asked about something behind a link.
        var at = top;
        foreach (var part in full[top.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            // Windows drops a dot or space at the end of a path but not in its middle, so the check could look at another entry.
            if (part[^1] is '.' or ' ' || IsLink(new DirectoryInfo(at))) throw new IOException(Strings.Get("NotOnCard", path));
        }
        return full;
    }

    /// <summary>Any kind of redirection counts, even one whose target cannot be read. Attributes are -1 if nothing is there.</summary>
    private static bool IsLink(FileSystemInfo e) =>
        (int)e.Attributes != -1 && e.Attributes.HasFlag(FileAttributes.ReparsePoint);

    public IReadOnlyList<Entry> List(string dir) =>
        // AttributesToSkip = 0: hidden files matter too, because they occupy directory slots.
        new DirectoryInfo(Checked(dir))
            .EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 })
            .Where(e => !IsLink(e))
            .Select(e => new Entry(e.Name, e is DirectoryInfo)).ToList();

    public bool FileExists(string path) => File.Exists(Checked(path));
    public bool DirExists(string path) => Directory.Exists(Checked(path));
    public void CreateDir(string path) => Directory.CreateDirectory(Checked(path));
    public void CreateEmptyFile(string path) => File.Create(Checked(path)).Dispose();

    public void WriteText(string path, string text)
    {
        using var f = new FileStream(Checked(path), FileMode.Create);
        f.Write(Encoding.UTF8.GetBytes(text));
        f.Flush(flushToDisk: true);
    }

    public string ReadText(string path) => File.ReadAllText(Checked(path));

    public void Move(string from, string to, bool isDir)
    {
        if (isDir) Directory.Move(Checked(from), Checked(to));
        else File.Move(Checked(from), Checked(to));
    }

    public void Delete(string path, bool isDir)
    {
        path = Checked(path);
        if (!isDir)
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }
        DeleteTree(new DirectoryInfo(path));
    }

    /// <summary>Removes a link itself, never what it points to.</summary>
    private static void DeleteTree(DirectoryInfo dir)
    {
        foreach (var e in dir.GetFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }))
        {
            if (e is DirectoryInfo d && !IsLink(e))
            {
                DeleteTree(d);
                continue;
            }
            if (!IsLink(e)) e.Attributes = FileAttributes.Normal;
            e.Delete();
        }
        dir.Delete();
    }

    public void CopyIn(string source, string dest)
    {
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(Checked(dest), FileMode.CreateNew))
        {
            input.CopyTo(output, 1 << 20);
            output.Flush(flushToDisk: true);
        }
        if (new FileInfo(dest).Length != new FileInfo(source).Length)
            throw new IOException(Strings.Get("CopyIncomplete", Path.GetFileName(source)));
    }

    public void CopyOut(string source, string dest, bool isDir)
    {
        if (!isDir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(Checked(source), dest, overwrite: true);
            return;
        }
        Directory.CreateDirectory(dest);
        foreach (var e in List(source))
            CopyOut(Path.Combine(source, e.Name), Path.Combine(dest, e.Name), e.IsDir);
    }

    public long SizeOf(string source) => new FileInfo(source).Length;
}
