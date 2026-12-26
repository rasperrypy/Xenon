using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Xenon.Core.Editing;
using Xenon.Core.Mods;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Editor.Workshop;
using Xenon.GameScanner;

namespace Xenon.Editor;

public sealed class MainWindow : Window
{
    private static readonly IBrush PageBrush = Brush.Parse("#0E131A");
    private static readonly IBrush CardBrush = Brush.Parse("#171F29");
    private static readonly IBrush CardBorderBrush = Brush.Parse("#273240");
    private static readonly IBrush TextBrush = Brush.Parse("#E7EEF5");
    private static readonly IBrush MutedBrush = Brush.Parse("#94A4B5");
    private static readonly IBrush AccentBrush = Brush.Parse("#49D6C4");
    private static readonly IBrush AccentTextBrush = Brush.Parse("#0E131A");
    private static readonly IBrush ButtonBrush = Brush.Parse("#24303E");
    private static readonly IBrush InputBrush = Brush.Parse("#0C1219");
    private static readonly IBrush ModifiedBrush = Brush.Parse("#3B331E");
    private static readonly IBrush DangerBrush = Brush.Parse("#F07A7A");
    private static readonly IBrush WarnBrush = Brush.Parse("#E8B35A");
    private static readonly IBrush OkayBrush = Brush.Parse("#6ED49A");
    private static readonly FontFamily MonoFont = new("Consolas,Menlo,monospace");

