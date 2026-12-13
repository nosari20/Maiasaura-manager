using MaiaManager.Core;
using Xunit;

namespace Tests;

public class PlayerSimTests
{
    private static PlayerSim Make()
    {
        var root = new Folder("");
        var a = new Folder("A", null, root) { Intro = new Song("intro", "i") };
        a.Songs.Add(new Song("a1", "a1"));
        a.Songs.Add(new Song("hidden", "h", null, true));
        var empty = new Folder("Empty", null, root);
        var b = new Folder("B", null, root);
        b.Songs.Add(new Song("b1", "b1"));
        b.Songs.Add(new Song("b2", "b2"));
        root.Children.AddRange([a, empty, b]);
        return new PlayerSim(root);
    }

    [Fact]
    public void Power_press_goes_to_the_start_of_the_next_folder_and_wraps()
    {
        var sim = Make();
        Assert.Equal("intro", sim.Song!.Name);
        sim.Press(PlayerKey.Plus);
        sim.Press(PlayerKey.Power);
        Assert.Equal("b1", sim.Song!.Name);
        sim.Press(PlayerKey.Power);
        Assert.Equal("intro", sim.Song!.Name);
    }

    [Fact]
    public void Plus_and_minus_walk_through_songs_without_hidden_ones()
    {
        var sim = Make();
        var heard = new List<string>();
        for (var i = 0; i < 4; i++) { heard.Add(sim.Song!.Name); sim.Press(PlayerKey.Plus); }
        Assert.Equal(["intro", "a1", "b1", "b2"], heard);
        Assert.Equal("intro", sim.Song!.Name);
        sim.Press(PlayerKey.Minus);
        Assert.Equal("b2", sim.Song!.Name);
    }

    [Fact]
    public void Lock_blocks_every_button_until_play_is_held_again()
    {
        var sim = Make();
        sim.Hold(PlayerKey.Play);
        foreach (var k in Enum.GetValues<PlayerKey>()) sim.Press(k);
        sim.Hold(PlayerKey.Power);
        sim.Hold(PlayerKey.Plus);
        Assert.True(sim is { IsOn: true, IsPlaying: true, Volume: 6, Starts: 1 });
        sim.Hold(PlayerKey.Play);
        sim.Press(PlayerKey.Play);
        Assert.False(sim.IsPlaying);
    }

    [Fact]
    public void Holding_switches_off_and_changes_volume_within_limits()
    {
        var sim = Make();
        for (var i = 0; i < 20; i++) sim.Hold(PlayerKey.Plus);
        Assert.Equal(PlayerSim.MaxVolume, sim.Volume);
        sim.Hold(PlayerKey.Power);
        Assert.Null(sim.Song);
        sim.Press(PlayerKey.Power);
        Assert.False(sim.IsOn);
        sim.Hold(PlayerKey.Power);
        Assert.Equal("intro", sim.Song!.Name);
    }

    [Fact]
    public void Empty_card_does_nothing()
    {
        var sim = new PlayerSim(new Folder(""));
        foreach (var k in Enum.GetValues<PlayerKey>()) { sim.Press(k); sim.Hold(k); }
        sim.Next();
        Assert.Null(sim.Song);
    }
}
