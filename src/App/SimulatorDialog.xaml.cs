using System.Diagnostics;
using MaiaManager.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MaiaManager;

/// <summary>The MAÏA player on screen, with its four buttons and their 3 second presses.</summary>
public sealed partial class SimulatorDialog : ContentDialog
{
    private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(3);

    private readonly PlayerSim _sim;
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch _heldFor = new();
    private Button? _pressed;
    private TimeSpan _nextHold;
    private bool _held;         // the current press already acted as a long one, so its click does not count
    private int _started;       // PlayerSim.Starts of the track that is loaded
    private bool _closed;

    public SimulatorDialog(Folder root)
    {
        _sim = new PlayerSim(root);
        InitializeComponent();
        _player.CommandManager.IsEnabled = false;
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { _sim.Next(); Apply(""); });
        _player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || _sim.Song is not { } s) return;
            ActionText.Text = Strings.Get("CannotPlay", s.Name);
        });
        _holdTimer.Tick += (_, _) => OnHoldTick();
        // IsPressed covers mouse, touch and the space key alike.
        foreach (var b in new[] { PowerKey, PlusKey, MinusKey, PlayKey })
            b.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (o, _) => OnPressedChanged((Button)o));
        Opened += (_, _) => Apply(_sim.Song is null ? Strings.Get("SimNothingYet") : Strings.Get("SimSwitchedOn"));
    }

    private PlayerKey KeyOf(object button) =>
        ReferenceEquals(button, PowerKey) ? PlayerKey.Power
        : ReferenceEquals(button, PlusKey) ? PlayerKey.Plus
        : ReferenceEquals(button, MinusKey) ? PlayerKey.Minus
        : PlayerKey.Play;

    private void OnPressedChanged(Button button)
    {
        if (button.IsPressed)
        {
            _pressed = button;
            _held = false;
            _nextHold = HoldTime;
            _heldFor.Restart();
            _holdTimer.Start();
        }
        else if (_pressed == button)
        {
            _pressed = null;
            _holdTimer.Stop();
            HoldBar.Opacity = 0;
        }
    }

    private void OnHoldTick()
    {
        if (_pressed is null) return;
        // A short press should not flash the bar.
        HoldBar.Opacity = _heldFor.ElapsedMilliseconds > 400 ? 1 : 0;
        HoldBar.Value = _heldFor.Elapsed.TotalSeconds;
        if (_heldFor.Elapsed < _nextHold) return;
        var key = KeyOf(_pressed);
        // Volume keeps changing while the button stays down; the other buttons act once.
        if (_held && key is (PlayerKey.Power or PlayerKey.Play)) return;
        _held = true;
        _nextHold += TimeSpan.FromMilliseconds(400);
        Apply(_sim.Hold(key));
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (_held) { _held = false; return; }
        Apply(_sim.Press(KeyOf(sender)));
    }

    /// <summary>Makes the sound and the texts follow the simulated player.</summary>
    private void Apply(string action)
    {
        if (_closed) return;
        _player.Volume = (double)_sim.Volume / PlayerSim.MaxVolume;
        if (_sim.Song is not { } song) Unload();
        else if (_started != _sim.Starts)
        {
            Unload();
            _started = _sim.Starts;
            _player.Source = MediaSource.CreateFromUri(new Uri(song.SourcePath));
        }
        if (_sim.IsPlaying) _player.Play();
        else _player.Pause();

        ActionText.Text = action;
        FolderText.Text = _sim.Folder?.Title ?? (_sim.IsOn ? Strings.Get("SimEmptyCard") : Strings.Get("SimOff"));
        SongText.Text = _sim.Song is null ? "" : _sim.Song == _sim.Folder!.Intro ? Strings.Get("VoiceIntro") : _sim.Song.Name;
        StateText.Text = _sim.Song is null ? "" :
            Strings.Get("NowPositionFull", _sim.SongNumber, _sim.SongCount, Strings.Get(_sim.IsPlaying ? "Playing" : "Paused"), _sim.Volume)
            + (_sim.IsLocked ? "  ·  " + Strings.Get("SimLocked") : "");
    }

    private void Unload()
    {
        _player.Pause();
        var old = _player.Source as MediaSource;
        _player.Source = null;
        old?.Dispose();
        _started = 0;
    }

    private void OnPeek(object sender, RoutedEventArgs e)
    {
        if (NowPanel is not null) NowPanel.Opacity = Peek.IsOn ? 1 : 0;
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        _closed = true;
        _holdTimer.Stop();
        Unload();
        _player.Dispose();
    }
}
