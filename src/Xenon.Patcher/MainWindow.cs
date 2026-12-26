using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Xenon.Core.Mods;
using Xenon.Core.Packages;
using Xenon.Core.Patching;
using Xenon.Core.Scanning;

namespace Xenon.Patcher;

public sealed class MainWindow : Window
{
    private static readonly IBrush PageBrush = Brush.Parse("#0E131A");
    private static readonly IBrush CardBrush = Brush.Parse("#171F29");
    private static readonly IBrush CardBorderBrush = Brush.Parse("#273240");
    private static readonly IBrush TextBrush = Brush.Parse("#E7EEF5");
    private static readonly IBrush MutedBrush = Brush.Parse("#94A4B5");
    private static readonly IBrush AccentBrush = Brush.Parse("#49D6C4");
    private static readonly IBrush DangerBrush = Brush.Parse("#F07A7A");
    private static readonly IBrush WarnBrush = Brush.Parse("#E8B35A");
    private static readonly IBrush OkayBrush = Brush.Parse("#6ED49A");

    private readonly TextBox _gameBox;
    private readonly TextBlock _installText;
    private readonly TextBlock _statusDetail;
    private readonly Border _statusPill;
    private readonly TextBlock _statusPillText;
    private readonly TextBlock _resultText;
    private readonly TextBlock _bepInExChoice;
    private readonly Button _bepInExButton;
    private readonly Button _patchButton;
    private readonly Button _unpatchButton;
    private readonly ProgressBar _progress;
    private readonly TextBlock _modsInfo;
    private readonly StackPanel _modsPanel;
    private readonly Button _openModsButton;
    private readonly TextBox _logBox;
    private readonly TextBlock _logPathText;
    private readonly StringBuilder _log = new();

    private PatcherStatus _status = PatcherStatus.NotPatched;
    private bool _busy;
    private string? _localBepInExZip;

