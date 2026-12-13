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

public sealed class RealCardFs(string root) : ICardFs
{
    private readonly DriveInfo _drive = new(Path.GetPathRoot(Path.GetFullPath(root))!);

    public bool ListsInDiskOrder => _drive.DriveFormat.Contains("FAT", StringComparison.OrdinalIgnoreCase);
    public long FreeSpace => _drive.AvailableFreeSpace;

    public IReadOnlyList<Entry> List(string dir) =>
        // AttributesToSkip = 0: hidden files matter too, because they occupy directory slots.
        new DirectoryInfo(dir)
            .EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 })
            .Select(e => new Entry(e.Name, e is DirectoryInfo)).ToList();

    public bool FileExists(string path) => File.Exists(path);
    public bool DirExists(string path) => Directory.Exists(path);
    public void CreateDir(string path) => Directory.CreateDirectory(path);
    public void CreateEmptyFile(string path) => File.Create(path).Dispose();

    public void WriteText(string path, string text)
    {
        using var f = new FileStream(path, FileMode.Create);
        f.Write(Encoding.UTF8.GetBytes(text));
        f.Flush(flushToDisk: true);
    }

    public string ReadText(string path) => File.ReadAllText(path);

    public void Move(string from, string to, bool isDir)
    {
        if (isDir) Directory.Move(from, to);
        else File.Move(from, to);
    }

    public void Delete(string path, bool isDir)
    {
        if (!isDir)
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }

    public void CopyIn(string source, string dest)
    {
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(dest, FileMode.CreateNew))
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
            File.Copy(source, dest, overwrite: true);
            return;
        }
        Directory.CreateDirectory(dest);
        foreach (var e in List(source))
            CopyOut(Path.Combine(source, e.Name), Path.Combine(dest, e.Name), e.IsDir);
    }

    public long SizeOf(string source) => new FileInfo(source).Length;
}
