using MaiaManager.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MaiaManager;

/// <summary>Plays one file at a time with pause, seek and volume. Previous and next are left to the owner.</summary>
public sealed partial class PlayerBar : UserControl
{
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _updating;

    public event Action? PreviousRequested;
    public event Action? NextRequested;
    /// <summary>The file played to its end.</summary>
    public event Action? Finished;
    /// <summary>Playing, paused or stopped.</summary>
    public event Action? StateChanged;
    public event Action<string>? Failed;

    /// <summary>Raised when play is pressed with nothing loaded.</summary>
    public event Action? PlayRequested;

    public PlayerBar()
    {
        InitializeComponent();
        _player.CommandManager.IsEnabled = false; // keep keyboard media keys for the user's own music app
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { if (Path is null) return; Stop(); Finished?.Invoke(); });
        _player.MediaFailed += (_, e) => DispatcherQueue.TryEnqueue(() => { Stop(); Failed?.Invoke(e.ErrorMessage is { Length: > 0 } m ? m : e.Error.ToString()); });
        _tick.Tick += (_, _) => ShowPosition();
        Update();
    }

    /// <summary>The loaded file, or null when stopped.</summary>
    public string? Path { get; private set; }
    public bool IsPlaying { get; private set; }

    public bool ShowSkip
    {
        set => PreviousButton.Visibility = NextButton.Visibility = TitleText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Play(string path, string title)
    {
        Release();
        Path = path;
        TitleText.Text = title;
        _player.Source = MediaSource.CreateFromUri(new Uri(path));
        Resume();
    }

    public void Resume()
    {
        if (Path is null) return;
        _player.Play();
        IsPlaying = true;
        Update();
    }

    public void Pause()
    {
        _player.Pause();
        IsPlaying = false;
        Update();
    }

    /// <summary>Stops and lets go of the file, so that it can be moved or deleted.</summary>
    public void Stop()
    {
        Release();
        TitleText.Text = "";
        Update();
    }

    public void Close()
    {
        _tick.Stop();
        Release();
        _player.Dispose();
    }

    private void Release()
    {
        _player.Pause();
        var old = _player.Source as MediaSource;
        _player.Source = null;
        old?.Dispose();
        Path = null;
        IsPlaying = false;
    }

    private void Update()
    {
        PlayIcon.Glyph = IsPlaying ? "" : "";
        AutomationProperties.SetName(PlayButton, IsPlaying ? Strings.Get("Pause") : Strings.Get("Play"));
        ToolTipService.SetToolTip(PlayButton, IsPlaying ? Strings.Get("Pause") : Strings.Get("Play"));
        Seek.IsEnabled = Path is not null;
        if (IsPlaying) _tick.Start();
        else _tick.Stop();
        ShowPosition();
        StateChanged?.Invoke();
    }

    private void ShowPosition()
    {
        var (at, length) = Path is null ? default : (_player.PlaybackSession.Position, _player.PlaybackSession.NaturalDuration);
        _updating = true;
        Seek.Maximum = Math.Max(0.1, length.TotalSeconds);
        Seek.Value = at.TotalSeconds;
        _updating = false;
        PositionText.Text = Format(at);
        LengthText.Text = Format(length);
    }

    public static string Format(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private void OnSeek(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updating || Path is null) return;
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(e.NewValue);
        PositionText.Text = Format(TimeSpan.FromSeconds(e.NewValue));
    }

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (Path is null) PlayRequested?.Invoke();
        else if (IsPlaying) Pause();
        else Resume();
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
    private void OnNext(object sender, RoutedEventArgs e) => NextRequested?.Invoke();
    private void OnVolume(object sender, RangeBaseValueChangedEventArgs e) => _player.Volume = e.NewValue / 100;
}