    private readonly TextBox _gameBox = new() { Watermark = @"C:\Program Files (x86)\Steam\steamapps\common\Nuclear Option", MinWidth = 420, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _mockCheck = new() { Content = "Mock catalog (test folder)", VerticalAlignment = VerticalAlignment.Center, Foreground = MutedBrush };
    private readonly TextBlock _gameInfo = new() { Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Button _browseButton = MakeButton("Browse...");
    private readonly Button _detectButton = MakeButton("Auto-detect");
    private readonly Button _scanButton = MakeButton("Scan game", true);
    private readonly Button _newButton = MakeButton("New mod", true);
    private readonly Button _openButton = MakeButton("Open .xen...");
    private readonly Button _settingsButton = MakeButton("Mod settings...");
    private readonly Button _saveButton = MakeButton("Save");
    private readonly Button _saveAsButton = MakeButton("Save as...");
    private readonly Button _validateButton = MakeButton("Validate");
    private readonly Button _workshopButton = MakeButton("3D Workshop", true);
    private readonly TextBlock _modTitle = new() { Foreground = TextBrush, FontWeight = FontWeight.SemiBold, FontSize = 15 };
    private readonly TextBlock _modSubtitle = new() { Foreground = MutedBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _modsTabButton = MakeButton("My mod (0)");
    private readonly Button _contentTabButton = MakeButton("Game content (0)");
    private readonly ComboBox _kindCombo = new() { ItemsSource = new[] { "All kinds", "Aircraft", "Missiles", "Vehicles", "Weapons", "Maps" }, SelectedIndex = 0, MinWidth = 120 };
    private readonly TextBox _searchBox = new() { Watermark = "Search name or key", MinWidth = 120 };
    private readonly ListBox _modsList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly ListBox _contentList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly StackPanel _contentFilters = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private readonly StackPanel _rightHeader = new() { Spacing = 6 };
    private readonly StackPanel _rightBody = new() { Spacing = 10, Margin = new Thickness(0, 12, 6, 12) };
    private readonly Border _issuesBox = new() { Background = Brush.Parse("#101820"), BorderBrush = CardBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7), IsVisible = false };
    private readonly TextBlock _issuesText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _statusText = new() { Text = "Ready. Scan your Nuclear Option folder to begin.", Foreground = MutedBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 2, 0) };

    private XenModDraft? _draft;
    private GameCatalog? _catalog;
    private GameInstall? _install;
    private bool _scanning;
    private int _leftTab; // 0 = my mod, 1 = game content
    private string? _selectedDraftId;
    private string? _selectedCatalogId;
    private bool _suppressSelection;

    public MainWindow()
    {
        Title = "XENON - Nuclear Option mod editor";
        Width = 1420;
        Height = 900;
        MinWidth = 1120;
        MinHeight = 720;
        Background = PageBrush;

        Content = BuildLayout();
        WireEvents();
        RefreshModHeader();
        RefreshLeft();
        ShowWelcome();
        ClearIssues();

        Opened += async (_, _) =>
        {
            var found = GameDetector.FindSteamInstall();
            if (!string.IsNullOrEmpty(found))
            {
                _gameBox.Text = found;
                await ScanAsync();
            }
        };
    }

    // ------------------------------------------------------------------ layout

    private Control BuildLayout()
    {
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"),
            Margin = new Thickness(22, 18, 22, 12)
        };

        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(new TextBlock { Text = "XENON", FontSize = 28, FontWeight = FontWeight.Bold, Foreground = TextBrush, LetterSpacing = 3 });
        header.Children.Add(new TextBlock
        {
            Text = "Nuclear Option mod editor. Scan the installed game, change values or clone entries into a new .xen package, then save it to the game's mods folder.",
            Foreground = MutedBrush,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Game selection
        var gameCard = Card();
        gameCard.Margin = new Thickness(0, 12, 0, 8);
        var gameStack = new StackPanel { Spacing = 7 };
        gameStack.Children.Add(new TextBlock { Text = "GAME FOLDER (READ-ONLY SCAN)", Foreground = AccentBrush, FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1 });
        var gameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        gameRow.Children.Add(_gameBox);
        gameRow.Children.Add(_browseButton);
        gameRow.Children.Add(_detectButton);
        gameRow.Children.Add(_scanButton);
        gameRow.Children.Add(_mockCheck);
        gameStack.Children.Add(gameRow);
        gameStack.Children.Add(_gameInfo);
        gameCard.Child = gameStack;
        Grid.SetRow(gameCard, 1);
        root.Children.Add(gameCard);

        // Project toolbar
        var projectCard = Card();
        projectCard.Padding = new Thickness(14, 10);
        projectCard.Margin = new Thickness(0, 0, 0, 8);
        var projectGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var modStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        modStack.Children.Add(_modTitle);
        modStack.Children.Add(_modSubtitle);
        projectGrid.Children.Add(modStack);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        _newButton.Padding = new Thickness(12, 6);
        _openButton.Padding = new Thickness(12, 6);
        _settingsButton.Padding = new Thickness(12, 6);
        _saveButton.Padding = new Thickness(12, 6);
        _saveAsButton.Padding = new Thickness(12, 6);
        _validateButton.Padding = new Thickness(12, 6);
        _workshopButton.Padding = new Thickness(12, 6);
        buttons.Children.Add(_newButton);
        buttons.Children.Add(_openButton);
        buttons.Children.Add(_settingsButton);
        buttons.Children.Add(_saveButton);
        buttons.Children.Add(_saveAsButton);
        buttons.Children.Add(_validateButton);
        buttons.Children.Add(_workshopButton);
        Grid.SetColumn(buttons, 1);
        projectGrid.Children.Add(buttons);
        projectCard.Child = projectGrid;
        Grid.SetRow(projectCard, 2);
        root.Children.Add(projectCard);

        // Main content
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("350,*"), ColumnSpacing = 10 };
        main.Children.Add(BuildLeftPanel());
        main.Children.Add(BuildRightPanel());
        Grid.SetColumn((Control)main.Children[1], 1);
        Grid.SetRow(main, 3);
        root.Children.Add(main);

        Grid.SetRow(_statusText, 4);
        root.Children.Add(_statusText);
        return root;
    }

    private Control BuildLeftPanel()
    {
        var card = Card();
        card.Padding = new Thickness(10);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _modsTabButton.Padding = new Thickness(10, 6);
        _contentTabButton.Padding = new Thickness(10, 6);
        tabs.Children.Add(_modsTabButton);
        tabs.Children.Add(_contentTabButton);
        grid.Children.Add(tabs);

        _contentFilters.Children.Add(_kindCombo);
        _contentFilters.Children.Add(_searchBox);
        _contentFilters.Margin = new Thickness(0, 8, 0, 4);
        Grid.SetRow(_contentFilters, 1);
        grid.Children.Add(_contentFilters);

        var listHost = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        _modsList.ItemTemplate = new FuncDataTemplate<DraftRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        _contentList.ItemTemplate = new FuncDataTemplate<CatalogRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        _modsList.SelectionMode = SelectionMode.Single;
        _contentList.SelectionMode = SelectionMode.Single;
        listHost.Children.Add(_modsList);
        listHost.Children.Add(_contentList);
        Grid.SetRow(listHost, 2);
        grid.Children.Add(listHost);

        card.Child = grid;
        return card;
    }

    private Control BuildRightPanel()
    {
        var card = Card();
        card.Padding = new Thickness(16, 14, 10, 12);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(_rightHeader);

        var scroll = new ScrollViewer { Content = _rightBody, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        _issuesBox.Child = new ScrollViewer { Content = _issuesText, MaxHeight = 110, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _issuesBox.Margin = new Thickness(0, 4, 6, 0);
        Grid.SetRow(_issuesBox, 2);
        grid.Children.Add(_issuesBox);

        card.Child = grid;
        return card;
    }

    private static Control BuildListRow(string title, string subtitle)
    {
        var stack = new StackPanel { Margin = new Thickness(4, 5), Spacing = 1 };
        stack.Children.Add(new TextBlock { Text = title, Foreground = TextBrush, FontWeight = FontWeight.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        stack.Children.Add(new TextBlock { Text = subtitle, Foreground = MutedBrush, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        return stack;
    }

    private static Border Card() => new()
    {
        Background = CardBrush,
        BorderBrush = CardBorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14)
    };

    private static Button MakeButton(string text, bool primary = false) => new()
    {
        Content = text,
        Background = primary ? AccentBrush : ButtonBrush,
        Foreground = primary ? AccentTextBrush : TextBrush,
        FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
        Padding = new Thickness(12, 6),
        CornerRadius = new CornerRadius(7),
        BorderThickness = new Thickness(0)
    };

    private static TextBlock Label(string text, double size = 12, IBrush? color = null, bool bold = false, bool wrap = true, bool mono = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = color ?? TextBrush,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        FontFamily = mono ? MonoFont : FontFamily.Default
    };

    // ------------------------------------------------------------------ events

    private void WireEvents()
    {
        _browseButton.Click += async (_, _) => await BrowseGameAsync();
        _detectButton.Click += async (_, _) =>
        {
            var found = GameDetector.FindSteamInstall();
            if (found == null) { SetStatus("No Steam install was found automatically. Use Browse to choose the folder with NuclearOption.exe.", true); return; }
            _gameBox.Text = found;
            await ScanAsync();
        };
        _scanButton.Click += async (_, _) => await ScanAsync();
        _gameBox.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await ScanAsync(); e.Handled = true; } };

        _newButton.Click += (_, _) => ShowModSettings(isNew: true);
        _openButton.Click += async (_, _) => await OpenModAsync();
        _settingsButton.Click += (_, _) => { if (_draft != null) ShowModSettings(isNew: false); };
        _saveButton.Click += async (_, _) => await SaveAsync(saveAs: false);
        _saveAsButton.Click += async (_, _) => await SaveAsync(saveAs: true);
        _validateButton.Click += (_, _) => RunValidate();
        _workshopButton.Click += async (_, _) => await OpenWorkshopAsync();

        _modsTabButton.Click += (_, _) => { _leftTab = 0; RefreshLeft(); if (_selectedDraftId != null && _draft?.FindEntry(_selectedDraftId) is { } entry) ShowDraftEntry(entry); };
        _contentTabButton.Click += (_, _) => { _leftTab = 1; RefreshLeft(); if (_catalog == null) SetStatus("Scan the game first to browse its content."); };
        _kindCombo.SelectionChanged += (_, _) => RefreshContentList();
        _searchBox.TextChanged += (_, _) => RefreshContentList();

        _modsList.SelectionChanged += (_, _) =>
        {
            if (_suppressSelection) return;
            if (_modsList.SelectedItem is DraftRow row)
            {
                _selectedDraftId = row.Entry.Id;
                _selectedCatalogId = null;
                ShowDraftEntry(row.Entry);
            }
        };
        _contentList.SelectionChanged += (_, _) =>
        {
            if (_suppressSelection) return;
            if (_contentList.SelectedItem is CatalogRow row)
            {
                _selectedCatalogId = row.Entry.Id;
                _selectedDraftId = null;
                ShowCatalogEntry(row.Entry);
            }
        };
    }

    // ------------------------------------------------------------------ game scanning

    private async Task BrowseGameAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the Nuclear Option folder", AllowMultiple = false });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (!string.IsNullOrEmpty(path)) { _gameBox.Text = path; await ScanAsync(); }
        }
        catch (Exception ex) { SetStatus("Folder picker failed: " + ex.Message, true); }
    }

    private async Task ScanAsync()
    {
        if (_scanning) return;
        var gameDir = _gameBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(gameDir)) { SetStatus("Choose your Nuclear Option folder first.", true); return; }
        var install = GameDetector.Inspect(gameDir);
        if (!install.IsValid)
        {
            _gameInfo.Text = "Not a usable Nuclear Option folder: " + string.Join(" ", install.Errors);
            SetStatus("Scan failed: not a usable Nuclear Option folder.", true);
            return;
        }

        _scanning = true;
        _scanButton.IsEnabled = false;
        _browseButton.IsEnabled = false;
        _detectButton.IsEnabled = false;
        _gameInfo.Text = install.VersionLine + (install.IsSupportedVersion ? "" : " (unsupported by Xenon tools)");
        SetStatus("Scanning game data (read-only). This takes a few seconds...");
        try
        {
            IGameScanner scanner = _mockCheck.IsChecked == true ? new MockGameScanner() : new RealGameScanner();
            var progress = new Progress<string>(message =>
            {
                _gameInfo.Text = message;
                _statusText.Text = message;
            });
            var catalog = await scanner.ScanAsync(install, progress);
            _catalog = catalog;
            _install = install;
            _gameInfo.Text = $"{install.VersionLine} | scanned {catalog.Entries.Count} entries with {catalog.Reader}";
            SetStatus($"Scan complete: {catalog.OfKind(XenKinds.Aircraft).Count()} aircraft, {catalog.OfKind(XenKinds.Missile).Count()} missiles, {catalog.OfKind(XenKinds.Vehicle).Count()} vehicles, {catalog.OfKind(XenKinds.Weapon).Count()} weapons, {catalog.OfKind(XenKinds.Map).Count()} maps.");
            RefreshModHeader();
            RefreshLeft();
            if (_leftTab == 1 && _selectedCatalogId != null)
            {
                var existing = _catalog.Entries.FirstOrDefault(e => string.Equals(e.Id, _selectedCatalogId, StringComparison.OrdinalIgnoreCase));
                if (existing != null) ShowCatalogEntry(existing);
            }
            else if (_leftTab == 0 && _draft != null && _selectedDraftId != null && _draft.FindEntry(_selectedDraftId) is { } entry)
            {
                ShowDraftEntry(entry);
            }
            else if (_draft == null && _selectedCatalogId == null)
            {
                ShowWelcome();
            }
        }
        catch (Exception ex)
        {
            _gameInfo.Text = "Scan failed: " + ex.Message;
            SetStatus("Scan failed: " + ex.Message, true);
        }
        finally
        {
            _scanning = false;
            _scanButton.IsEnabled = true;
            _browseButton.IsEnabled = true;
            _detectButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------ left panel

    private void RefreshLeft()
    {
        _modsTabButton.Content = $"My mod ({_draft?.Entries.Count ?? 0})";
        _contentTabButton.Content = $"Game content ({_catalog?.Entries.Count ?? 0})";
        StyleTabButton(_modsTabButton, _leftTab == 0);
        StyleTabButton(_contentTabButton, _leftTab == 1);
        _contentFilters.IsVisible = _leftTab == 1;
        _modsList.IsVisible = _leftTab == 0;
        _contentList.IsVisible = _leftTab == 1;
        if (_leftTab == 0) RefreshDraftList();
        else RefreshContentList();
    }

    private static void StyleTabButton(Button button, bool active)
    {
        button.Background = active ? AccentBrush : ButtonBrush;
        button.Foreground = active ? AccentTextBrush : TextBrush;
        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private void RefreshDraftList()
    {
        var rows = (_draft?.Entries ?? new List<XenDraftEntry>()).Select(e => new DraftRow(e)).ToList();
        _suppressSelection = true;
        try
        {
            _modsList.ItemsSource = rows;
            _modsList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Entry.Id, _selectedDraftId, StringComparison.OrdinalIgnoreCase));
        }
        finally { _suppressSelection = false; }
    }

    private void RefreshContentList()
    {
        if (_leftTab != 1) return;
        var rows = FilteredCatalogRows();
        _suppressSelection = true;
        try
        {
            _contentList.ItemsSource = rows;
            _contentList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Entry.Id, _selectedCatalogId, StringComparison.OrdinalIgnoreCase));
        }
        finally { _suppressSelection = false; }
    }