    public MainWindow()
    {
        Title = "XenonPatcher - Nuclear Option mod patcher";
        Width = 1060;
        Height = 760;
        MinWidth = 880;
        MinHeight = 620;
        Background = PageBrush;

        _gameBox = new TextBox { Watermark = @"C:\Program Files (x86)\Steam\steamapps\common\Nuclear Option", MinWidth = 460, VerticalAlignment = VerticalAlignment.Center };
        _installText = new TextBlock { Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        _statusPillText = new TextBlock { Foreground = PageBrush, FontWeight = FontWeight.SemiBold, FontSize = 12 };
        _statusPill = new Border
        {
            Background = MutedBrush,
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(12, 4),
            Child = _statusPillText,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusDetail = new TextBlock { Foreground = TextBrush, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        _resultText = new TextBlock { Foreground = TextBrush, TextWrapping = TextWrapping.Wrap, FontSize = 13, MinHeight = 20 };
        _bepInExChoice = new TextBlock { Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        _bepInExButton = MakeButton("Use local BepInEx 5 zip...", false);
        _patchButton = MakeButton("Patch game", true);
        _unpatchButton = MakeButton("Clean unpatch", false);
        _progress = new ProgressBar { IsIndeterminate = true, IsVisible = false, Height = 4, Foreground = AccentBrush };
        _modsInfo = new TextBlock { Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        _modsPanel = new StackPanel { Spacing = 10 };
        _openModsButton = MakeButton("Open mods folder", false);
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas,Menlo,monospace"),
            FontSize = 12,
            Background = Brush.Parse("#0A0F15"),
            Foreground = TextBrush,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12)
        };
        _logPathText = new TextBlock { Foreground = MutedBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap };

        Content = BuildLayout();

        _patchButton.Click += async (_, _) => await RunOperationAsync(patch: true);
        _unpatchButton.Click += async (_, _) => await RunOperationAsync(patch: false);
        _bepInExButton.Click += async (_, _) => await ChooseBepInExAsync();
        _openModsButton.Click += (_, _) => OpenModsFolder();

        var detectButton = MakeButton("Auto-detect", false);
        detectButton.Click += (_, _) =>
        {
            var found = GameDetector.FindSteamInstall();
            if (found == null)
            {
                _resultText.Text = "No Steam install was found automatically. Use Browse and choose the folder that contains NuclearOption.exe.";
                _resultText.Foreground = WarnBrush;
            }
            else
            {
                _gameBox.Text = found;
                RefreshAll();
            }
        };
        var browseButton = MakeButton("Browse...", false);
        browseButton.Click += async (_, _) => await BrowseGameAsync();
        var refreshButton = MakeButton("Refresh", false);
        refreshButton.Click += (_, _) => RefreshAll();

        // Rebuild the game row with the detected buttons wired above.
        if (_gameRow != null)
        {
            _gameRow.Children.Add(browseButton);
            _gameRow.Children.Add(detectButton);
            _gameRow.Children.Add(refreshButton);
        }
        _gameBox.LostFocus += (_, _) => RefreshAll();

        var initial = GameDetector.FindSteamInstall();
        if (!string.IsNullOrEmpty(initial)) _gameBox.Text = initial;
        AppendLog("XenonPatcher ready. Payload folder: " + PayloadDirectory);
        if (string.IsNullOrEmpty(initial)) AppendLog("Nuclear Option was not detected automatically. Choose its folder, then press Patch game.");
        RefreshAll();
    }

    private static string PayloadDirectory => Path.Combine(AppContext.BaseDirectory, "Payload");

    private StackPanel? _gameRow;

    private Control BuildLayout()
    {
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            Margin = new Thickness(26, 22, 26, 16)
        };

        // Header
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock { Text = "XENONPATCHER", FontSize = 28, FontWeight = FontWeight.Bold, Foreground = TextBrush, LetterSpacing = 2 });
        header.Children.Add(new TextBlock
        {
            Text = "Installs BepInEx 5 and the Xenon loader for Nuclear Option, with a full backup record and a one-button clean unpatch.",
            Foreground = MutedBrush,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Game selection card
        var gameCard = Card();
        var gameStack = new StackPanel { Spacing = 10 };
        gameStack.Children.Add(new TextBlock { Text = "NUCLEAR OPTION FOLDER", Foreground = AccentBrush, FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1 });
        _gameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _gameRow.Children.Add(_gameBox);
        gameStack.Children.Add(_gameRow);
        gameStack.Children.Add(_installText);
        gameCard.Child = gameStack;
        gameCard.Margin = new Thickness(0, 16, 0, 12);
        Grid.SetRow(gameCard, 1);
        root.Children.Add(gameCard);

        // Tabs
        var tabs = new TabControl
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(0)
        };
        tabs.Items.Add(new TabItem { Header = "1. Patch game", Content = BuildPatchTab() });
        tabs.Items.Add(new TabItem { Header = "2. Installed mods", Content = BuildModsTab() });
        tabs.Items.Add(new TabItem { Header = "3. Log", Content = BuildLogTab() });
        Grid.SetRow(tabs, 2);
        root.Children.Add(tabs);

        // Footer
        var footer = new TextBlock
        {
            Text = "XenonPatcher never deletes or replaces a game file without first copying it into XenonPatcher/backups/baseline. Close the game before patching or unpatching.",
            Foreground = MutedBrush,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 10, 2, 0)
        };
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        return root;
    }

    private Control BuildPatchTab()
    {
        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };

        var statusCard = Card();
        var statusGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        _statusPill.Margin = new Thickness(0, 0, 14, 0);
        statusGrid.Children.Add(_statusPill);
        Grid.SetColumn(_statusPill, 0);
        Grid.SetRowSpan(_statusPill, 2);
        _statusDetail.Margin = new Thickness(0, 2, 0, 6);
        statusGrid.Children.Add(_statusDetail);
        Grid.SetColumn(_statusDetail, 1);
        Grid.SetRow(_statusDetail, 0);
        _resultText.Margin = new Thickness(0, 2, 0, 0);
        statusGrid.Children.Add(_resultText);
        Grid.SetColumn(_resultText, 1);
        Grid.SetRow(_resultText, 1);
        statusCard.Child = statusGrid;
        panel.Children.Add(statusCard);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        _patchButton.Padding = new Thickness(22, 10);
        _unpatchButton.Padding = new Thickness(18, 10);
        actions.Children.Add(_patchButton);
        actions.Children.Add(_unpatchButton);
        panel.Children.Add(actions);
        panel.Children.Add(_progress);

        var bepRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        bepRow.Children.Add(_bepInExButton);
        bepRow.Children.Add(_bepInExChoice);
        panel.Children.Add(bepRow);

        var notes = Card();
        var noteStack = new StackPanel { Spacing = 6 };
        noteStack.Children.Add(new TextBlock { Text = "WHAT THE PATCH DOES", Foreground = AccentBrush, FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1 });
        foreach (var line in new[]
        {
            "1. Reads the game version from NuclearOption_Data/globalgamemanagers and accepts only Nuclear Option 0.35.x with Unity 6000.3.",
            "2. Downloads the official BepInEx 5.4.23.6 x64 archive and checks its SHA-256, or uses the local zip you choose.",
            "3. Copies every existing file it will replace (for example changelog.txt or winhttp.dll) into XenonPatcher/backups/baseline and keeps a journal.",
            "4. Installs BepInEx plus the Xenon loader into BepInEx/plugins/Xenon. Mods go in the mods folder next to NuclearOption.exe.",
            "5. Clean unpatch restores every original file, removes every file and empty folder XenonPatcher created, and keeps a clear log.",
            "If another BepInEx or winhttp.dll is already present and was not installed by XenonPatcher, the patch refuses to touch it."
        })
        {
            noteStack.Children.Add(new TextBlock { Text = line, Foreground = TextBrush, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        }
        notes.Child = noteStack;
        panel.Children.Add(notes);
        return new ScrollViewer { Content = panel };
    }

    private Control BuildModsTab()
    {
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 14, 0, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var refresh = MakeButton("Refresh", false);
        refresh.Click += (_, _) => RefreshMods();
        _openModsButton.Click += (_, _) => { };
        top.Children.Add(refresh);
        top.Children.Add(_openModsButton);
        panel.Children.Add(top);
        panel.Children.Add(_modsInfo);
        panel.Children.Add(new ScrollViewer { Content = _modsPanel });
        return panel;
    }

    private Control BuildLogTab()
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(0, 14, 0, 0) };
        grid.Children.Add(_logBox);
        _logPathText.Margin = new Thickness(2, 8, 2, 0);
        grid.Children.Add(_logPathText);
        Grid.SetRow(_logPathText, 1);
        return grid;
    }

