using System.Globalization;
using MaiaManager.Core;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.SpeechSynthesis;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MaiaManager;

/// <summary>Everything that produces an mp3: computer voice, microphone, and conversion of other formats.</summary>
public static class Audio
{
    public static readonly string TempDir = Path.Combine(Path.GetTempPath(), "MaiaManager", Environment.ProcessId.ToString());

    public static void DeleteTempFiles()
    {
        try { Directory.Delete(TempDir, true); }
        catch (IOException) { /* none were made, or one is still open: Windows cleans its temp folder */ }
    }

    private static readonly string[] Extensions = [".mp3", ".m4a", ".aac", ".wav", ".flac", ".wma"];

    public static bool IsAudio(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && !Path.GetFileName(path).StartsWith('.');

    public static IReadOnlyList<string> SupportedExtensions => Extensions;

    /// <summary>French voices first, since the player and its content are French.</summary>
    public static List<VoiceInformation> Voices() =>
        SpeechSynthesizer.AllVoices.OrderByDescending(IsFrench).ThenBy(v => v.Language).ThenBy(v => v.DisplayName).ToList();

    public static bool IsFrench(VoiceInformation v) => v.Language.StartsWith("fr", StringComparison.OrdinalIgnoreCase);

    public static string IntroText(Folder folder, bool french, bool withTitles)
    {
        var songs = folder.Songs.Where(s => !s.Hidden).ToList();
        var name = folder.IsRoot ? "Maiasaura" : FileNames.Spoken(folder.Name);
        var count = french
            ? songs.Count == 1 ? "1 titre" : $"{songs.Count} titres"
            : songs.Count == 1 ? "1 song" : $"{songs.Count} songs";
        var text = $"{name}. {count}.";
        if (withTitles && songs.Count > 0) text += " " + string.Join(". ", songs.Select(s => FileNames.Spoken(s.Name))) + ".";
        return text;
    }

    public static async Task<string> SpeakAsync(string text, VoiceInformation voice, double rate)
    {
        using var synth = new SpeechSynthesizer { Voice = voice };
        synth.Options.SpeakingRate = rate;
        using var speech = await synth.SynthesizeTextToStreamAsync(text);
        return await ToMp3Async(speech);
    }

    /// <summary>Returns the file itself when it is already mp3, otherwise the path of a converted copy.</summary>
    public static async Task<string> EnsureMp3Async(string path)
    {
        if (Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase)) return path;
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var input = await file.OpenReadAsync();
        return await ToMp3Async(input);
    }

    private static async Task<string> ToMp3Async(IRandomAccessStream input, TimeSpan from = default, TimeSpan to = default)
    {
        var output = await NewTempFileAsync(".mp3");
        using (var stream = await output.OpenAsync(FileAccessMode.ReadWrite))
        {
            var job = await new MediaTranscoder { TrimStartTime = from, TrimStopTime = to }.PrepareStreamTranscodeAsync(
                input, stream, MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High));
            if (!job.CanTranscode) throw new InvalidOperationException(Strings.Get("ConversionFailed", job.FailureReason));
            await job.TranscodeAsync();
        }
        return output.Path;
    }

    private static async Task<StorageFile> NewTempFileAsync(string extension)
    {
        Directory.CreateDirectory(TempDir);
        var dir = await StorageFolder.GetFolderFromPathAsync(TempDir);
        return await dir.CreateFileAsync(Guid.NewGuid().ToString("N") + extension);
    }

    /// <summary>
    /// Audio files to add, in natural order (2 before 10), and the names of dropped items that cannot be used.
    /// Other files inside a dropped folder, such as cover pictures, are ignored unless the folder has no audio at all.
    /// </summary>
    public static (List<string> Files, List<string> Rejected) Expand(IEnumerable<string> paths)
    {
        var natural = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
        var files = new List<string>();
        var rejected = new List<string>();
        foreach (var p in paths.OrderBy(p => p, natural))
        {
            var found = Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(IsAudio).OrderBy(f => f, natural).ToList()
                : IsAudio(p) ? [p] : [];
            files.AddRange(found);
            if (found.Count == 0) rejected.Add(Path.GetFileName(p));
        }
        return (files, rejected);
    }

    public static async Task<TimeSpan> LengthAsync(string path) =>
        (await (await StorageFile.GetFileFromPathAsync(path)).Properties.GetMusicPropertiesAsync()).Duration;

    /// <summary>Returns an mp3 holding only the part between the two times.</summary>
    public static async Task<string> TrimAsync(string path, TimeSpan from, TimeSpan to)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var input = await file.OpenReadAsync();
        return await ToMp3Async(input, from, to);
    }

    /// <summary>Opens the microphone first, so that recording starts at once when asked.</summary>
    public sealed class Recorder : IDisposable
    {
        private readonly MediaCapture _capture = new();
        private LowLagMediaRecording? _recording;
        private StorageFile? _file;

        public async Task PrepareAsync()
        {
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio });
            _file = await NewTempFileAsync(".wav");
            _recording = await _capture.PrepareLowLagRecordToStorageFileAsync(MediaEncodingProfile.CreateWav(AudioEncodingQuality.High), _file);
        }

        public async Task StartAsync() => await _recording!.StartAsync();

        /// <summary>Returns the recording as a wav file.</summary>
        public async Task<string> StopAsync()
        {
            await _recording!.StopAsync();
            await _recording.FinishAsync();
            return _file!.Path;
        }

        public void Dispose() => _capture.Dispose();
    }
}
