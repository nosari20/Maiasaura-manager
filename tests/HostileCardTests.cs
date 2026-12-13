using System.Diagnostics;
using System.Text.Json;
using MaiaManager.Core;
using Xunit;

namespace Tests;

/// <summary>A card prepared by someone else must not reach files outside of it. These use real folders.</summary>
[Collection("texts")]
public sealed class HostileCardTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("maia-test-").FullName;
    private readonly List<string> _links = [];
    private string CardDir => Path.Combine(_temp, "card");
    private string Outside => Path.Combine(_temp, "outside");
    private string StagingDir => Path.Combine(CardDir, Card.Staging);

    public HostileCardTests()
    {
        Directory.CreateDirectory(CardDir);
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "mine.mp3"), "mine");
    }

    public void Dispose()
    {
        foreach (var link in _links.Where(Directory.Exists)) Directory.Delete(link);
        Directory.Delete(_temp, true);
    }

    private void Journal(params (string Staged, string Final, bool IsDir)[] items)
    {
        Directory.CreateDirectory(StagingDir);
        File.WriteAllText(Path.Combine(StagingDir, "journal.json"),
            JsonSerializer.Serialize(items.Select(i => new { i.Staged, i.Final, i.IsDir })));
    }

    private void Link(string name)
    {
        var made = Path.Combine(_temp, "link");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{made}\" \"{Outside}\"")
            { CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
        var link = @"\\?\" + Path.Combine(CardDir, name); // this prefix keeps a dot or space at the end of the name
        Directory.Move(@"\\?\" + made, link);
        _links.Add(link);
    }

    private string[] OutsideFiles() => Directory.GetFileSystemEntries(Outside).Select(f => Path.GetFileName(f)).ToArray();

    [Theory]
    [InlineData(@"..\outside\evil.mp3")]
    [InlineData(@"Songs\..\..\outside\evil.mp3")]
    [InlineData("../outside/evil.mp3")]
    [InlineData("ABSOLUTE")]
    [InlineData("evil.exe")]
    [InlineData("a.txt:evil.mp3")]
    [InlineData("")]
    public void Journal_cannot_write_elsewhere_and_nothing_is_moved(string final)
    {
        if (final == "ABSOLUTE") final = Path.Combine(Outside, "evil.mp3");
        Journal(("m00000", "good.mp3", false), ("m00001", final, false));
        File.WriteAllText(Path.Combine(StagingDir, "m00000"), "good");
        File.WriteAllText(Path.Combine(StagingDir, "m00001"), "evil");

        Assert.Throws<InvalidDataException>(() => Card.Open(CardDir).Recover());

        Assert.Equal(["mine.mp3"], OutsideFiles());
        Assert.Equal("good", File.ReadAllText(Path.Combine(StagingDir, "m00000")));
        Assert.Equal("evil", File.ReadAllText(Path.Combine(StagingDir, "m00001")));
    }

    [Fact]
    public void Journal_cannot_take_files_from_elsewhere()
    {
        Journal((@"..\..\outside\mine.mp3", "taken.mp3", false));
        Assert.Throws<InvalidDataException>(() => Card.Open(CardDir).Recover());
        Assert.Equal(["mine.mp3"], OutsideFiles());
    }

    [Fact]
    public void Valid_journal_is_still_finished()
    {
        Journal(("m00000", @"Songs\one.mp3", false), ("n00000", "two.MP0", false));
        File.WriteAllText(Path.Combine(StagingDir, "m00000"), "one");
        File.WriteAllText(Path.Combine(StagingDir, "n00000"), "two");
        Assert.True(Card.Open(CardDir).Recover());
        Assert.Equal("one", File.ReadAllText(Path.Combine(CardDir, "Songs", "one.mp3")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(CardDir, "two.MP0")));
        Assert.False(Directory.Exists(StagingDir));
    }

    [Fact]
    public void Links_are_not_shown_or_followed()
    {
        Link("Linked");
        Assert.Empty(Card.Open(CardDir).Load().Children);
        var fs = new RealCardFs(CardDir);
        Assert.Throws<IOException>(() => fs.FileExists(Path.Combine(CardDir, "Linked", "mine.mp3")));
        Assert.Throws<IOException>(() => fs.DirExists(Path.Combine(CardDir, "Linked", "deeper")));

        Journal(("m00000", @"Linked\evil.mp3", false));
        File.WriteAllText(Path.Combine(StagingDir, "m00000"), "evil");
        Assert.ThrowsAny<IOException>(() => Card.Open(CardDir).Recover());
        Assert.Equal(["mine.mp3"], OutsideFiles());
    }

    [Fact]
    public void Staging_folder_cannot_be_a_link()
    {
        Link(Card.Staging);
        Assert.ThrowsAny<IOException>(() => Card.Open(CardDir).Recover());
        Assert.Equal(["mine.mp3"], OutsideFiles());
    }

    [Fact]
    public void Deleting_a_folder_leaves_the_target_of_a_link_alone()
    {
        var mine = Path.Combine(Outside, "mine.mp3");
        File.SetAttributes(mine, FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(CardDir, "Songs"));
        Link(@"Songs\Linked");
        new RealCardFs(CardDir).Delete(Path.Combine(CardDir, "Songs"), true);
        Assert.True(File.GetAttributes(mine).HasFlag(FileAttributes.ReadOnly));
        Assert.False(Directory.Exists(Path.Combine(CardDir, "Songs")));
        File.SetAttributes(mine, FileAttributes.Normal);
    }

    [Fact]
    public void Works_when_the_card_is_a_whole_drive()
    {
        var drive = new RealCardFs(Path.GetPathRoot(_temp)!);
        Assert.Contains(new Entry("mine.mp3", false), drive.List(Outside));
        Assert.Equal("mine", drive.ReadText(Path.Combine(Outside, "mine.mp3")));
    }

    [Fact]
    public void Normal_save_works_on_real_files()
    {
        Directory.CreateDirectory(Path.Combine(CardDir, "Songs"));
        foreach (var n in new[] { "a", "b" }) File.WriteAllText(Path.Combine(CardDir, "Songs", n + ".mp3"), n);
        var card = Card.Open(CardDir);
        var root = card.Load();
        var songs = root.Children[0].Songs;
        songs[0].Name = "renamed";
        songs.RemoveAt(1);
        root.Children.Add(new Folder("New", null, root));
        root.Children[1].Songs.Add(songs[0].Copy());
        card.Save(root, Path.Combine(_temp, "removed"));
        Assert.Equal("a", File.ReadAllText(Path.Combine(CardDir, "Songs", "renamed.mp3")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(CardDir, "New", "renamed.mp3")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(_temp, "removed", "Songs", "b.mp3")));
        Assert.Equal(2, Directory.GetFileSystemEntries(CardDir).Length);
    }

    [Theory, InlineData("Linked "), InlineData("Linked.")]
    public void Link_cannot_hide_behind_a_name_windows_shortens(string name)
    {
        Link(name);
        Directory.CreateDirectory(Path.Combine(Outside, "sub"));
        Assert.ThrowsAny<IOException>(() => new RealCardFs(CardDir).WriteText(Path.Combine(CardDir, name, "sub", "evil.mp3"), "evil"));

        Journal(("m00000", $@"{name}\sub\evil.mp3", false));
        File.WriteAllText(Path.Combine(StagingDir, "m00000"), "evil");
        Assert.Throws<InvalidDataException>(() => Card.Open(CardDir).Recover());
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(Outside, "sub")));
    }
}