    private static Border Card() => new()
    {
        Background = CardBrush,
        BorderBrush = CardBorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(16)
    };

    private static Button MakeButton(string text, bool primary) => new()
    {
        Content = text,
        Background = primary ? AccentBrush : Brush.Parse("#24303E"),
        Foreground = primary ? PageBrush : TextBrush,
        FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
        Padding = new Thickness(14, 7),
        CornerRadius = new CornerRadius(7),
        BorderThickness = new Thickness(0)
    };

    private void RefreshAll()
    {
        var gameDir = _gameBox.Text?.Trim() ?? string.Empty;
        var install = GameDetector.Inspect(gameDir);
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            _installText.Text = "Choose the folder that contains NuclearOption.exe (usually Steam/steamapps/common/Nuclear Option).";
        }
        else if (!install.IsValid)
        {
            _installText.Text = "Not a usable Nuclear Option folder: " + string.Join(" ", install.Errors);
        }
        else
        {
            var supported = install.IsSupportedVersion ? "Supported version." : "UNSUPPORTED VERSION - patching is disabled.";
            _installText.Text = $"{install.VersionLine} - {supported}";
        }

        if (!install.IsValid)
        {
            _status = PatcherStatus.NotPatched;
            _statusDetail.Text = "Select a valid Nuclear Option folder to patch it.";
            SetStatusPill(_status);
            SetButtons();
            _modsInfo.Text = "Select a valid game folder to see its mods folder.";
            _modsPanel.Children.Clear();
            if (!_busy) { _resultText.Text = string.Empty; _resultText.Foreground = TextBrush; }
            _logPathText.Text = "Log files are written to <game>/XenonPatcher/logs after the first operation.";
            return;
        }

