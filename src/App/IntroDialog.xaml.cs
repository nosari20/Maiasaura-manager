using System.Diagnostics;
using MaiaManager.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.SpeechSynthesis;

namespace MaiaManager;

public sealed partial class IntroDialog : ContentDialog
{
    private sealed record VoiceChoice(VoiceInformation Voice)
    {
        public override string ToString() => $"{Voice.DisplayName} · {Voice.Language}";
    }

    /// <summary>A recording or a chosen file, with the part to keep.</summary>
    private sealed class Take(string path, TimeSpan length)
    {
        public TimeSpan Length { get; } = length;
        public TimeSpan From { get; set; }
        public TimeSpan To { get; set; } = length;
        public string? Rendered { get; set; }

        public async Task<string> RenderAsync() => Rendered ??=
            From == TimeSpan.Zero && To == Length ? await Audio.EnsureMp3Async(path) : await Audio.TrimAsync(path, From, To);
    }

    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(0.5);

    private readonly Folder _folder;
    private readonly Func<Task<string?>> _pickFile;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _recordedFor = new();
    private CancellationTokenSource? _countdown;
    private Audio.Recorder? _recorder;  // set only while really recording
    private string? _spoken;            // rendered from the current text and voice
    private Take? _recorded, _file;
    private bool _showingTrim;

    /// <summary>The mp3 to use, set when the dialog closes with its primary button.</summary>
    public string? Result { get; private set; }

    public IntroDialog(Folder folder, Func<Task<string?>> pickFile)
    {
        _folder = folder;
        _pickFile = pickFile;
        InitializeComponent();
        Title = Strings.Get("IntroTitle", folder.Title);
        Player.ShowSkip = false;
        Player.PlayRequested += Listen;
        Player.Failed += m => Status.Text = Strings.Get("CannotPlay", m);
        _clock.Tick += (_, _) => RecordTime.Text = PlayerBar.Format(_recordedFor.Elapsed);
        var voices = Audio.Voices();
        NoFrench.IsOpen = !voices.Any(Audio.IsFrench);
        VoiceBox.ItemsSource = voices.Select(v => new VoiceChoice(v)).ToList();
        VoiceBox.SelectedIndex = voices.Count > 0 ? 0 : -1;
        SetDefaultWords();
    }

    // ---------- Computer voice ----------

    private VoiceInformation? Voice => (VoiceBox.SelectedItem as VoiceChoice)?.Voice;

    private void SetDefaultWords() =>
        Words.Text = Audio.IntroText(_folder, Voice is null || Audio.IsFrench(Voice), Titles.IsChecked == true);

    private bool WordsUntouched => Words.Text == Audio.IntroText(_folder, true, true) || Words.Text == Audio.IntroText(_folder, true, false)
        || Words.Text == Audio.IntroText(_folder, false, true) || Words.Text == Audio.IntroText(_folder, false, false);

    private void OnWords(object sender, TextChangedEventArgs e) => SpeechChanged();
    private void OnRate(object sender, RangeBaseValueChangedEventArgs e) => SpeechChanged();
    private void OnTitles(object sender, RoutedEventArgs e) => SetDefaultWords();

    private void OnVoice(object sender, SelectionChangedEventArgs e)
    {
        SpeechChanged();
        if (WordsUntouched) SetDefaultWords();
    }

    private void SpeechChanged()
    {
        _spoken = null;
        Player?.Stop(); // null while the page is loading
    }

    // ---------- Tabs, listening, result ----------

    private void OnMode(object sender, SelectionChangedEventArgs e)
    {
        if (Status is null) return; // raised while loading
        Player.Stop();
        SpeakPanel.Visibility = Mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecordPanel.Visibility = Mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        FilePanel.Visibility = Mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "";
        ShowTrim();
    }

    private Take? CurrentClip => Mode.SelectedIndex switch { 1 => _recorded, 2 => _file, _ => null };

