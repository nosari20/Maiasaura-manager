using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using MaiaManager.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace MaiaManager;

/// <summary>Small helpers for x:Bind in templates.</summary>
public static class Ui
{
    public static Thickness Indent(int depth) => new(depth * 16, 0, 0, 0);
    public static bool? Check(bool value) => value;
    public static string PlayGlyph(bool playing) => playing ? "\uE769" : "\uE768";
    public static double Fade(bool enabled) => enabled ? 1 : 0.5;
}

public sealed partial class MainWindow : Window
{
    private sealed record CardChoice(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly string PcStore = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MAIASAURA backups");

    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ObservableCollection<Folder> _folders = [];
    private Card? _card;
    private Folder? _root;
    private Song? _playing;
    private Folder? _playingIn;
    private List<Song> _beforeDrag = [];
    private bool _changed, _busy, _closing, _fillingCards, _handedOver;

    /// <param name="from">A window to take over from, unsaved changes included, after a change of language.</param>
    public MainWindow(MainWindow? from = null)
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1060 * scale), (int)(720 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(820 * scale);
            p.PreferredMinimumHeight = (int)(480 * scale);
        }
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => { _watch.Stop(); Player.Close(); if (!_handedOver) Audio.DeleteTempFiles(); };

        Player.PlayRequested += () => Play(SongList.SelectedItem as Song ?? Playable(Selected).FirstOrDefault());
        Player.PreviousRequested += () => Skip(-1);
        Player.NextRequested += () => Skip(1);
        Player.Finished += () => Skip(1);   // go on like the real player does
        Player.StateChanged += ShowPlaying;
        Player.Failed += m => Show(InfoBarSeverity.Error, Strings.Get("CannotPlay", m));