    private List<CatalogRow> FilteredCatalogRows()
    {
        if (_catalog == null) return new List<CatalogRow>();
        var kind = _kindCombo.SelectedIndex switch
        {
            1 => XenKinds.Aircraft,
            2 => XenKinds.Missile,
            3 => XenKinds.Vehicle,
            4 => XenKinds.Weapon,
            5 => XenKinds.Map,
            _ => null
        };
        var search = (_searchBox.Text ?? string.Empty).Trim();
        return _catalog.Entries
            .Where(e => kind == null || e.Kind == kind)
            .Where(e => search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || e.Key.Contains(search, StringComparison.OrdinalIgnoreCase) || e.Id.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(e => new CatalogRow(e))
            .ToList();
    }

    private void RefreshModHeader()
    {
        if (_draft == null)
        {
            _modTitle.Text = "No mod open";
            _modSubtitle.Text = "Create a new mod or open a .xen package to start editing.";
        }
        else
        {
            _modTitle.Text = $"{_draft.Manifest.Name} {_draft.Manifest.Version}";
            var deps = _draft.Manifest.Dependencies.Count == 0 ? "no dependencies" : "depends on " + string.Join(", ", _draft.Manifest.Dependencies.Select(d => d.Id + " " + d.Version));
            _modSubtitle.Text = $"{_draft.Manifest.Id} | by {_draft.Manifest.Author} | game {_draft.Manifest.GameVersion} | {_draft.Entries.Count} entries | {deps}"
                               + (_draft.SourcePath != null ? " | " + _draft.SourcePath : " | not saved yet");
        }
        var hasDraft = _draft != null;
        _settingsButton.IsEnabled = hasDraft;
        _saveButton.IsEnabled = hasDraft && !string.IsNullOrWhiteSpace(_draft!.SourcePath);
        _saveAsButton.IsEnabled = hasDraft;
        _validateButton.IsEnabled = hasDraft;
    }

    // ------------------------------------------------------------------ welcome / mod settings

    private void ShowWelcome()
    {
        _rightHeader.Children.Clear();
        var title = new StackPanel { Spacing = 2 };
        title.Children.Add(Label("Mod workspace", 20, TextBrush, bold: true));
        title.Children.Add(Label("Work with the game's own definitions and keep every change in one .xen package.", 12, MutedBrush));
        _rightHeader.Children.Add(title);
        _rightBody.Children.Clear();

        _rightBody.Children.Add(Label("HOW TO MAKE A MOD", 11, AccentBrush, bold: true));
        foreach (var line in new[]
        {
            "1. Scan the game (top bar, read-only). Pick 'Game content' on the left to browse aircraft, missiles, vehicles, weapons and maps with all their values.",
            "2. Press 'New mod' (or open an existing .xen). GameVersion and UnityVersion come from the scanned copy of Nuclear Option.",
            "3. Select a game entry: 'Add override' changes values of the vanilla entry; 'Clone as new' copies it and its game model into a new entry with its own key.",
            "4. Edit values in 'My mod'. Changed fields are highlighted. For editors, values only hold text, numbers or true/false. Map settings can be edited; airbases, roads and spawn points are shown read-only.",
            "5. Save the .xen into the mods folder next to NuclearOption.exe, or anywhere else. XenonPatcher installs the loader; the Xenon menu (F8 in game) enables and disables files in mods.",
            "In game on 2026-12-26, new missile definitions, generated loadout mounts, workshop meshes on cloned missiles and the F8 Added content tab worked. New aircraft, vehicles, weapons and maps, firing/damage and the newest loader payload are still unverified; see docs/VERIFICATION.md."
        })
            _rightBody.Children.Add(Label(line, 13, TextBrush));

        _rightBody.Children.Add(Label("CURRENT STATE", 11, AccentBrush, bold: true).WithMargin(0, 8, 0, 0));
        if (_catalog == null)
        {
            _rightBody.Children.Add(Label("No game catalog yet. Choose your Nuclear Option folder and press 'Scan game'.", 13, WarnBrush));
        }
        else
        {
            _rightBody.Children.Add(Label($"Game {_catalog.GameVersion} (Unity {_catalog.UnityVersion}) from {_catalog.Reader}: {_catalog.Entries.Count} entries.", 13));
            if (_install != null && !_install.IsSupportedVersion)
                _rightBody.Children.Add(Label("This game version is outside the supported 0.35 / Unity 6000.3 series. Mods may not load.", 13, DangerBrush));
        }
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var newBtn = MakeButton("New mod", true);
        newBtn.Click += (_, _) => ShowModSettings(isNew: true);
        var openBtn = MakeButton("Open .xen...");
        openBtn.Click += async (_, _) => await OpenModAsync();
        quick.Children.Add(newBtn);
        quick.Children.Add(openBtn);
        _rightBody.Children.Add(quick);
    }

    private void ShowModSettings(bool isNew)
    {
        var manifest = _draft?.Manifest;
        if (!isNew && manifest == null) return;

        _rightHeader.Children.Clear();
        var title = new StackPanel { Spacing = 2 };
        title.Children.Add(Label(isNew ? "New mod" : "Mod settings", 20, TextBrush, bold: true));
        title.Children.Add(Label(isNew ? "Setting a new mod replaces the open mod in the editor. Save first if you need the old one." : "Values come from the scanned game. Dependencies are optional.", 12, MutedBrush));
        _rightHeader.Children.Add(title);
        _rightBody.Children.Clear();

        var idBox = new TextBox { Text = isNew ? "com.owner.mymod" : manifest!.Id };
        var nameBox = new TextBox { Text = isNew ? "My Mod" : manifest!.Name };
        var versionBox = new TextBox { Text = isNew ? "1.0.0" : manifest!.Version };
        var authorBox = new TextBox { Text = isNew ? (Environment.UserName ?? "Owner") : manifest!.Author };
        var descriptionBox = new TextBox { Text = isNew ? string.Empty : manifest!.Description ?? string.Empty, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 56 };
        var depsBox = new TextBox
        {
            Text = isNew ? string.Empty : string.Join("\n", manifest!.Dependencies.Select(d => d.Version == "*" ? d.Id : d.Id + "@" + d.Version)),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            Watermark = "one per line, for example com.owner.base@^1.0.0"
        };
        var gameText = _catalog != null
            ? $"Manifest game version will be set to Nuclear Option {_catalog.GameVersion} (Unity {_catalog.UnityVersion})."
            : "Scan the game first: a mod needs the game version it was made for.";
        _rightBody.Children.Add(Label(gameText, 12, _catalog != null ? MutedBrush : DangerBrush));

        _rightBody.Children.Add(Label("MOD ID (lowercase, for example com.owner.mymod)", 11, AccentBrush, bold: true));
        _rightBody.Children.Add(idBox);
        _rightBody.Children.Add(Label("DISPLAY NAME", 11, AccentBrush, bold: true));
        _rightBody.Children.Add(nameBox);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };
        var versionStack = new StackPanel { Spacing = 4 };
        versionStack.Children.Add(Label("VERSION", 11, AccentBrush, bold: true));
        versionStack.Children.Add(versionBox);
        row.Children.Add(versionStack);
        var authorStack = new StackPanel { Spacing = 4 };
        authorStack.Children.Add(Label("AUTHOR", 11, AccentBrush, bold: true));
        authorStack.Children.Add(authorBox);
        Grid.SetColumn(authorStack, 1);
        row.Children.Add(authorStack);
        _rightBody.Children.Add(row);
        _rightBody.Children.Add(Label("DESCRIPTION (optional)", 11, AccentBrush, bold: true));
        _rightBody.Children.Add(descriptionBox);
        _rightBody.Children.Add(Label("DEPENDENCIES (one per line: id or id@range; ranges: *, ^1.0.0, >=1.2.0)", 11, AccentBrush, bold: true));
        _rightBody.Children.Add(depsBox);
        var errorText = Label(string.Empty, 12, DangerBrush);
        _rightBody.Children.Add(errorText);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var apply = MakeButton(isNew ? "Create mod" : "Apply settings", true);
        var cancel = MakeButton("Cancel");
        actions.Children.Add(apply);
        actions.Children.Add(cancel);
        _rightBody.Children.Add(actions);

        apply.Click += (_, _) =>
        {
            var id = (idBox.Text ?? string.Empty).Trim();
            var name = (nameBox.Text ?? string.Empty).Trim();
            var version = (versionBox.Text ?? string.Empty).Trim();
            var author = (authorBox.Text ?? string.Empty).Trim();
            if (!XenIds.IsValidManifestId(id)) { errorText.Text = "Mod id must be 3-64 lowercase letters, digits, dots, dashes or underscores."; return; }
            if (string.IsNullOrWhiteSpace(name)) { errorText.Text = "A display name is required."; return; }
            if (string.IsNullOrWhiteSpace(author)) { errorText.Text = "An author is required."; return; }
            if (!XenVersion.TryParse(version, out _)) { errorText.Text = "Version must look like 1.0.0."; return; }
            if (!TryParseDependencies(depsBox.Text ?? string.Empty, id, out var deps, out var depError)) { errorText.Text = depError; return; }

            if (isNew)
            {
                if (_catalog == null) { errorText.Text = "Scan the game first so Xenon knows its version."; return; }
                var draft = XenModDraft.CreateNew(id, name, author, _catalog, version, string.IsNullOrWhiteSpace(descriptionBox.Text) ? null : descriptionBox.Text!.Trim());
                draft.Manifest.Dependencies.AddRange(deps);
                _draft = draft;
                _selectedDraftId = null;
                _selectedCatalogId = null;
                _leftTab = 0;
                RefreshModHeader();
                RefreshLeft();
                ShowWelcome();
                SetStatus($"Created mod '{name}' ({id}). Browse Game content and add an override or clone an entry.");
            }
            else
            {
                var oldName = _draft!.Manifest.Name;
                _draft.Manifest.Id = id;
                _draft.Manifest.Name = name;
                _draft.Manifest.Version = version;
                _draft.Manifest.Author = author;
                _draft.Manifest.Description = string.IsNullOrWhiteSpace(descriptionBox.Text) ? null : descriptionBox.Text!.Trim();
                _draft.Manifest.Dependencies = deps;
                if (string.IsNullOrWhiteSpace(_draft.Menu.Title) || string.Equals(_draft.Menu.Title, oldName, StringComparison.Ordinal))
                    _draft.Menu.Title = name;
                RefreshModHeader();
                RefreshLeft();
                RefreshDraftIssues();
                SetStatus("Mod settings applied. Save to write the package.");
                if (_selectedDraftId != null && _draft.FindEntry(_selectedDraftId) is { } entry) ShowDraftEntry(entry); else ShowWelcome();
            }
        };
        cancel.Click += (_, _) => ShowSelectedOrDefault();
    }