    /// <summary>The mp3 for the selected tab, or null with a message when there is none yet.</summary>
    private async Task<string?> GetAudioAsync()
    {
        Status.Text = "";
        try
        {
            if (Mode.SelectedIndex == 0)
            {
                if (Voice is null) { Status.Text = Strings.Get("NoVoice"); return null; }
                if (string.IsNullOrWhiteSpace(Words.Text)) { Status.Text = Strings.Get("TypeFirst"); return null; }
                return _spoken ??= await Audio.SpeakAsync(Words.Text, Voice, Rate.Value);
            }
            _countdown?.Cancel();
            if (_recorder is not null) await StopRecordingAsync();
            if (CurrentClip is { } clip) return await clip.RenderAsync();
            Status.Text = Mode.SelectedIndex == 1 ? Strings.Get("RecordFirst") : Strings.Get("ChooseFileFirst");
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        return null;
    }

    private async void Listen()
    {
        Player.IsEnabled = false;
        var path = await GetAudioAsync();
        Player.IsEnabled = true;
        if (path is not null && IsLoaded) Player.Play(path, "");
    }

    private async void OnUse(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var wait = args.GetDeferral();
        Result = await GetAudioAsync();
        args.Cancel = Result is null;
        wait.Complete();
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (args.Cancel) return;
        _countdown?.Cancel();
        _clock.Stop();
        _recorder?.Dispose();
        _recorder = null;
        Player.Close();
    }

    // ---------- Recording ----------

    private async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_countdown is not null) { _countdown.Cancel(); return; }
        Status.Text = "";
        try
        {
            if (_recorder is null) await StartRecordingAsync();
            else await StopRecordingAsync();
        }
        catch (OperationCanceledException) { ShowIdle(); }
        catch (UnauthorizedAccessException)
        {
            ShowIdle();
            Status.Text = Strings.Get("MicBlocked");
        }
        catch (Exception ex)
        {
            ShowIdle();
            Status.Text = Strings.Get("RecordingFailed", ex.Message);
        }
    }

    private async Task StartRecordingAsync()
    {
        Player.Stop();
        Player.IsEnabled = Mode.IsEnabled = false;
        TrimPanel.Visibility = Visibility.Collapsed;
        RecordButton.Content = Strings.Get("CancelCountdown");
        RecordHint.Text = Strings.Get("GetReady");
        var recorder = new Audio.Recorder();
        using var countdown = _countdown = new CancellationTokenSource();
        try
        {
            await recorder.PrepareAsync();
            for (var i = 3; i > 0; i--)
            {
                RecordTime.Text = i.ToString();
                await Task.Delay(1000, countdown.Token);
            }
            countdown.Token.ThrowIfCancellationRequested();
            await recorder.StartAsync();
            countdown.Token.ThrowIfCancellationRequested();
        }
        catch
        {
            recorder.Dispose();
            throw;
        }
        finally { _countdown = null; }
        _recorder = recorder;
        _recordedFor.Restart();
        _clock.Start();
        RecordTime.Text = "0:00";
        RecordDot.Visibility = Visibility.Visible;
        RecordHint.Text = Strings.Get("SpeakNow");
        RecordButton.Content = Strings.Get("RecordStop");
    }

    private async Task StopRecordingAsync()
    {
        var recorder = _recorder!;
        _recorder = null;
        _recordedFor.Stop();
        try
        {
            var path = await recorder.StopAsync();
            var length = await Audio.LengthAsync(path);
            _recorded = new Take(path, length > TimeSpan.Zero ? length : _recordedFor.Elapsed);
        }
        finally
        {
            recorder.Dispose();
            ShowIdle();
        }
    }

    private void ShowIdle()
    {
        _clock.Stop();
        Player.IsEnabled = Mode.IsEnabled = true;
        RecordDot.Visibility = Visibility.Collapsed;
        RecordTime.Text = "";
        RecordButton.Content = _recorded is null ? Strings.Get("RecordStart") : Strings.Get("RecordAgain");
        RecordHint.Text = _recorded is null
            ? Strings.Get("RecordHint")
            : Strings.Get("Recorded");
        ShowTrim();
    }

    // ---------- File and trimming ----------

    private async void OnChooseFile(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        try
        {
            if (await _pickFile() is not { } path) return;
            Player.Stop();
            _file = new Take(path, await Audio.LengthAsync(path));
            FileText.Text = Path.GetFileName(path);
            ShowTrim();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void ShowTrim()
    {
        var clip = CurrentClip;
        TrimPanel.Visibility = clip is not null && clip.Length > Shortest ? Visibility.Visible : Visibility.Collapsed;
        if (clip is null) return;
        _showingTrim = true;
        TrimFrom.Maximum = TrimTo.Maximum = clip.Length.TotalSeconds;
        TrimFrom.Value = clip.From.TotalSeconds;
        TrimTo.Value = clip.To.TotalSeconds;
        _showingTrim = false;
        ShowTrimText(clip);
    }

    private void OnTrim(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_showingTrim || CurrentClip is not { } clip) return;
        Player.Stop();
        clip.Rendered = null;
        var value = TimeSpan.FromSeconds(e.NewValue);
        // The two ends never cross: at least half a second always remains.
        if (ReferenceEquals(sender, TrimFrom)) clip.From = value < clip.To - Shortest ? value : clip.To - Shortest;
        else clip.To = e.NewValue >= TrimTo.Maximum - 0.05 ? clip.Length : value > clip.From + Shortest ? value : clip.From + Shortest;
        _showingTrim = true;
        TrimFrom.Value = clip.From.TotalSeconds;
        TrimTo.Value = clip.To.TotalSeconds;
        _showingTrim = false;
        ShowTrimText(clip);
    }

    private void ShowTrimText(Take clip) =>
        TrimText.Text = 
            Strings.Get("TrimKeeps", clip.From.TotalSeconds, clip.To.TotalSeconds, (clip.To - clip.From).TotalSeconds, clip.Length.TotalSeconds);
}
