namespace MaiaManager.Core;

public enum PlayerKey { Power, Plus, Minus, Play }

/// <summary>
/// Behaves like the MAÏA player, following its manual: short presses change folder, song or pause,
/// 3 second presses switch off, change the volume or lock the buttons.
/// The manual does not say what happens at the end of a folder; here the next folder starts.
/// </summary>
public sealed class PlayerSim
{
    public const int MaxVolume = 10;

    private readonly List<(Folder Folder, List<Song> Songs)> _folders;
    private int _folder, _song;

    public PlayerSim(Folder root)
    {
        _folders = root.Flatten()
            .Select(f => (f, f.AllSongs.Where(s => !s.Hidden).ToList()))
            .Where(x => x.Item2.Count > 0).ToList();
        IsOn = true;
        IsPlaying = _folders.Count > 0;
    }

    public bool IsOn { get; private set; }
    public bool IsLocked { get; private set; }
    public bool IsPlaying { get; private set; }
    public int Volume { get; private set; } = 6;

    public Folder? Folder => IsOn && _folders.Count > 0 ? _folders[_folder].Folder : null;
    public Song? Song => IsOn && _folders.Count > 0 ? _folders[_folder].Songs[_song] : null;
    public int SongNumber => _song + 1;
    public int SongCount => _folders.Count > 0 ? _folders[_folder].Songs.Count : 0;

    /// <summary>Increases each time a track starts from its beginning, even when it is the same one again.</summary>
    public int Starts { get; private set; } = 1;

    /// <summary>A short press. Returns what it did, in a few words.</summary>
    public string Press(PlayerKey key)
    {
        if (!IsOn) return Strings.Get("SimOffHelp");
        if (IsLocked) return Strings.Get("SimLockedHelp");
        if (_folders.Count == 0) return Strings.Get("SimNothing");
        switch (key)
        {
            case PlayerKey.Power:
                Go(_folder + 1, 0);
                return Strings.Get("NextFolder");
            case PlayerKey.Plus:
                Next();
                return Strings.Get("NextSong");
            case PlayerKey.Minus:
                if (_song > 0) Go(_folder, _song - 1);
                else Go(_folder - 1, int.MaxValue);
                return Strings.Get("PreviousSong");
            default:
                IsPlaying = !IsPlaying;
                return IsPlaying ? Strings.Get("Play") : Strings.Get("Pause");
        }
    }

    /// <summary>A 3 second press. Returns what it did, in a few words.</summary>
    public string Hold(PlayerKey key)
    {
        if (!IsOn)
        {
            if (key != PlayerKey.Power) return Press(key);
            IsOn = true;
            if (_folders.Count > 0) Go(0, 0);
            return Strings.Get("SimSwitchedOn");
        }
        if (IsLocked && key != PlayerKey.Play) return Press(key);
        switch (key)
        {
            case PlayerKey.Power:
                IsOn = IsPlaying = false;
                return Strings.Get("SimSwitchedOff");
            case PlayerKey.Play:
                IsLocked = !IsLocked;
                return IsLocked ? Strings.Get("SimButtonsLocked") : Strings.Get("SimButtonsUnlocked");
            default:
                Volume = Math.Clamp(Volume + (key == PlayerKey.Plus ? 1 : -1), 0, MaxVolume);
                return Strings.Get("SimVolume", Volume, MaxVolume);
        }
    }

    /// <summary>Called when the current track has played to its end.</summary>
    public void Next()
    {
        if (_folders.Count == 0) return;
        if (_song + 1 < _folders[_folder].Songs.Count) Go(_folder, _song + 1);
        else Go(_folder + 1, 0);
    }

    private void Go(int folder, int song)
    {
        _folder = (folder + _folders.Count) % _folders.Count;
        _song = Math.Min(song, _folders[_folder].Songs.Count - 1);
        IsPlaying = true;
        Starts++;
    }
}