        FolderList.ItemsSource = _folders;
        _watch.Tick += (_, _) => RefreshCards();
        _watch.Start();
        Layout.Loaded += (_, _) => RefreshCards();
        BuildLanguageMenu();
        if (from is not null) TakeOver(from);
        Refresh();
    }

    // ---------- Language ----------

    private void BuildLanguageMenu()
    {
        foreach (var (code, name) in new[] { ("", Strings.Get("LanguageWindows")), ("en", "English"), ("fr", "Français") })
        {
            var item = new RadioMenuFlyoutItem { Text = name, GroupName = "language", IsChecked = Language.Saved == code };
            item.Click += (_, _) =>
            {
                if (_busy || Language.Saved == code) return;
                Language.Save(code);
                ((App)Application.Current).Replace(this);
            };
            LanguageMenu.Items.Add(item);
        }
    }

    private void TakeOver(MainWindow from)
    {
        AppWindow.MoveAndResize(new RectInt32(from.AppWindow.Position.X, from.AppWindow.Position.Y, from.AppWindow.Size.Width, from.AppWindow.Size.Height));
        from.Play(null);
        from._watch.Stop();
        var selected = from.Selected;
        (_card, _root, _changed) = (from._card, from._root, from._changed);
        from.SongList.ItemsSource = from.FolderList.ItemsSource = null;
        from._handedOver = from._closing = true;
        if (_card is null) return; // the card list fills itself once the window is loaded
        var cards = FindCards();
        _fillingCards = true;
        CardBox.ItemsSource = cards;
        CardBox.SelectedItem = cards.FirstOrDefault(c => c.Path == _card.Root);
        _fillingCards = false;
        FillFolders(selected);
    }

    private Folder? Selected => FolderList.SelectedItem as Folder;

    // ---------- Cards ----------

    /// <summary>"--folder path" opens a normal folder instead of a card, for trying the app out.</summary>
    private static List<CardChoice> FindCards()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--folder");
        if (i > 0 && i + 1 < args.Length) return [new(Path.GetFullPath(args[i + 1]), Path.GetFileName(args[i + 1]))];

        var found = new List<CardChoice>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable))
        {
            try { if (d.IsReady) found.Add(new(d.Name, $"{(d.VolumeLabel.Length > 0 ? d.VolumeLabel : Strings.Get("Card"))} ({d.Name[..2]})")); }
            catch (IOException) { /* being unplugged */ }
        }
        return found.OrderByDescending(c => c.Label.Contains("MAIA", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void RefreshCards()
    {
        if (_busy) return;
        var cards = FindCards();
        if (CardBox.ItemsSource is List<CardChoice> old && old.SequenceEqual(cards)) return;
        var keep = CardBox.SelectedItem as CardChoice;
        _fillingCards = true;
        CardBox.ItemsSource = cards;
        CardBox.SelectedItem = cards.Contains(keep!) ? keep : cards.FirstOrDefault();
        _fillingCards = false;
        if (keep is null || !keep.Equals(CardBox.SelectedItem)) OpenCard();
    }

    private async void OnCardSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingCards || CardBox.SelectedItem is not CardChoice c || c.Path == _card?.Root) return;
        if (_changed && !await AskAsync(Strings.Get("DiscardAsk"), Strings.Get("DiscardText"), Strings.Get("Discard")))
        {
            _fillingCards = true;
            CardBox.SelectedItem = (CardBox.ItemsSource as List<CardChoice>)?.FirstOrDefault(x => x.Path == _card?.Root);
            _fillingCards = false;
            return;
        }
        OpenCard();
    }

    private void OpenCard(string? reselect = null)
    {
        Play(null);
        var lost = _changed && CardBox.SelectedItem is null;
        _changed = false;
        _card = null;
        _root = null;
        _folders.Clear();
        Info.IsOpen = false;
        if (CardBox.SelectedItem is CardChoice c)
        {
            try
            {
                var card = Card.Open(c.Path);
                if (card.Recover())
                    Show(InfoBarSeverity.Warning, Strings.Get("Recovered"));
                _root = card.Load();
                _card = card;
                FillFolders(_root.Flatten().FirstOrDefault(f => f.OriginalPath == reselect));
            }
            catch (Exception ex) { Show(InfoBarSeverity.Error, Strings.Get("CardUnreadable", ex.Message)); }
        }
        else if (lost) Show(InfoBarSeverity.Warning, Strings.Get("CardRemoved"));
        Refresh();
    }

    private void FillFolders(Folder? select = null)
    {
        select ??= Selected;
        _folders.Clear();
        foreach (var f in _root!.Flatten())
            if (!f.IsRoot || f.Songs.Count > 0 || f.Intro is not null) _folders.Add(f);
        FolderList.SelectedItem = select is not null && _folders.Contains(select) ? select : _folders.FirstOrDefault();
    }

    /// <summary>Brings every label and button in line with the current state.</summary>
    private void Refresh()
    {
        var f = Selected;
        NoCard.Visibility = _card is null ? Visibility.Visible : Visibility.Collapsed;
        PlayerArea.Visibility = Editor.Visibility = _card is null ? Visibility.Collapsed : Visibility.Visible;
        SongPane.Visibility = f is null ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = UndoButton.IsEnabled = _changed;
        EjectButton.IsEnabled = _card is not null && !_changed;
        RenameFolderItem.IsEnabled = DeleteFolderItem.IsEnabled = f is { IsRoot: false };
        UpButton.IsEnabled = f?.Parent is { } up && up.Children.IndexOf(f) > 0;
        DownButton.IsEnabled = f?.Parent is { } down && down.Children.IndexOf(f) < down.Children.Count - 1;

        SpaceBar.Visibility = SpaceText.Visibility = _card is null ? Visibility.Collapsed : Visibility.Visible;
        if (_card is not null)
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(_card.Root)!);
                SpaceBar.Value = 1 - (double)d.AvailableFreeSpace / d.TotalSize;
                SpaceText.Text = Strings.Get("Space", d.AvailableFreeSpace / 1e9, d.TotalSize / 1e9);
            }
            catch (IOException) { SpaceText.Text = ""; }
        }

        if (f is null) return;
        FolderTitle.Text = f.Title;
        if (!ReferenceEquals(SongList.ItemsSource, f.Songs)) SongList.ItemsSource = f.Songs;
        EmptyText.Visibility = f.Songs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        IntroText.Text = f.Intro switch
        {
            null => Strings.Get("IntroNone"),
            { IsNew: true } => Strings.Get("IntroReady"),
            _ => Strings.Get("IntroSaved"),
        };
        IntroPlay.Visibility = IntroRemove.Visibility = f.Intro is null ? Visibility.Collapsed : Visibility.Visible;
        IntroPlay.Content = f.Intro is { Playing: true } ? Strings.Get("Pause") : Strings.Get("Listen");
        IntroEdit.Content = f.Intro is null ? Strings.Get("CreateIntro") : Strings.Get("Replace");
    }

    private void Changed()
    {
        _changed = true;
        Refresh();
    }

    // ---------- Folders ----------

    private void OnFolderSelected(object sender, SelectionChangedEventArgs e) => Refresh();

    private async void OnNewFolder(object sender, RoutedEventArgs e)
    {
        if (await AskTextAsync(Strings.Get("NewFolder"), "", Strings.Get("Create")) is not { } name) return;
        var f = new Folder(name, null, _root);
        _root!.Children.Add(f);
        FillFolders(f);
        Changed();
    }

    private async void OnRenameFolder(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsRoot: false } f || await AskTextAsync(Strings.Get("RenameFolder"), f.Name, Strings.Get("Rename")) is not { } name) return;
        f.Name = name;
        Changed();
    }

    private async void OnDeleteFolder(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsRoot: false } f) return;
        var count = f.Flatten().Sum(x => x.Songs.Count);
        if (count > 0 && !await AskAsync(Strings.Get("DeleteFolderAsk", f.Name),
                Strings.Get("DeleteFolderText", count), Strings.Get("Delete"))) return;
        if (_playingIn is not null && f.Flatten().Contains(_playingIn)) Play(null);
        f.Parent!.Children.Remove(f);
        FillFolders();
        Changed();
    }

    private void OnFolderUp(object sender, RoutedEventArgs e) => MoveFolder(-1);
    private void OnFolderDown(object sender, RoutedEventArgs e) => MoveFolder(1);

    private void MoveFolder(int by)
    {
        if (Selected is not { Parent: { } parent } f) return;
        var i = parent.Children.IndexOf(f);
        if (i + by < 0 || i + by >= parent.Children.Count) return;
        parent.Children.RemoveAt(i);
        parent.Children.Insert(i + by, f);
        FillFolders(f);
        Changed();
    }

    // ---------- Songs ----------

    private static Song SongOf(object sender) => (Song)((FrameworkElement)sender).Tag;

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e) => _beforeDrag = Selected!.Songs.ToList();

    private void OnReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (Selected is { } f && !f.Songs.SequenceEqual(_beforeDrag)) Changed();
    }

    private void OnToggleSong(object sender, RoutedEventArgs e)
    {
        SongOf(sender).Enabled = ((CheckBox)sender).IsChecked == true;
        Changed();
    }

    private void OnPlaySong(object sender, RoutedEventArgs e)
    {
        Toggle(SongOf(sender));
    }

    private void OnSongKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete) RemoveSongs(SongList.SelectedItems.Cast<Song>().ToList());
    }

    private void OnSongMenu(object sender, RoutedEventArgs e)
    {
        var song = SongOf(sender);
        // Acts on the whole selection when the clicked song is part of it.
        var songs = SongList.SelectedItems.Contains(song) ? Selected!.Songs.Where(s => SongList.SelectedItems.Contains(s)).ToList() : [song];
        var menu = new MenuFlyout();

        var rename = new MenuFlyoutItem { Text = Strings.Get("Rename"), IsEnabled = songs.Count == 1 };
        rename.Click += async (_, _) =>
        {
            if (await AskTextAsync(Strings.Get("RenameSong"), song.Name, Strings.Get("Rename")) is not { } name) return;
            song.Name = name;
            Changed();
        };
        menu.Items.Add(rename);

        var list = Selected!.Songs;
        var at = list.IndexOf(song);
        foreach (var (text, to) in new[] { (Strings.Get("MoveUp"), at - 1), (Strings.Get("MoveDown"), at + 1) })
        {
            var move = new MenuFlyoutItem { Text = text, IsEnabled = songs.Count == 1 && to >= 0 && to < list.Count };
            move.Click += (_, _) => { list.Move(at, to); Changed(); };
            menu.Items.Add(move);
        }

        foreach (var copy in new[] { true, false })
        {
            var sub = new MenuFlyoutSubItem { Text = copy ? Strings.Get("CopyTo") : Strings.Get("MoveTo") };
            foreach (var target in _root!.Flatten().Where(f => !f.IsRoot && f != Selected))
            {
                var item = new MenuFlyoutItem { Text = target.Parent!.IsRoot ? target.Name : $"{target.Parent.Name} / {target.Name}" };
                item.Click += (_, _) =>
                {
                    var from = Selected!;
                    foreach (var s in songs)
                    {
                        if (!copy) from.Songs.Remove(s);
                        target.Songs.Add(copy ? s.Copy() : s);
                    }
                    Changed();
                };
                sub.Items.Add(item);
            }
            sub.IsEnabled = sub.Items.Count > 0;
            menu.Items.Add(sub);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = songs.Count == 1 ? Strings.Get("RemoveOne") : Strings.Get("RemoveMany", songs.Count) };
        remove.Click += (_, _) => RemoveSongs(songs);
        menu.Items.Add(remove);
        menu.ShowAt((FrameworkElement)sender);
    }

    private void RemoveSongs(List<Song> songs)
    {
        if (songs.Count == 0 || Selected is not { } f) return;
        if (_playing is not null && songs.Contains(_playing)) Play(null);
        foreach (var s in songs) f.Songs.Remove(s);
        Changed();
    }

    private async void OnAddSongs(object sender, RoutedEventArgs e)
    {
        var picker = NewPicker();
        var files = await picker.PickMultipleFilesAsync();
        await AddAsync(files.Select(f => f.Path));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return; // a reorder inside the list
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("AddTo", Selected?.Title);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var wait = e.GetDeferral();
        var items = await e.DataView.GetStorageItemsAsync();
        wait.Complete();
        await AddAsync(items.Select(i => i.Path));
    }

    private async Task AddAsync(IEnumerable<string> paths)
    {
        if (Selected is not { } folder) return;
        Info.IsOpen = false;
        var (files, rejected) = Audio.Expand(paths.Where(p => p.Length > 0));
        var failed = new List<string>();
        SetBusy(Strings.Get("AddingSongs"));
        for (var i = 0; i < files.Count; i++)
        {
            Report(new(Path.GetFileName(files[i]), (double)i / files.Count));
            try { folder.Songs.Add(new Song(Path.GetFileNameWithoutExtension(files[i]), await Audio.EnsureMp3Async(files[i]))); }
            catch (Exception) { failed.Add(Path.GetFileName(files[i])); }
        }
        SetBusy(null);
        if (files.Count > failed.Count) Changed();
        var problems = new List<string>();
        if (rejected.Count > 0) problems.Add(Strings.Get("NotAdded", Names(rejected), Strings.Get("SupportedFormats")));
        if (failed.Count > 0) problems.Add(Strings.Get("CannotConvert", Names(failed)));
        if (problems.Count > 0) Show(InfoBarSeverity.Error, string.Join(" ", problems));

        static string Names(List<string> names)
        {
            var first = string.Join(", ", names.Take(3));
            return names.Count > 3 ? Strings.Get("AndMore", first, names.Count - 3) : first;
        }
    }

    // ---------- Voice intros ----------

    private async void OnEditIntro(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } f) return;
        Play(null);
        var dialog = new IntroDialog(f, PickOneAsync) { XamlRoot = Layout.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.Result is null) return;
        f.Intro = new Song(FileNames.Intro, dialog.Result);
        Changed();
    }

    private void OnPlayIntro(object sender, RoutedEventArgs e) =>
        Toggle(Selected!.Intro!);

    private void OnRemoveIntro(object sender, RoutedEventArgs e)
    {
        Play(null);
        Selected!.Intro = null;
        Changed();
    }

    private async void OnAllIntros(object sender, RoutedEventArgs e)
    {
        var todo = _root!.Flatten().Where(f => f.Intro is null && f.Songs.Count > 0).ToList();
        var voice = Audio.Voices().FirstOrDefault();
        if (todo.Count == 0) { Show(InfoBarSeverity.Informational, Strings.Get("AllHaveIntro")); return; }
        if (voice is null) { Show(InfoBarSeverity.Error, Strings.Get("NoVoice")); return; }
        SetBusy(Strings.Get("CreatingIntros"));
        try
        {
            for (var i = 0; i < todo.Count; i++)
            {
                Report(new(todo[i].Title, (double)i / todo.Count));
                todo[i].Intro = new Song(FileNames.Intro,
                    await Audio.SpeakAsync(Audio.IntroText(todo[i], Audio.IsFrench(voice), false), voice, 0.9));
            }
            Show(InfoBarSeverity.Success, Strings.Get("IntrosCreated", todo.Count, voice.DisplayName));
        }
        catch (Exception ex) { Show(InfoBarSeverity.Error, Strings.Get("IntroFailed", ex.Message)); }
        SetBusy(null);
        Changed();
    }

    private async void OnSimulate(object sender, RoutedEventArgs e)
    {
        Play(null);
        await new SimulatorDialog(_root!) { XamlRoot = Layout.XamlRoot }.ShowAsync();
    }

    // ---------- Save, back up, eject ----------

    private async void OnSave(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task<bool> SaveAsync()
    {
        if (_card is not { } card || _root is not { } root) return false;
        Play(null);
        Info.IsOpen = false;
        SetBusy(Strings.Get("Saving"));
        var progress = new Progress<SaveProgress>(Report);
        var store = StoreFor(card.Root);
        var selected = Selected?.Name;
        try
        {
            var inOrder = await Task.Run(() =>
            {
                if (!Directory.Exists(store)) BackUp(card, store, progress);
                return card.Save(root, Path.Combine(store, $"Removed {DateTime.Now:yyyy-MM-dd HH.mm.ss}"), progress);
            });
            SetBusy(null);
            OpenCard();
            FolderList.SelectedItem = _folders.FirstOrDefault(f => f.Name == selected) ?? FolderList.SelectedItem;
            if (inOrder) Show(InfoBarSeverity.Success, Strings.Get("SavedOrderOk"));
            else Show(InfoBarSeverity.Warning, Strings.Get("SavedOrderUnknown"));
            return true;
        }
        catch (Exception ex)
        {
            SetBusy(null);
            // With a staging folder present the card was already being changed: reload to finish that work.
            if (!Directory.Exists(card.Root) || Directory.Exists(Path.Combine(card.Root, Card.Staging))) OpenCard();
            Show(InfoBarSeverity.Error, Strings.Get("NotSaved", ex.Message));
            return false;
        }
    }

    private static string StoreFor(string root)
    {
        GetVolumeInformation(Path.GetPathRoot(root)!, null, 0, out var serial, out _, out _, null, 0);
        return Path.Combine(PcStore, $"Card {serial:X8}");
    }

    /// <summary>Copies under a temporary name first, so a half-finished backup never passes for a complete one.</summary>
    private static void BackUp(Card card, string store, IProgress<SaveProgress> progress)
    {
        var partial = store + " (unfinished)";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);
        Directory.CreateDirectory(partial);
        card.Backup(partial, progress);
        Directory.CreateDirectory(store);
        Directory.Move(partial, Path.Combine(store, $"Backup {DateTime.Now:yyyy-MM-dd HH.mm.ss}"));
    }

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        var card = _card!;
        SetBusy(Strings.Get("BackingUpCard"));
        var progress = new Progress<SaveProgress>(Report);
        try
        {
            var store = StoreFor(card.Root);
            await Task.Run(() => BackUp(card, store, progress));
            Show(InfoBarSeverity.Success, Strings.Get("BackedUp", store));
        }
        catch (Exception ex) { Show(InfoBarSeverity.Error, Strings.Get("BackupFailed", ex.Message)); }
        SetBusy(null);
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        if (await AskAsync(Strings.Get("UndoAllAsk"), Strings.Get("UndoAllText"), Strings.Get("UndoAll"))) OpenCard();
    }

    private async void OnEject(object sender, RoutedEventArgs e)
    {
        Play(null);
        var drive = Path.GetPathRoot(_card!.Root)!;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            shell.NameSpace(17).ParseName(drive[..2]).InvokeVerb("Eject"); // 17 = This PC
        }
        catch (Exception ex) { Show(InfoBarSeverity.Error, Strings.Get("EjectFailed", ex.Message)); return; }
        for (var i = 0; i < 20 && Directory.Exists(drive); i++) await Task.Delay(250);
        RefreshCards();
        if (Directory.Exists(drive)) Show(InfoBarSeverity.Warning, Strings.Get("EjectBusy"));
        else Show(InfoBarSeverity.Success, Strings.Get("EjectDone"));
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing || (!_changed && !_busy)) return;
        args.Cancel = true;
        if (_busy) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Layout.XamlRoot, Title = Strings.Get("SaveAsk"),
            PrimaryButtonText = Strings.Get("Save"), SecondaryButtonText = Strings.Get("DontSave"), CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult answer;
        try { answer = await dialog.ShowAsync(); }
        catch (COMException) { return; } // another dialog is open
        if (answer == ContentDialogResult.None || (answer == ContentDialogResult.Primary && !await SaveAsync())) return;
        _closing = true;
        Close();
    }

    // ---------- Helpers ----------

    /// <summary>What the real player would play in a folder: the intro, then every song that is not hidden.</summary>
    private static List<Song> Playable(Folder? f) => f?.AllSongs.Where(x => !x.Hidden).ToList() ?? [];

    /// <summary>Plays a song of the selected folder, or stops and releases the file when given null.</summary>
    private void Play(Song? song, Folder? folder = null)
    {
        var last = _playing;
        _playing = song;
        _playingIn = song is null ? null : folder ?? Selected;
        if (last is not null) last.Playing = false;
        if (song is null) Player.Stop();
        else Player.Play(song.SourcePath, $"{(song == _playingIn!.Intro ? Strings.Get("VoiceIntro") : song.Name)}  ·  {_playingIn.Title}");
    }

    private void Toggle(Song song)
    {
        if (song != _playing || Player.Path is null) Play(song);
        else if (Player.IsPlaying) Player.Pause();
        else Player.Resume();
    }

    private void Skip(int by)
    {
        var list = Playable(_playingIn ?? Selected);
        var i = _playing is null ? -1 : list.IndexOf(_playing);
        // A hidden or removed song is not in the list: carry on from the start of the folder.
        var next = i < 0 ? 0 : i + by;
        Play(next >= 0 && next < list.Count ? list[next] : null, _playingIn);
    }

    private void ShowPlaying()
    {
        if (_playing is not null) _playing.Playing = Player.IsPlaying;
        IntroPlay.Content = Selected?.Intro is { Playing: true } ? Strings.Get("Pause") : Strings.Get("Listen");
    }

    private void SetBusy(string? title)
    {
        _busy = title is not null;
        Busy.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        BusyTitle.Text = title ?? "";
        BusyText.Text = "";
        BusyBar.Value = 0;
    }

    private void Report(SaveProgress p)
    {
        BusyText.Text = p.Message;
        BusyBar.Value = p.Fraction;
    }

    private void Show(InfoBarSeverity severity, string message)
    {
        Info.Severity = severity;
        Info.Message = message;
        Info.IsOpen = true;
    }

    private FileOpenPicker NewPicker()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        foreach (var x in Audio.SupportedExtensions) picker.FileTypeFilter.Add(x);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return picker;
    }

    private async Task<string?> PickOneAsync() => (await NewPicker().PickSingleFileAsync())?.Path;

    private async Task<bool> AskAsync(string title, string text, string yes) =>
        await new ContentDialog
        {
            XamlRoot = Layout.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes, CloseButtonText = Strings.Get("Cancel"), DefaultButton = ContentDialogButton.Close,
        }.ShowAsync() == ContentDialogResult.Primary;

    private async Task<string?> AskTextAsync(string title, string value, string yes)
    {
        var box = new TextBox { Text = value, PlaceholderText = Strings.Get("Name"), MaxLength = 100 };
        box.Loaded += (_, _) => box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Layout.XamlRoot, Title = title, Content = box,
            PrimaryButtonText = yes, CloseButtonText = Strings.Get("Cancel"), DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = value.Length > 0,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(string root, char[]? name, int nameSize, out uint serial, out uint maxComponent,
        out uint flags, char[]? fs, int fsSize);
}
