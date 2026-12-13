using System.Text.RegularExpressions;
using MaiaManager.Core;
using Xunit;

namespace Tests;

/// <summary>Each test runs with both ways a FAT driver may pick a slot: first gap, or end of directory first.</summary>
[CollectionDefinition("texts", DisableParallelization = true)]
public class TextsCollection;

[Collection("texts")]
public class CardTests
{
    private const string R = "E:\\";
    private const string Gone = "C:\\removed";

    private static (FakeFat, Card) Make(bool tail, params string[] files)
    {
        var fat = new FakeFat(tail);
        foreach (var f in files) fat.Put(R + f, Path.GetFileNameWithoutExtension(f));
        return (fat, new Card(R, fat));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Loads_in_disk_order_and_skips_system_files(bool tail)
    {
        var (_, card) = Make(tail, "Zoo\\b.mp3", "Zoo\\a.mp0", "Zoo\\._b.mp3", "Zoo\\note.txt", ".Trashes\\x.mp3", "Abc\\c.mp3");
        var root = card.Load();
        Assert.Equal(["Zoo", "Abc"], root.Children.Select(c => c.Name));
        Assert.Equal(["b", "a"], root.Children[0].Songs.Select(s => s.Name));
        Assert.True(root.Children[0].Songs[1].Hidden);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Reorders_songs_and_folders(bool tail)
    {
        var (fat, card) = Make(tail, "A\\1.mp3", "A\\2.mp3", "A\\3.mp3", "B\\4.mp3");
        var root = card.Load();
        root.Children.Reverse();
        root.Children[1].Songs.Move(2, 0);
        Assert.True(card.Save(root, Gone));
        Assert.Equal("B[4.mp3=4] A[3.mp3=3 1.mp3=1 2.mp3=2]", fat.Dump());
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Adds_intro_first_and_new_folder_with_copied_song(bool tail)
    {
        var (fat, card) = Make(tail, "A\\1.mp3", "A\\2.mp3");
        fat.Pc["C:\\intro.mp3"] = "voice";
        fat.Pc["C:\\new.mp3"] = "new";
        var root = card.Load();
        var a = root.Children[0];
        a.Intro = new Song("anything", "C:\\intro.mp3");
        var list = new Folder("Ma Playlist", null, root);
        root.Children.Insert(0, list);
        list.Songs.Add(new Song("new", "C:\\new.mp3"));
        list.Songs.Add(a.Songs[1].Copy());
        Assert.True(card.Save(root, Gone));
        Assert.Equal("Ma Playlist[new.mp3=new 2.mp3=2] A[000 - Voice intro.mp3=voice 1.mp3=1 2.mp3=2]", fat.Dump());
        Assert.NotNull(card.Load().Children[1].Intro);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Removed_items_are_kept_on_the_pc(bool tail)
    {
        var (fat, card) = Make(tail, "A\\1.mp3", "A\\Sub\\2.mp3", "B\\3.mp3", "B\\4.mp3", "C\\5.mp3");
        var root = card.Load();
        var (a, b) = (root.Children[0], root.Children[1]);
        a.Children.Clear();            // delete A\Sub
        a.Songs.Add(b.Songs[0]);       // move 3 to A, then delete B
        root.Children.Remove(b);
        root.Children.Reverse();       // forces A itself to move
        Assert.True(card.Save(root, Gone));
        Assert.Equal("C[5.mp3=5] A[1.mp3=1 3.mp3=3]", fat.Dump());
        Assert.Equal("2", fat.Pc[Gone + "\\A\\Sub\\2.mp3"]);
        Assert.Equal("4", fat.Pc[Gone + "\\B\\4.mp3"]);
        Assert.False(fat.Pc.ContainsKey(Gone + "\\B\\3.mp3"));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Hide_rename_and_duplicate_names(bool tail)
    {
        var (fat, card) = Make(tail, "A\\1.mp3", "A\\2.mp3", "A\\3.mp3");
        var root = card.Load();
        var a = root.Children[0];
        a.Name = "Nuit: calme?";
        a.Songs[0].Hidden = true;
        a.Songs[1].Name = "x";
        a.Songs[2].Name = "X";
        Assert.True(card.Save(root, Gone));
        Assert.Equal("Nuit- calme-[1.mp0=1 x.mp3=2 X (2).mp3=3]", fat.Dump());
    }

    [Fact]
    public void Failed_copy_leaves_card_unchanged()
    {
        var (fat, card) = Make(false, "A\\1.mp3", "A\\2.mp3");
        var before = fat.Dump();
        var root = card.Load();
        root.Children[0].Songs.Insert(0, new Song("n", "C:\\n.mp3"));
        fat.FailCopy = true;
        Assert.Throws<IOException>(() => card.Save(root, Gone));
        Assert.Equal(before, fat.Dump());
    }

    [Fact]
    public void Full_card_is_refused_before_any_change()
    {
        var (fat, card) = Make(false, "A\\1.mp3");
        fat.FreeSpace = 10;
        var root = card.Load();
        root.Children[0].Songs.Add(root.Children[0].Songs[0].Copy());
        Assert.Contains("Not enough space", Assert.Throws<IOException>(() => card.Save(root, Gone)).Message);
        Assert.Equal("A[1.mp3=1]", fat.Dump());
    }

    /// <summary>Random edits on a fragmented card, with gaps and files we must not move.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Random_edits_always_end_in_the_requested_order(bool tail)
    {
        for (var seed = 0; seed < 150; seed++)
        {
            var (fat, card, root, expected) = RandomEdit(seed, tail);
            Assert.True(card.Save(root, Gone), $"seed {seed}");
            Assert.Equal(expected, Shape(card.Load()));
            Assert.DoesNotContain("~", fat.Dump());
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Pulling_the_card_out_never_loses_audio(bool tail)
    {
        for (var seed = 0; seed < 150; seed++)
        {
            var (fat, card, root, _) = RandomEdit(seed, tail);
            var before = fat.AllData().ToHashSet();
            fat.FailAfterMoves = seed % 40;
            try { card.Save(root, Gone); } catch (IOException) { }
            fat.FailAfterMoves = int.MaxValue;
            card.Recover();
            var after = fat.AllData().Concat(fat.Pc.Values).ToHashSet();
            Assert.True(before.IsSubsetOf(after), $"seed {seed}: lost {string.Join(",", before.Except(after))}");
            Assert.DoesNotContain("~", fat.Dump());
        }
    }

    /// <summary>Ignores the " (2)" added when the same song is twice in a folder.</summary>
    private static string Shape(Folder f) =>
        string.Join("|", f.AllSongs.Select(s => Regex.Replace(s.Name, @" \(\d+\)$", ""))) + "{" + string.Join(",", f.Children.Select(c => c.Name + Shape(c))) + "}";

    private static (FakeFat, Card, Folder, string) RandomEdit(int seed, bool tail)
    {
        var r = new Random(seed);
        var fat = new FakeFat(tail);
        var n = 0;
        string Name() => new string((char)('a' + r.Next(26)), r.Next(1, 30)) + n++;
        for (var d = 0; d < 4; d++)
        {
            var dir = R + Name();
            fat.CreateDir(dir);
            for (var i = r.Next(1, 14); i > 0; i--) { var s = Name(); fat.Put($"{dir}\\{s}.mp3", "data-" + s); }
            fat.Put($"{dir}\\{Name()}.txt", "text" + n);
            for (var i = r.Next(1, 5); i > 0; i--) { var s = Name(); fat.Put($"{dir}\\Sub{d}\\{s}.mp3", "data-" + s); }
            var junk = $"{dir}\\{Name()}.txt";
            fat.Put(junk, "junk");
            fat.Put($"{dir}\\{Name()}.jpg", "pic" + n);
            fat.Delete(junk, false);
        }
        fat.Put(R + "System Volume Information\\x.dat", "sys");

        var card = new Card(R, fat);
        var root = card.Load();
        for (var k = 0; k < 8; k++)
        {
            var all = root.Flatten().Where(f => !f.IsRoot).ToList();
            var f = all[r.Next(all.Count)];
            switch (r.Next(6))
            {
                case 0 when f.Songs.Count > 1:
                    f.Songs.Move(r.Next(f.Songs.Count), r.Next(f.Songs.Count));
                    break;
                case 1 when f.Songs.Count > 0:
                    f.Songs.RemoveAt(r.Next(f.Songs.Count));
                    break;
                case 2 when f.Songs.Count > 0:
                    var s = f.Songs[0];
                    f.Songs.RemoveAt(0);
                    all[r.Next(all.Count)].Songs.Add(s);
                    break;
                case 3:
                    root.Children.Reverse();
                    break;
                case 4:
                    var added = new Folder(Name(), null, root);
                    if (f.Songs.Count > 0) added.Songs.Add(f.Songs[0].Copy());
                    root.Children.Insert(0, added);
                    break;
                case 5 when root.Children.Count > 2:
                    root.Children.RemoveAt(r.Next(root.Children.Count));
                    break;
            }
        }
        return (fat, card, root, Shape(root));
    }
}

public class NameTests
{
    [Theory]
    [InlineData("0.Ma Playlist", "Ma Playlist")]
    [InlineData("01 - Calme", "Calme")]
    [InlineData("101", "101")]
    [InlineData("3petits cochons", "3petits cochons")]
    public void Spoken(string name, string expected) => Assert.Equal(expected, FileNames.Spoken(name));
}