    private static bool TryParseDependencies(string text, string selfId, out List<XenDependency> deps, out string error)
    {
        deps = new List<XenDependency>();
        error = string.Empty;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        foreach (var raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split(new[] { '@' }, 2);
            var id = parts[0].Trim();
            var range = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : "*";
            if (!XenIds.IsValidManifestId(id)) { error = $"Dependency line {lineNumber}: '{id}' is not a valid mod id."; return false; }
            if (string.Equals(id, selfId, StringComparison.OrdinalIgnoreCase)) { error = $"Dependency line {lineNumber}: a mod cannot depend on itself."; return false; }
            if (!XenVersionRange.IsValid(range)) { error = $"Dependency line {lineNumber}: '{range}' is not a valid version range."; return false; }
            if (!seen.Add(id)) { error = $"Dependency line {lineNumber}: '{id}' is listed twice."; return false; }
            deps.Add(new XenDependency { Id = id, Version = range });
        }
        return true;
    }

    // ------------------------------------------------------------------ open / save / validate

    private async Task OpenModAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open a Xenon mod package",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Xenon mod package") { Patterns = new[] { "*.xen" } } }
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(path)) return;
            var package = XenPackageReader.Read(path!, loadAssets: true);
            _draft = XenModDraft.FromPackage(package, _catalog);
            _draft.SourcePath = Path.GetFullPath(path!);
            _selectedDraftId = null;
            _selectedCatalogId = null;
            _leftTab = 0;
            RefreshModHeader();
            RefreshLeft();
            RefreshDraftIssues();
            SetStatus($"Opened {path} ({_draft.Entries.Count} entries, {_draft.Assets.Count} asset files).");
            if (_draft.Entries.Count > 0) SelectDraftEntry(_draft.Entries[0]); else ShowWelcome();
        }
        catch (Exception ex)
        {
            SetStatus("Could not open mod: " + ex.Message, true);
        }
    }

    private async Task SaveAsync(bool saveAs)
    {
        if (_draft == null) return;
        string? path = (!saveAs && !string.IsNullOrWhiteSpace(_draft.SourcePath)) ? _draft.SourcePath : null;
        if (path == null)
        {
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save Xenon mod package",
                    SuggestedFileName = SafeFileName(_draft.Manifest.Id) + ".xen",
                    DefaultExtension = "xen",
                    FileTypeChoices = new[] { new FilePickerFileType("Xenon mod package") { Patterns = new[] { "*.xen" } } },
                    ShowOverwritePrompt = true
                });
                path = file?.TryGetLocalPath();
            }
            catch (Exception ex) { SetStatus("Save dialog failed: " + ex.Message, true); return; }
        }
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!path!.EndsWith(XenSchema.PackageExtension, StringComparison.OrdinalIgnoreCase)) path += XenSchema.PackageExtension;

        try
        {
            var result = _draft.Save(path, _catalog?.GameVersion ?? _install?.GameVersion);
            _draft.SourcePath = Path.GetFullPath(path);
            RefreshModHeader();
            ShowIssues(result, "Mod is valid.");
            var warnings = result.Warnings.Count();
            SetStatus($"Saved {path}: {_draft.Entries.Count} entries, {_draft.Assets.Count} asset files{(warnings > 0 ? $", {warnings} warning(s)" : "")}.");
        }
        catch (XenPackageException ex)
        {
            var issues = _draft.Validate(_catalog?.GameVersion ?? _install?.GameVersion);
            ShowIssues(issues, "Mod is valid.");
            SetStatus("Not saved: " + FirstLine(ex.Message), true);
        }
        catch (Exception ex)
        {
            SetStatus("Not saved: " + ex.Message, true);
        }
    }

    private static string FirstLine(string text) => text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;

    private async Task OpenWorkshopAsync()
    {
        try
        {
            var window = new WorkshopWindow(_catalog, _install, _draft, draft => _draft = draft);
            await window.ShowDialog(this);
        }
        catch (Exception ex)
        {
            SetStatus("Could not open the 3D Workshop: " + ex.Message, true);
            return;
        }
        _selectedDraftId = null;
        _selectedCatalogId = null;
        _leftTab = 0;
        RefreshModHeader();
        RefreshLeft();
        RefreshDraftIssues();
        if (_draft != null && _draft.Entries.Count > 0) SelectDraftEntry(_draft.Entries[_draft.Entries.Count - 1]);
        else ShowWelcome();
        SetStatus(_draft == null ? "3D Workshop closed." : $"3D Workshop closed. Mod '{_draft.Manifest.Name}' has {_draft.Entries.Count} entries.");
    }

    private void RunValidate()
    {
        if (_draft == null) return;
        var result = _draft.Validate(_catalog?.GameVersion ?? _install?.GameVersion);
        ShowIssues(result, "Mod is valid.");
        SetStatus(result.IsValid
            ? $"Valid package: {_draft.Entries.Count} entries, {result.Warnings.Count()} warning(s)."
            : $"Validation failed: {result.Errors.Count()} error(s). Fix them before saving.", !result.IsValid);
    }

    private static string SafeFileName(string name)
    {
        var builder = new StringBuilder();
        foreach (var ch in name) builder.Append(Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch);
        return builder.Length == 0 ? "mod" : builder.ToString();
    }

    // ------------------------------------------------------------------ catalog pane

    private void ShowCatalogEntry(GameCatalogEntry entry)
    {
        _rightHeader.Children.Clear();
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(Label(entry.Name, 20, TextBrush, bold: true));
        header.Children.Add(Label($"[game content] {entry.Kind} | key {entry.Key} | {entry.Id} | vanilla values (read-only)", 12, MutedBrush));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        var overrideButton = MakeButton("Add override to mod", true);
        overrideButton.Click += (_, _) => AddOverrideFromCatalog(entry);
        var cloneButton = MakeButton("Clone as new...");
        cloneButton.Click += async (_, _) => await CloneFromCatalogAsync(entry);
        actions.Children.Add(overrideButton);
        actions.Children.Add(cloneButton);
        if (_draft == null) actions.Children.Add(Label("Create or open a mod first.", 12, WarnBrush, wrap: false));
        header.Children.Add(actions);
        _rightHeader.Children.Add(header);

        _rightBody.Children.Clear();
        foreach (var warning in entry.Warnings) _rightBody.Children.Add(Label("Warning: " + warning, 12, WarnBrush));
        if (entry.Assets.Count > 0)
        {
            _rightBody.Children.Add(Label("GAME ASSETS USED BY THIS ENTRY", 11, AccentBrush, bold: true));
            foreach (var asset in entry.Assets)
                _rightBody.Children.Add(Label($"{asset.Role}: {asset.Type} '{asset.Name}' (path id {asset.PathId}) - the loader reuses or clones this game asset; no game asset bytes are stored in a .xen package.", 12, MutedBrush));
        }
        _rightBody.Children.Add(Label($"VALUES ({entry.Values.Count})", 11, AccentBrush, bold: true));
        _rightBody.Children.Add(BuildReadOnlyTable(entry.Values));
        if (entry.Kind == XenKinds.Map)
        {
            if (entry.Map != null) _rightBody.Children.Add(BuildMapStructure(entry.Map));
            else _rightBody.Children.Add(Label("Map structure is not available for this entry.", 12, WarnBrush));
        }
        ClearIssues();
    }

    private Control BuildReadOnlyTable(SortedDictionary<string, System.Text.Json.JsonElement> values)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*") };
        var row = 0;
        foreach (var pair in values)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var field = Label(pair.Key, 12, TextBrush, mono: true);
            field.Margin = new Thickness(0, 3, 10, 3);
            Grid.SetRow(field, row);
            Grid.SetColumn(field, 0);
            grid.Children.Add(field);
            var value = Label(XenValue.Format(pair.Value), 12, MutedBrush);
            value.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            row++;
        }
        return grid;
    }

    private void AddOverrideFromCatalog(GameCatalogEntry baseEntry)
    {
        if (_draft == null) { SetStatus("Create or open a mod first (New mod or Open .xen).", true); return; }
        try
        {
            var entry = _draft.AddOverride(baseEntry);
            SelectDraftEntry(entry);
            RefreshDraftIssues();
            SetStatus($"Added override for {baseEntry.Kind} '{baseEntry.Key}'. Edit values in My mod, then save.");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task CloneFromCatalogAsync(GameCatalogEntry baseEntry)
    {
        if (_draft == null) { SetStatus("Create or open a mod first (New mod or Open .xen).", true); return; }
        var suggestedKey = MakeSuggestedKey(baseEntry);
        var dialog = new TextPromptWindow(
            "Clone as new " + baseEntry.Kind,
            $"Copies '{baseEntry.Name}' and its game model as a new entry. The game model and textures stay in the game; the .xen stores clone instructions and the full value set.",
            "New key (letters, digits, dot, dash, underscore)", suggestedKey,
            "Display name", baseEntry.Name + " Mk II",
            "Create clone",
            (key, name) =>
            {
                if (!XenIds.IsValidKey(key)) return "Key must be 2-64 characters: letters, digits, dot, dash or underscore, no spaces.";
                if (string.Equals(key, baseEntry.Key, StringComparison.Ordinal)) return "The new key must be different from the vanilla key.";
                if (string.IsNullOrWhiteSpace(name)) return "A display name is required.";
                if (_draft.Entries.Any(e => e.IsNew && e.Kind == baseEntry.Kind && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase))) return "This mod already has a new " + baseEntry.Kind + " with that key.";
                return null;
            });
        var result = await dialog.ShowDialog<(string Key, string Name)?>(this);
        if (result is not { } choice) return;
        try
        {
            var clone = _draft.CloneAsNew(baseEntry, choice.Key, choice.Name);
            SelectDraftEntry(clone);
            RefreshDraftIssues();
            SetStatus($"Cloned {baseEntry.Kind} '{baseEntry.Key}' as new '{clone.Key}'. Review the values and save.");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private string MakeSuggestedKey(GameCatalogEntry baseEntry)
    {
        var stem = baseEntry.Key.Length > 56 ? baseEntry.Key.Substring(0, 56) : baseEntry.Key;
        var candidate = stem + "_X";
        var n = 2;
        while ((_draft != null && _draft.Entries.Any(e => e.IsNew && e.Kind == baseEntry.Kind && string.Equals(e.Key, candidate, StringComparison.OrdinalIgnoreCase))) || !XenIds.IsValidKey(candidate))
        {
            var suffix = "_" + n++;
            var cut = stem.Length + suffix.Length > 64 ? 64 - suffix.Length : stem.Length;
            candidate = stem.Substring(0, cut) + suffix;
        }
        return candidate;
    }

    private void SelectDraftEntry(XenDraftEntry entry)
    {
        _selectedDraftId = entry.Id;
        _selectedCatalogId = null;
        _leftTab = 0;
        RefreshLeft();
        ShowDraftEntry(entry);
        RefreshDraftListSelection();
    }

    private void RefreshDraftListSelection()
    {
        _suppressSelection = true;
        try
        {
            if (_modsList.ItemsSource is IEnumerable<DraftRow> rows)
                _modsList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Entry.Id, _selectedDraftId, StringComparison.OrdinalIgnoreCase));
        }
        finally { _suppressSelection = false; }
    }

    // ------------------------------------------------------------------ draft entry pane

    private void ShowDraftEntry(XenDraftEntry entry)
    {
        _rightHeader.Children.Clear();
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(Label(entry.Name, 20, TextBrush, bold: true));
        var modeText = entry.IsNew ? "[new] this entry registers a new game key in the normal menus" : "[override] changes values of a vanilla entry";
        header.Children.Add(Label($"{modeText} | based on {entry.BasedOn}", 12, entry.IsNew ? AccentBrush : MutedBrush));

        var editRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        editRow.Children.Add(Label("Key", 12, MutedBrush, wrap: false).WithVerticalAlignment(VerticalAlignment.Center));
        var keyBox = new TextBox { Text = entry.Key, IsReadOnly = entry.IsOverride, Width = 190 };
        editRow.Children.Add(keyBox);
        editRow.Children.Add(Label("Name", 12, MutedBrush, wrap: false).WithVerticalAlignment(VerticalAlignment.Center));
        var nameBox = new TextBox { Text = entry.Name, Width = 230 };
        editRow.Children.Add(nameBox);
        var applyRename = MakeButton(entry.IsNew ? "Apply key/name" : "Apply name", true);
        applyRename.Padding = new Thickness(10, 5);
        applyRename.Click += (_, _) => ApplyRename(entry, keyBox, nameBox);
        editRow.Children.Add(applyRename);
        var remove = MakeButton("Remove entry");
        remove.Padding = new Thickness(10, 5);
        remove.Click += (_, _) => RemoveDraftEntry(entry);
        editRow.Children.Add(remove);
        header.Children.Add(editRow);
        if (entry.IsOverride) header.Children.Add(Label("An override keeps the vanilla key. Use Clone as new in Game content to create a separate key.", 11, MutedBrush));
        _rightHeader.Children.Add(header);

        _rightBody.Children.Clear();
        _rightBody.Children.Add(BuildDraftValues(entry));
        if (entry.Assets.Count > 0)
        {
            _rightBody.Children.Add(Label($"ATTACHED FILES ({entry.Assets.Count})", 11, AccentBrush, bold: true).WithMargin(0, 8, 0, 0));
            foreach (var asset in entry.Assets)
                _rightBody.Children.Add(Label($"{asset.Role}: {asset.Path}" + (asset.Sha256 != null ? $" (sha256 {asset.Sha256.Substring(0, Math.Min(12, asset.Sha256.Length))}...)" : "") + (string.IsNullOrWhiteSpace(asset.Description) ? "" : " - " + asset.Description), 12, MutedBrush));
        }
        if (entry.Kind == XenKinds.Map)
        {
            if (entry.MapInfo != null)
            {
                _rightBody.Children.Add(BuildMapStructure(entry.MapInfo));
            }
            else
            {
                _rightBody.Children.Add(Label("Map structure (airbases, roads, spawn points) is not loaded. Scan the game and reopen the mod to see it. Map settings remain editable above.", 12, WarnBrush).WithMargin(0, 8, 0, 0));
            }
        }
        RefreshDraftIssues();
    }

    private void ApplyRename(XenDraftEntry entry, TextBox keyBox, TextBox nameBox)
    {
        try
        {
            entry.Rename(keyBox.Text ?? string.Empty, nameBox.Text ?? string.Empty);
            RefreshLeft();
            ShowDraftEntry(entry);
            RefreshDraftListSelection();
            RefreshDraftIssues();
            SetStatus($"Updated {(entry.IsNew ? "key and name" : "name")} for {entry.Id}.");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
        }
    }

    private void RemoveDraftEntry(XenDraftEntry entry)
    {
        if (_draft == null) return;
        _draft.RemoveEntry(entry.Id);
        _selectedDraftId = null;
        RefreshModHeader();
        RefreshLeft();
        RefreshDraftIssues();
        ShowWelcome();
        SetStatus($"Removed {entry.Id} from the mod. The entry is gone from the menu file too.");
    }

    private Control BuildDraftValues(XenDraftEntry entry)
    {
        var stack = new StackPanel { Spacing = 4 };
        var fields = entry.AllFieldPaths().ToList();
        var changed = fields.Count(entry.IsModified);
        stack.Children.Add(Label($"VALUES ({fields.Count} fields, {changed} changed)", 11, AccentBrush, bold: true));
        stack.Children.Add(Label("Edit a value and press Enter or click elsewhere to apply it. Highlighted rows differ from vanilla. For an override, typing the vanilla value back removes the change. Numbers use a dot for decimals.", 11, MutedBrush));

        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("270,170,*,36"), Margin = new Thickness(0, 4, 0, 0) };
        var headers = new[] { "FIELD", "VANILLA", "VALUE IN THIS MOD", "" };
        var row = 0;
        table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < headers.Length; c++)
        {
            var h = Label(headers[c], 10, MutedBrush, bold: true);
            h.Margin = new Thickness(0, 2, 8, 6);
            Grid.SetRow(h, row);
            Grid.SetColumn(h, c);
            table.Children.Add(h);
        }
        row++;
        var identityField = XenValidator.IdentityField(entry.Kind);

        foreach (var field in fields)
        {
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var fieldLabel = Label(field, 12, TextBrush, mono: true);
            fieldLabel.Margin = new Thickness(0, 3, 10, 3);
            fieldLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(fieldLabel, row);
            Grid.SetColumn(fieldLabel, 0);
            table.Children.Add(fieldLabel);

            var baseText = entry.TryGetBaseValue(field, out var baseValue) ? XenValue.Format(baseValue) : "(not set)";
            var baseLabel = Label(baseText, 12, MutedBrush);
            baseLabel.Margin = new Thickness(0, 3, 10, 3);
            baseLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(baseLabel, row);
            Grid.SetColumn(baseLabel, 1);
            table.Children.Add(baseLabel);

            var effectiveText = entry.TryGetEffectiveValue(field, out var effectiveValue) ? XenValue.Format(effectiveValue) : string.Empty;
            var editable = !string.Equals(identityField, field, StringComparison.Ordinal);
            if (!editable)
            {
                var locked = Label(effectiveText + "  (change with the Key box above)", 12, MutedBrush);
                locked.Margin = new Thickness(0, 3, 10, 3);
                locked.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(locked, row);
                Grid.SetColumn(locked, 2);
                table.Children.Add(locked);
            }
            else
            {
                var box = new TextBox
                {
                    Text = effectiveText,
                    FontSize = 12,
                    FontFamily = MonoFont,
                    Background = entry.IsModified(field) ? ModifiedBrush : InputBrush,
                    BorderBrush = CardBorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 4),
                    Margin = new Thickness(0, 2, 6, 2),
                    MinWidth = 140
                };
                Grid.SetRow(box, row);
                Grid.SetColumn(box, 2);
                table.Children.Add(box);

                var reset = MakeButton("R");
                reset.Padding = new Thickness(0);
                reset.MinWidth = 30;
                reset.HorizontalAlignment = HorizontalAlignment.Stretch;
                reset.HorizontalContentAlignment = HorizontalAlignment.Center;
                reset.Margin = new Thickness(0, 2, 0, 2);
                ToolTip.SetTip(reset, "Reset to the vanilla value");
                reset.IsEnabled = entry.IsModified(field) && (entry.IsOverride || entry.TryGetBaseValue(field, out _));
                Grid.SetRow(reset, row);
                Grid.SetColumn(reset, 3);
                table.Children.Add(reset);

                var capturedField = field;
                box.LostFocus += (_, _) => CommitDraftValue(entry, capturedField, box, reset);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        CommitDraftValue(entry, capturedField, box, reset);
                        e.Handled = true;
                    }
                };
                reset.Click += (_, _) =>
                {
                    entry.ResetValue(capturedField);
                    box.Text = entry.TryGetEffectiveValue(capturedField, out var resetValue) ? XenValue.Format(resetValue) : string.Empty;
                    box.BorderBrush = CardBorderBrush;
                    UpdateDraftRowStyle(entry, capturedField, box, reset);
                    SetStatus(entry.IsModified(capturedField) ? $"Reset {capturedField}." : $"{capturedField} matches vanilla.");
                    RefreshDraftIssues();
                };
            }
            row++;
        }
        stack.Children.Add(table);
        return stack;
    }

    private void CommitDraftValue(XenDraftEntry entry, string field, TextBox box, Button reset)
    {
        entry.SetValueText(field, box.Text ?? string.Empty, out var error);
        if (!string.IsNullOrEmpty(error))
        {
            box.BorderBrush = DangerBrush;
            SetStatus(error, true);
            return;
        }
        box.BorderBrush = CardBorderBrush;
        UpdateDraftRowStyle(entry, field, box, reset);
        SetStatus(entry.IsModified(field) ? $"Changed {field}." : $"{field} matches vanilla.");
        RefreshDraftIssues();
        RefreshModHeader();
    }

    private static void UpdateDraftRowStyle(XenDraftEntry entry, string field, TextBox box, Button reset)
    {
        var modified = entry.IsModified(field);
        box.Background = modified ? ModifiedBrush : InputBrush;
        reset.IsEnabled = modified && (entry.IsOverride || entry.TryGetBaseValue(field, out _));
    }

    // ------------------------------------------------------------------ map structure (read only)

    private static Control BuildMapStructure(MapCatalogInfo map)
    {
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(0, 10, 0, 0) };
        stack.Children.Add(Label("MAP STRUCTURE (read from the game; read-only in this version)", 11, AccentBrush, bold: true));
        stack.Children.Add(Label($"Map key '{map.MapKeyPath}' | scene {map.AdditiveScene} | level file {map.SceneLevelFile} | {map.Airbases.Count} airbases | {map.Roads.Sum(r => r.Segments)} road/Lane segments | {map.SpawnPoints.Count} spawn/capture points", 12, TextBrush));
        stack.Children.Add(Label("A .xen map entry can change map details and map settings. Airbase, road network and spawn point data are shown for inspection only.", 11, MutedBrush));
        if (map.Airbases.Count > 0)
        {
            stack.Children.Add(Label($"AIRBASES ({map.Airbases.Count})", 10, MutedBrush, bold: true).WithMargin(0, 6, 0, 0));
            foreach (var airbase in map.Airbases)
            {
                stack.Children.Add(Label(
                    $"{airbase.DisplayName} ({airbase.UniqueName}) | faction {airbase.Faction} | runways {airbase.Runways}, service {airbase.ServicePoints}, helipads {airbase.Helipads}, taxi segments {airbase.TaxiRoadSegments} | capturable {airbase.Capturable}, defense {airbase.CaptureDefense:0.##}, range {airbase.CaptureRange:0.##} | center {airbase.CenterX:0.#}, {airbase.CenterY:0.#}, {airbase.CenterZ:0.#}",
                    12, TextBrush));
            }
        }
        if (map.Roads.Count > 0)
        {
            stack.Children.Add(Label($"ROAD NETWORKS ({map.Roads.Count})", 10, MutedBrush, bold: true).WithMargin(0, 6, 0, 0));
            foreach (var road in map.Roads)
                stack.Children.Add(Label($"{road.Network}: {road.Name} | {road.Segments} segments", 12, TextBrush));
        }
        if (map.SpawnPoints.Count > 0)
        {
            stack.Children.Add(Label($"SPAWN / CAPTURE POINTS ({map.SpawnPoints.Count})", 10, MutedBrush, bold: true).WithMargin(0, 6, 0, 0));
            foreach (var spawn in map.SpawnPoints)
                stack.Children.Add(Label($"{spawn.UniqueName} | airbase {spawn.Airbase} | passive drop {spawn.PassiveDrop:0.##}, starting capture {spawn.StartingCapture:0.##}, check interval {spawn.CheckInterval:0.##} | component {spawn.ComponentPathId}", 12, TextBrush));
        }
        return stack;
    }

    // ------------------------------------------------------------------ issues & status

    private void RefreshDraftIssues()
    {
        if (_draft == null) { ClearIssues(); return; }
        var result = _draft.Validate(_catalog?.GameVersion ?? _install?.GameVersion);
        ShowIssues(result, "Mod is valid so far.");
    }

    private void ShowIssues(XenValidationResult? result, string? emptyText = null)
    {
        var builder = new StringBuilder();
        if (result != null)
        {
            foreach (var error in result.Errors) builder.AppendLine("ERROR " + error.Message);
            foreach (var warning in result.Warnings) builder.AppendLine("WARNING " + warning.Message);
        }
        var text = builder.Length > 0 ? builder.ToString().TrimEnd() : emptyText ?? string.Empty;
        _issuesText.Text = text;
        _issuesBox.IsVisible = text.Length > 0;
        if (result != null && result.Errors.Any()) _issuesText.Foreground = DangerBrush;
        else if (result != null && result.Warnings.Any()) _issuesText.Foreground = WarnBrush;
        else _issuesText.Foreground = OkayBrush;
    }

    private void ClearIssues()
    {
        _issuesBox.IsVisible = false;
        _issuesText.Text = string.Empty;
    }

    private void SetStatus(string message, bool error = false)
    {
        _statusText.Text = message;
        _statusText.Foreground = error ? DangerBrush : MutedBrush;
    }

    private void ShowSelectedOrDefault()
    {
        if (_selectedDraftId != null && _draft?.FindEntry(_selectedDraftId) is { } entry) { ShowDraftEntry(entry); return; }
        if (_selectedCatalogId != null && _catalog != null)
        {
            var catalogEntry = _catalog.Entries.FirstOrDefault(e => string.Equals(e.Id, _selectedCatalogId, StringComparison.OrdinalIgnoreCase));
            if (catalogEntry != null) { ShowCatalogEntry(catalogEntry); return; }
        }
        ShowWelcome();
    }

    private sealed class DraftRow
    {
        public DraftRow(XenDraftEntry entry) { Entry = entry; }
        public XenDraftEntry Entry { get; }
        public string Title => (Entry.IsNew ? "[NEW] " : "[CHANGE] ") + Entry.Name;
        public string Subtitle => $"{Entry.Key} | based on {Entry.BasedOn}";
    }

    private sealed class CatalogRow
    {
        public CatalogRow(GameCatalogEntry entry) { Entry = entry; }
        public GameCatalogEntry Entry { get; }
        public string Title => Entry.Name;
        public string Subtitle => $"{Entry.Key} | {Entry.DisplaySubtitle}";
    }
}

internal static class ControlExtensions
{
    public static T WithMargin<T>(this T control, double left, double top, double right, double bottom) where T : Control
    {
        control.Margin = new Thickness(left, top, right, bottom);
        return control;
    }

    public static T WithVerticalAlignment<T>(this T control, VerticalAlignment alignment) where T : Control
    {
        control.VerticalAlignment = alignment;
        return control;
    }
}