        var engine = new PatcherEngine(install.GameDirectory, PayloadDirectory, _localBepInExZip);
        _status = engine.CheckStatus(out var detail);
        _statusDetail.Text = detail;
        SetStatusPill(_status);
        _logPathText.Text = "Operation logs: " + engine.LogDirectory + "   |   Backup record: " + engine.BackupDirectory;
        SetButtons();
        RefreshMods();
    }

    private void SetStatusPill(PatcherStatus status)
    {
        switch (status)
        {
            case PatcherStatus.Installed:
                _statusPill.Background = OkayBrush;
                _statusPillText.Text = "PATCHED";
                break;
            case PatcherStatus.NeedsCleanup:
                _statusPill.Background = WarnBrush;
                _statusPillText.Text = "NEEDS CLEANUP";
                break;
            case PatcherStatus.ForeignBepInEx:
                _statusPill.Background = DangerBrush;
                _statusPillText.Text = "OTHER BEPINEX FOUND";
                break;
            default:
                _statusPill.Background = MutedBrush;
                _statusPillText.Text = "NOT PATCHED";
                break;
        }
    }

    private void SetButtons()
    {
        _patchButton.IsEnabled = !_busy && _status == PatcherStatus.NotPatched;
        _unpatchButton.IsEnabled = !_busy && (_status == PatcherStatus.Installed || _status == PatcherStatus.NeedsCleanup);
        _bepInExButton.IsEnabled = !_busy;
        _progress.IsVisible = _busy;
    }

    private void RefreshMods()
    {
        _modsPanel.Children.Clear();
        var gameDir = _gameBox.Text?.Trim() ?? string.Empty;
        var install = GameDetector.Inspect(gameDir);
        if (!install.IsValid)
        {
            _modsInfo.Text = "Select a valid Nuclear Option folder to see its mods.";
            _openModsButton.IsEnabled = false;
            return;
        }
        _openModsButton.IsEnabled = true;
        try
        {
            var store = new ModStore(install.GameDirectory, install.GameVersion);
            var mods = store.List();
            if (mods.Count == 0)
            {
                _modsInfo.Text = $"No .xen files yet. Put mods in {store.ModsDirectory} (Xenon can export them there).";
                _modsPanel.Children.Add(new TextBlock { Text = "The mods folder is created next to NuclearOption.exe. Each .xen file is one mod.", Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
                return;
            }
            _modsInfo.Text = $"{mods.Count} mod file(s) in {store.ModsDirectory}. A disabled mod is renamed to .xen.disabled. Restart the game to apply a change.";
            foreach (var mod in mods) _modsPanel.Children.Add(BuildModCard(store, mod));
        }
        catch (Exception ex)
        {
            _modsInfo.Text = "Could not read the mods folder: " + ex.Message;
        }
    }

    private Control BuildModCard(ModStore store, XenModFileInfo mod)
    {
        var card = Card();
        card.Padding = new Thickness(14);
        card.Margin = new Thickness(0, 0, 8, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };

        var toggle = MakeButton(mod.Enabled ? "Enabled" : "Disabled", mod.Enabled);
        toggle.MinWidth = 92;
        toggle.Margin = new Thickness(0, 0, 14, 0);
        toggle.VerticalAlignment = VerticalAlignment.Top;
        toggle.Click += (_, _) =>
        {
            if (installVersion() is not string version) return;
            var result = store.SetFileNameEnabled(mod, !mod.Enabled);
            _resultText.Text = result.Message;
            _resultText.Foreground = result.Success ? OkayBrush : DangerBrush;
            AppendLog(result.Message);
            RefreshMods();
        };
        grid.Children.Add(toggle);

        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(new TextBlock
        {
            Text = $"{(string.IsNullOrWhiteSpace(mod.Name) ? mod.FileName : mod.Name)} {mod.Version}",
            Foreground = TextBrush,
            FontWeight = FontWeight.SemiBold,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap
        });
        text.Children.Add(new TextBlock
        {
            Text = $"{mod.Id} | by {mod.Author} | for game {mod.GameVersion} | {mod.FileName} | {mod.EntryCount} entries",
            Foreground = MutedBrush,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(mod.Description))
            text.Children.Add(new TextBlock { Text = mod.Description!, Foreground = TextBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        if (!mod.Valid && !string.IsNullOrWhiteSpace(mod.Error))
            text.Children.Add(new TextBlock { Text = "Problem: " + mod.Error, Foreground = DangerBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        else if (!mod.Enabled)
            text.Children.Add(new TextBlock { Text = "Disabled. The loader ignores this file until it is enabled.", Foreground = WarnBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        foreach (var issue in mod.Issues.Where(i => i.Severity == XenIssueSeverity.Warning).Take(3))
            text.Children.Add(new TextBlock { Text = "Warning: " + issue.Message, Foreground = WarnBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });

        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        card.Child = grid;
        return card;

        string? installVersion() => GameDetector.Inspect(_gameBox.Text ?? string.Empty).GameVersion;
    }

    private PatcherEngine? CreateEngine(out string error)
    {
        error = string.Empty;
        var gameDir = _gameBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(gameDir)) { error = "Choose the Nuclear Option folder first."; return null; }
        if (!Directory.Exists(PayloadDirectory) || !File.Exists(Path.Combine(PayloadDirectory, PatcherConstants.LoaderFileName)))
        {
            error = "The loader payload is missing. Expected " + PatcherConstants.LoaderFileName + " in " + PayloadDirectory + ". Rebuild with tools/make-payload.sh or reinstall XenonPatcher.";
            return null;
        }
        if (_localBepInExZip != null && !File.Exists(_localBepInExZip)) { error = "The selected local BepInEx zip no longer exists: " + _localBepInExZip; return null; }
        return new PatcherEngine(gameDir, PayloadDirectory, _localBepInExZip);
    }

    private async Task RunOperationAsync(bool patch)
    {
        if (_busy) return;
        var engine = CreateEngine(out var error);
        if (engine == null)
        {
            _resultText.Text = error;
            _resultText.Foreground = DangerBrush;
            AppendLog("ERROR: " + error);
            return;
        }

        _busy = true;
        SetButtons();
        _resultText.Text = patch ? "Patching. Checking version, backing up files and installing..." : "Cleaning up. Restoring backups...";
        _resultText.Foreground = TextBrush;
        AppendLog("=== " + (patch ? "Patch" : "Clean unpatch") + " started ===");
        try
        {
            PatcherResult result = await Task.Run(() => patch
                ? engine.Patch(line => Dispatcher.UIThread.Post(() => AppendLog(line)))
                : engine.Unpatch(line => Dispatcher.UIThread.Post(() => AppendLog(line))));
            AppendLog("=== Result: " + result.Message);
            _resultText.Text = result.Message;
            _resultText.Foreground = result.Success ? OkayBrush : DangerBrush;
            if (result.Leftovers.Count > 0) AppendLog("Left in place: " + string.Join("; ", result.Leftovers));
            if (!string.IsNullOrEmpty(result.LogPath)) AppendLog("Log file: " + result.LogPath);
        }
        catch (Exception ex)
        {
            _resultText.Text = "Unexpected error: " + ex.Message;
            _resultText.Foreground = DangerBrush;
            AppendLog("ERROR: " + ex);
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task BrowseGameAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the Nuclear Option folder", AllowMultiple = false });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (!string.IsNullOrEmpty(path)) { _gameBox.Text = path; RefreshAll(); }
        }
        catch (Exception ex)
        {
            AppendLog("Folder picker failed: " + ex.Message);
        }
    }

    private async Task ChooseBepInExAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the official BepInEx 5.4.23.6 x64 zip",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Zip archive") { Patterns = new[] { "*.zip" } } }
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(path)) return;
            _localBepInExZip = path;
            _bepInExChoice.Text = "Local archive: " + Path.GetFileName(path) + " (XenonPatcher logs whether its SHA-256 matches the official release).";
            AppendLog("Local BepInEx archive selected: " + path);
        }
        catch (Exception ex)
        {
            AppendLog("File picker failed: " + ex.Message);
        }
    }

    private void OpenModsFolder()
    {
        try
        {
            var gameDir = _gameBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(gameDir)) return;
            var mods = new ModStore(gameDir).EnsureModsDirectory();
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + mods + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog("Could not open the mods folder: " + ex.Message);
        }
    }

    private void AppendLog(string line)
    {
        _log.AppendLine(line);
        _logBox.Text = _log.ToString();
        _logBox.CaretIndex = _logBox.Text?.Length ?? 0;
    }
}
