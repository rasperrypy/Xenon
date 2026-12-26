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
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;

namespace Xenon.Editor.Workshop;

/// <summary>Desktop 3D workshop: pick a base model, edit mesh, parts, hardpoints, materials and stats, save to .xen.</summary>
public sealed partial class WorkshopWindow : Window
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

    private GameCatalog? _catalog;
    private GameInstall? _install;
    private XenModDraft? _draft;
    private readonly Action<XenModDraft>? _onDraftChanged;
    private readonly WorkshopModuleRegistry _registry = WorkshopModuleRegistry.CreateDefault();
    private WorkshopDocument? _doc;
    private IWorkshopModule? _module;
    private bool _refreshingUi;
    private bool _syncingSelection;
    private int _selectedPartIndex = -1;
    private int _selectedHpIndex = -1;

    // Left: base picker and draft entries
    private readonly ComboBox _typeFilter = new() { ItemsSource = new[] { "All content", "Planes", "Missiles & ordnance", "Nukes", "Cars & ground vehicles", "Maps" }, SelectedIndex = 0 };
    private readonly TextBox _baseSearch = new() { Watermark = "Search base model name or key" };
    private readonly ListBox _baseList = new() { Height = 250, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly Button _openNewBaseButton = MakeButton("Open copy as new entry", true);
    private readonly Button _openOverrideBaseButton = MakeButton("Open as override");
    private readonly ListBox _draftList = new() { Height = 112, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly Button _openDraftButton = MakeButton("Open selected mod entry");

    // Center: viewport, mesh tools, parts and hardpoints
    private readonly WorkshopViewport _viewport = new();
    private readonly TextBlock _meshInfo = new() { Foreground = MutedBrush, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, FontFamily = MonoFont };
    private readonly Button _importObjButton = MakeButton("Import OBJ...");
    private readonly Button _exportObjButton = MakeButton("Export OBJ...");
    private readonly Button _reloadMeshButton = MakeButton("Reload game mesh");
    private readonly Button _resetViewButton = MakeButton("Reset view");

    private readonly ListBox _partsList = new() { Height = 90, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly ComboBox _partTemplateCombo = new() { MinWidth = 150, PlaceholderText = "Part template" };
    private readonly Button _addPartButton = MakeButton("Add");
    private readonly Button _removePartButton = MakeButton("Remove");
    private readonly Button _togglePartButton = MakeButton("Hide/Show");
    private readonly Button _applyPartButton = MakeButton("Apply", true);
    private readonly TextBox _partX = SmallBox(); private readonly TextBox _partY = SmallBox(); private readonly TextBox _partZ = SmallBox();
    private readonly TextBox _partSx = SmallBox(); private readonly TextBox _partSy = SmallBox(); private readonly TextBox _partSz = SmallBox();
    private readonly TextBox _partMat = SmallBox(74);

    private readonly ListBox _hardpointsList = new() { Height = 90, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly Button _addHpButton = MakeButton("Add");
    private readonly Button _removeHpButton = MakeButton("Remove");
    private readonly Button _applyHpButton = MakeButton("Apply", true);
    private readonly TextBox _hpName = SmallBox(88); private readonly TextBox _hpX = SmallBox(42); private readonly TextBox _hpY = SmallBox(42); private readonly TextBox _hpZ = SmallBox(42);
    private readonly TextBox _hpWeapon = SmallBox(80); private readonly TextBox _hpAircraft = SmallBox(80); private readonly TextBox _hpIndex = SmallBox(32);

    // Right: save, stats, presets, materials, checks
    private readonly TextBlock _docTitle = new() { Foreground = TextBrush, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly Button _saveButton = MakeButton("Save .xen", true);
    private readonly Button _saveAsButton = MakeButton("Save as...");
    private readonly Button _previewButton = MakeButton("Preview export");
    private readonly StackPanel _rightDynamicPanel = new() { Spacing = 8 };
    private readonly TextBlock _issuesText = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush };
    private readonly TextBlock _statusText = new() { Text = "3D Workshop ready. Pick a base model on the left or open an existing mod entry.", Foreground = MutedBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 2, 0) };

    public WorkshopWindow() : this(null, null, null, null) { }

    public WorkshopWindow(GameCatalog? catalog, GameInstall? install, XenModDraft? draft, Action<XenModDraft>? onDraftChanged = null)
    {
        _catalog = catalog ?? draft?.Catalog;
        _install = install;
        _draft = draft;
        _onDraftChanged = onDraftChanged;

        Title = "XENON - 3D Workshop";
        Width = 1500;
        Height = 940;
        MinWidth = 1200;
        MinHeight = 760;
        Background = PageBrush;

        Content = BuildLayout();
        WireEvents();
        _viewport.SetScene(null);
        RefreshBaseList();
        RefreshDraftList();
        RefreshDocumentUi();
    }

    // ------------------------------------------------------------------ layout

    private Control BuildLayout()
    {
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(18, 14, 18, 10)
        };

        var header = new StackPanel { Spacing = 1 };
        header.Children.Add(new TextBlock { Text = "XENON 3D WORKSHOP", FontSize = 24, FontWeight = FontWeight.Bold, Foreground = TextBrush, LetterSpacing = 2.5 });
        header.Children.Add(Label("Open a base model from the game, change its mesh, materials, parts, hardpoints and stats, then save one .xen package.", 12, MutedBrush));
        root.Children.Add(header);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("312,*,398"), ColumnSpacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        body.Children.Add(BuildLeftPanel());
        var center = BuildCenterPanel();
        Grid.SetColumn(center, 1);
        body.Children.Add(center);
        var right = BuildRightPanel();
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        Grid.SetRow(_statusText, 2);
        root.Children.Add(_statusText);
        return root;
    }

    private Control BuildLeftPanel()
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(SectionTitle("1. BASE FROM GAME"));
        stack.Children.Add(Label("Read-only list of scanned game entries. Opening a copy creates a new entry in the open mod; the game's model is cloned at runtime by the loader.", 11, MutedBrush));
        _typeFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        stack.Children.Add(_typeFilter);
        stack.Children.Add(_baseSearch);
        _baseList.SelectionMode = SelectionMode.Single;
        _baseList.ItemTemplate = new FuncDataTemplate<BaseRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        stack.Children.Add(_baseList);
        var baseButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        _openNewBaseButton.Margin = new Thickness(0, 0, 6, 4);
        _openOverrideBaseButton.Margin = new Thickness(0, 0, 0, 4);
        baseButtons.Children.Add(_openNewBaseButton);
        baseButtons.Children.Add(_openOverrideBaseButton);
        stack.Children.Add(baseButtons);

        stack.Children.Add(SectionTitle("2. ENTRIES IN THE OPEN MOD", 8));
        _draftList.SelectionMode = SelectionMode.Single;
        _draftList.ItemTemplate = new FuncDataTemplate<DraftRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        stack.Children.Add(_draftList);
        stack.Children.Add(_openDraftButton);
        stack.Children.Add(Label("If no mod is open, opening a base model creates 'com.owner.mymod' with the scanned game version. Saved files go to the game's mods folder or wherever you choose.", 11, MutedBrush).WithMargin(0, 4, 0, 0));

        var card = Card();
        card.Child = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        return card;
    }

    private Control BuildCenterPanel()
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,282"), RowSpacing = 8 };

        var viewportBorder = new Border
        {
            Background = Brush.Parse("#0A1017"),
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = _viewport
        };
        grid.Children.Add(viewportBorder);

        var meshTools = new StackPanel { Spacing = 3 };
        var meshRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        meshRow.Children.Add(_importObjButton);
        meshRow.Children.Add(_exportObjButton);
        meshRow.Children.Add(_reloadMeshButton);
        meshRow.Children.Add(_resetViewButton);
        meshTools.Children.Add(meshRow);
        meshTools.Children.Add(_meshInfo);
        Grid.SetRow(meshTools, 1);
        grid.Children.Add(meshTools);

        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        lower.Children.Add(BuildPartsPanel());
        var hpPanel = BuildHardpointsPanel();
        Grid.SetColumn(hpPanel, 1);
        lower.Children.Add(hpPanel);
        Grid.SetRow(lower, 2);
        grid.Children.Add(lower);
        return grid;
    }

    private Control BuildPartsPanel()
    {
        var card = Card();
        card.Padding = new Thickness(8, 7, 8, 7);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), RowSpacing = 2 };
        var header = new StackPanel { Spacing = 0 };
        header.Children.Add(SectionTitle("PARTS / ATTACHMENTS", 0, 11));
        header.Children.Add(Label("Scene markers: fuselage, wings, engines, pylons and attachments.", 10, MutedBrush));
        grid.Children.Add(header);
        Grid.SetRow(_partsList, 1);
        _partsList.SelectionMode = SelectionMode.Single;
        _partsList.ItemTemplate = new FuncDataTemplate<PartRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        grid.Children.Add(_partsList);

        var addRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _partTemplateCombo.Width = 148;
        _partTemplateCombo.MinHeight = 27;
        _partTemplateCombo.Padding = new Thickness(8, 2);
        _partTemplateCombo.Margin = new Thickness(0, 0, 4, 2);
        _partTemplateCombo.ItemTemplate = new FuncDataTemplate<WorkshopPartTemplate>((t, _) => new TextBlock { Text = t == null ? string.Empty : t.Label + " (" + t.PartType + ")" });
        _addPartButton.Margin = new Thickness(0, 0, 4, 2);
        _removePartButton.Margin = new Thickness(0, 0, 4, 2);
        _togglePartButton.Margin = new Thickness(0, 0, 4, 2);
        addRow.Children.Add(_partTemplateCombo);
        addRow.Children.Add(_addPartButton);
        addRow.Children.Add(_removePartButton);
        addRow.Children.Add(_togglePartButton);
        Grid.SetRow(addRow, 2);
        grid.Children.Add(addRow);

        var edit1 = new WrapPanel { Orientation = Orientation.Horizontal };
        edit1.Children.Add(InlineLabel("X")); edit1.Children.Add(_partX);
        edit1.Children.Add(InlineLabel("Y")); edit1.Children.Add(_partY);
        edit1.Children.Add(InlineLabel("Z")); edit1.Children.Add(_partZ);
        edit1.Children.Add(InlineLabel("Mat")); edit1.Children.Add(_partMat);
        Grid.SetRow(edit1, 3);
        grid.Children.Add(edit1);

        var edit2 = new WrapPanel { Orientation = Orientation.Horizontal };
        edit2.Children.Add(InlineLabel("Scale")); edit2.Children.Add(_partSx); edit2.Children.Add(_partSy); edit2.Children.Add(_partSz);
        _applyPartButton.Margin = new Thickness(4, 0, 0, 0);
        edit2.Children.Add(_applyPartButton);
        Grid.SetRow(edit2, 4);
        grid.Children.Add(edit2);

        card.Child = grid;
        return card;
    }

    private Control BuildHardpointsPanel()
    {
        var card = Card();
        card.Padding = new Thickness(8, 7, 8, 7);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), RowSpacing = 2 };
        var header = new StackPanel { Spacing = 0 };
        header.Children.Add(SectionTitle("HARDPOINTS", 0, 11));
        header.Children.Add(Label("Weapon stations; weapons can set integration targets.", 10, MutedBrush));
        grid.Children.Add(header);
        _hardpointsList.SelectionMode = SelectionMode.Single;
        _hardpointsList.ItemTemplate = new FuncDataTemplate<HardpointRow>((row, _) => row == null ? new TextBlock() : BuildListRow(row.Title, row.Subtitle));
        Grid.SetRow(_hardpointsList, 1);
        grid.Children.Add(_hardpointsList);

        var addRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _addHpButton.Margin = new Thickness(0, 0, 4, 2);
        _removeHpButton.Margin = new Thickness(0, 0, 4, 2);
        addRow.Children.Add(_addHpButton);
        addRow.Children.Add(_removeHpButton);
        Grid.SetRow(addRow, 2);
        grid.Children.Add(addRow);

        var edit1 = new WrapPanel { Orientation = Orientation.Horizontal };
        edit1.Children.Add(InlineLabel("Name")); edit1.Children.Add(_hpName);
        edit1.Children.Add(InlineLabel("X")); edit1.Children.Add(_hpX);
        edit1.Children.Add(InlineLabel("Y")); edit1.Children.Add(_hpY);
        edit1.Children.Add(InlineLabel("Z")); edit1.Children.Add(_hpZ);
        edit1.Children.Add(InlineLabel("#")); edit1.Children.Add(_hpIndex);
        Grid.SetRow(edit1, 3);
        grid.Children.Add(edit1);

        var edit2 = new WrapPanel { Orientation = Orientation.Horizontal };
        edit2.Children.Add(InlineLabel("Weapon")); edit2.Children.Add(_hpWeapon);
        edit2.Children.Add(InlineLabel("Aircraft")); edit2.Children.Add(_hpAircraft);
        _applyHpButton.Margin = new Thickness(4, 0, 0, 0);
        edit2.Children.Add(_applyHpButton);
        Grid.SetRow(edit2, 4);
        grid.Children.Add(edit2);

        card.Child = grid;
        return card;
    }

    private Control BuildRightPanel()
    {
        var card = Card();
        card.Padding = new Thickness(12, 10, 8, 10);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        _docTitle.Margin = new Thickness(0, 0, 4, 6);
        grid.Children.Add(_docTitle);

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        _saveButton.Margin = new Thickness(0, 0, 5, 4);
        _saveAsButton.Margin = new Thickness(0, 0, 5, 4);
        _previewButton.Margin = new Thickness(0, 0, 0, 4);
        buttons.Children.Add(_saveButton);
        buttons.Children.Add(_saveAsButton);
        buttons.Children.Add(_previewButton);
        Grid.SetRow(buttons, 1);
        grid.Children.Add(buttons);

        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 4, 0) };
        stack.Children.Add(_rightDynamicPanel);
        stack.Children.Add(SectionTitle("CHECKS", 4, 11));
        stack.Children.Add(_issuesText);
        var scroll = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);
        card.Child = grid;
        return card;
    }

    private static Border Card() => new()
    {
        Background = CardBrush,
        BorderBrush = CardBorderBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(12)
    };

    private static Button MakeButton(string text, bool primary = false) => new()
    {
        Content = text,
        Background = primary ? AccentBrush : ButtonBrush,
        Foreground = primary ? AccentTextBrush : TextBrush,
        FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
        Padding = new Thickness(9, 4),
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(0)
    };

    private static TextBox SmallBox(double width = 50) => new()
    {
        Width = width,
        FontSize = 10.5,
        FontFamily = MonoFont,
        Background = InputBrush,
        Foreground = TextBrush,
        BorderBrush = CardBorderBrush,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(5, 2),
        Margin = new Thickness(0, 0, 3, 2)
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

    private static TextBlock SectionTitle(string text, double top = 0, double size = 12) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeight.SemiBold,
        Foreground = AccentBrush,
        LetterSpacing = 0.7,
        Margin = new Thickness(0, top, 0, 2)
    };

    private static TextBlock InlineLabel(string text) => new()
    {
        Text = text,
        Foreground = MutedBrush,
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 3, 3)
    };

    private static Control BuildListRow(string title, string subtitle)
    {
        var stack = new StackPanel { Margin = new Thickness(4, 2.5), Spacing = 0 };
        stack.Children.Add(new TextBlock { Text = title, Foreground = TextBrush, FontWeight = FontWeight.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        stack.Children.Add(new TextBlock { Text = subtitle, Foreground = MutedBrush, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis });
        return stack;
    }

    // ------------------------------------------------------------------ events

    private void WireEvents()
    {
        _typeFilter.SelectionChanged += (_, _) => RefreshBaseList();
        _baseSearch.TextChanged += (_, _) => RefreshBaseList();
        _baseList.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection) return;
            var has = _baseList.SelectedItem is BaseRow;
            _openNewBaseButton.IsEnabled = has;
            _openOverrideBaseButton.IsEnabled = has;
        };
        _openNewBaseButton.Click += (_, _) => OpenSelectedBase(asOverride: false);
        _openOverrideBaseButton.Click += (_, _) => OpenSelectedBase(asOverride: true);
        _draftList.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection) return;
            _openDraftButton.IsEnabled = _draftList.SelectedItem is DraftRow;
        };
        _openDraftButton.Click += (_, _) => OpenSelectedDraftEntry();

        _importObjButton.Click += async (_, _) => await ImportObjAsync();
        _exportObjButton.Click += async (_, _) => await ExportObjAsync();
        _reloadMeshButton.Click += (_, _) => ReloadMesh();
        _resetViewButton.Click += (_, _) => _viewport.ResetCamera();

        _partsList.SelectionChanged += (_, _) =>
        {
            if (_refreshingUi || _syncingSelection) return;
            _selectedPartIndex = _partsList.SelectedIndex;
            FillPartEditor();
        };
        _addPartButton.Click += (_, _) => AddPartFromTemplate();
        _removePartButton.Click += (_, _) => RemoveSelectedPart();
        _togglePartButton.Click += (_, _) => ToggleSelectedPart();
        _applyPartButton.Click += (_, _) => ApplyPartEditor();

        _hardpointsList.SelectionChanged += (_, _) =>
        {
            if (_refreshingUi || _syncingSelection) return;
            _selectedHpIndex = _hardpointsList.SelectedIndex;
            _viewport.SelectHardpoint(_selectedHpIndex);
            FillHardpointEditor();
        };
        _viewport.HardpointClicked = index =>
        {
            if (_doc == null || index < 0 || index >= _doc.Scene.Hardpoints.Count) return;
            _selectedHpIndex = index;
            _syncingSelection = true;
            try { _hardpointsList.SelectedIndex = index; } finally { _syncingSelection = false; }
            _viewport.SelectHardpoint(index);
            FillHardpointEditor();
        };
        _addHpButton.Click += (_, _) => AddHardpoint();
        _removeHpButton.Click += (_, _) => RemoveSelectedHardpoint();
        _applyHpButton.Click += (_, _) => ApplyHardpointEditor();

        _saveButton.Click += async (_, _) => await SaveAsync(saveAs: false);
        _saveAsButton.Click += async (_, _) => await SaveAsync(saveAs: true);
        _previewButton.Click += (_, _) => PreviewExport();
    }

    // ------------------------------------------------------------------ base picker / open entry

    private void RefreshBaseList()
    {
        var catalog = _catalog ?? _draft?.Catalog;
        _syncingSelection = true;
        try
        {
            var selectedId = (_baseList.SelectedItem as BaseRow)?.Entry.Id;
            var rows = new List<BaseRow>();
            if (catalog != null)
            {
                var filterIndex = _typeFilter.SelectedIndex;
                var search = (_baseSearch.Text ?? string.Empty).Trim();
                foreach (var entry in catalog.Entries)
                {
                    if (!XenKinds.IsContent(entry.Kind)) continue;
                    var type = WorkshopDocument.Classify(entry);
                    var matchesFilter = filterIndex switch
                    {
                        1 => type == WorkshopContentType.Plane,
                        2 => type == WorkshopContentType.Missile,
                        3 => type == WorkshopContentType.Nuke,
                        4 => type == WorkshopContentType.Car,
                        5 => type == WorkshopContentType.Map,
                        _ => true
                    };
                    if (!matchesFilter) continue;
                    if (search.Length > 0 && !entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                        !entry.Key.Contains(search, StringComparison.OrdinalIgnoreCase) && !entry.Id.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                    rows.Add(new BaseRow(entry, type));
                }
            }
            _baseList.ItemsSource = rows;
            _baseList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Entry.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        }
        finally { _syncingSelection = false; }
        _openNewBaseButton.IsEnabled = _baseList.SelectedItem is BaseRow;
        _openOverrideBaseButton.IsEnabled = _baseList.SelectedItem is BaseRow;
    }

    private void OpenSelectedBase(bool asOverride)
    {
        if (_baseList.SelectedItem is not BaseRow row) { SetStatus("Select a base model on the left first.", true); return; }
        var catalog = _catalog ?? _draft?.Catalog;
        if (catalog == null) { SetStatus("Scan the game in the main editor window first: the workshop needs the catalog.", true); return; }
        try
        {
            if (_draft == null)
            {
                _draft = XenModDraft.CreateNew("com.owner.mymod", "My Workshop Mod", Environment.UserName ?? "Owner", catalog, "1.0.0", "Created in the Xenon 3D workshop.");
                _onDraftChanged?.Invoke(_draft);
            }
            if (_draft.Catalog == null) _draft.Catalog = catalog;
            var entry = asOverride ? _draft.AddOverride(row.Entry) : _draft.CloneAsNew(row.Entry, MakeSuggestedKey(row.Entry), SuggestedName(row.Entry));
            RefreshDraftList(entry.Id);
            OpenDraftEntry(entry);
            SetStatus(asOverride
                ? $"Opened override for {row.Entry.Kind} '{row.Entry.Key}' in the workshop. Stats save with the mod; the 3D scene and mesh are preview only and are not exported for an override. Use 'Open copy as new entry' to export a model."
                : $"Cloned {row.Entry.Kind} '{row.Entry.Key}' as new entry '{entry.Key}'. Edit the mesh, parts and stats, then save.");
        }
        catch (Exception ex)
        {
            SetStatus("Could not open base model: " + ex.Message, true);
        }
    }

    private string MakeSuggestedKey(GameCatalogEntry baseEntry)
    {
        var stem = baseEntry.Key.Length > 56 ? baseEntry.Key.Substring(0, 56) : baseEntry.Key;
        var candidate = stem + "_WS";
        var n = 2;
        while ((_draft != null && _draft.Entries.Any(e => e.IsNew && e.Kind == baseEntry.Kind && string.Equals(e.Key, candidate, StringComparison.OrdinalIgnoreCase))) || !XenIds.IsValidKey(candidate))
        {
            var suffix = "_" + n++;
            var cut = stem.Length + suffix.Length > 64 ? 64 - suffix.Length : stem.Length;
            candidate = stem.Substring(0, cut) + suffix;
        }
        return candidate;
    }

    private static string SuggestedName(GameCatalogEntry baseEntry) => baseEntry.Name + " Workshop";

    private void RefreshDraftList(string? selectId = null)
    {
        _syncingSelection = true;
        try
        {
            var previous = selectId ?? (_draftList.SelectedItem as DraftRow)?.Entry.Id;
            var rows = (_draft?.Entries ?? new List<XenDraftEntry>()).Select(e => new DraftRow(e)).ToList();
            _draftList.ItemsSource = rows;
            _draftList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Entry.Id, previous, StringComparison.OrdinalIgnoreCase));
        }
        finally { _syncingSelection = false; }
        _openDraftButton.IsEnabled = _draftList.SelectedItem is DraftRow;
    }

    private void OpenSelectedDraftEntry()
    {
        if (_draftList.SelectedItem is not DraftRow row) { SetStatus("Select an entry in the open mod first.", true); return; }
        OpenDraftEntry(row.Entry);
    }

    private void OpenDraftEntry(XenDraftEntry entry)
    {
        if (_draft == null) { SetStatus("No mod is open.", true); return; }
        var catalog = _catalog ?? _draft.Catalog ?? new GameCatalog();
        var baseEntry = catalog.Find(entry.Kind, entry.BasedOn);
        _doc = new WorkshopDocument(_draft, entry, catalog, baseEntry, _install);
        _module = _registry.For(_doc.ContentType);
        _selectedPartIndex = -1;
        _selectedHpIndex = -1;
        _viewport.SelectHardpoint(-1);
        var loadedFromPackage = false;
        try { loadedFromPackage = CleanWorkshopExporter.LoadFromPackage(_doc); }
        catch (Exception ex) { SetStatus("Could not read workshop assets from the package: " + ex.Message, true); }

        if (!loadedFromPackage)
        {
            var sceneReady = false;
            try
            {
                _module.PrepareScene(_doc);
                sceneReady = true;
            }
            catch (Exception ex)
            {
                SetStatus($"{_module.Title} module could not prepare its scene: {ex.Message}", true);
            }
            _ = sceneReady;
            if (_doc.ContentType == WorkshopContentType.Map)
            {
                if (_doc.Scene.Mesh.IsEmpty) BuildMapTerrainPreview(_doc, "flat terrain grid from map settings");
            }
            else if (_doc.Scene.Mesh.IsEmpty)
            {
                if (!GameMeshWorkshopLoader.TryLoadGameMesh(_doc, out var meshMessage))
                {
                    GameMeshWorkshopLoader.UseFallbackPreview(_doc, meshMessage, out _);
                }
            }
        }
        GameMeshWorkshopLoader.EnsureMaterialColors(_doc.Scene, SafePartTemplates(_doc).Select(p => p.DefaultMaterial));
        _viewport.SetScene(_doc.Scene, resetCamera: true);
        RefreshDocumentUi();
        if (loadedFromPackage)
            SetStatus($"Opened {entry.Id} from the mod with its exported workshop scene. Delete stale mesh assets by re-exporting, or reload the game mesh.");
        else
            SetStatus($"Opened {entry.Id} ({WorkshopModuleRegistry.TypeLabel(_doc.ContentType)}): {MeshSourceStatus(_doc)}");
    }

    private static string MeshSourceStatus(WorkshopDocument doc)
    {
        if (doc.Scene.Mesh == null || doc.Scene.Mesh.IsEmpty) return "no mesh loaded.";
        return doc.Scene.Mesh.Source switch
        {
            "game-mesh" => "real game mesh loaded from the installed game. " + doc.Scene.Mesh.Summary(),
            "builtin-preview" => "built-in preview box (NOT the game mesh). " + doc.Scene.MeshDescription,
            "procedural-map-grid" => "terrain grid preview. " + doc.Scene.MeshDescription,
            _ => doc.Scene.Mesh.Summary()
        };
    }

    private static void BuildMapTerrainPreview(WorkshopDocument doc, string label)
    {
        var width = doc.Scene.MapSizeX > 0 ? doc.Scene.MapSizeX : 8192f;
        var depth = doc.Scene.MapSizeY > 0 ? doc.Scene.MapSizeY : 8192f;
        // Map sizes are in metres and can be tens of kilometres. Normalise to a readable preview grid.
        var scale = 1f;
        var largest = MathF.Max(width, depth);
        if (largest > 1000f) scale = 1000f / largest;
        var mesh = EditableMesh.Grid(width * scale, depth * scale, 24, 24, doc.Entry.Key + "_terrain");
        mesh.Source = "procedural-map-grid";
        doc.Scene.Mesh = mesh;
        doc.Scene.MeshName = mesh.Name;
        doc.Scene.MeshDescription = $"Flat terrain grid preview for map settings ({label}). This is a procedural grid, NOT the game terrain. Map size {width:0} x {depth:0} m, latitude {doc.Scene.Latitude:0.##}.";
        GameMeshWorkshopLoader.EnsureMaterialColors(doc.Scene, new[] { "Terrain" });
    }

    // ------------------------------------------------------------------ mesh import / export / reload

    private async Task ImportObjAsync()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a Wavefront OBJ mesh",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Wavefront OBJ") { Patterns = new[] { "*.obj" } } }
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(path)) return;
            var mesh = EditableMesh.ImportObjFile(path!, out var error);
            if (mesh == null) { SetStatus("OBJ import failed: " + error, true); return; }
            mesh.Source = "obj-import";
            _doc.Scene.Mesh = mesh;
            _doc.Scene.MeshName = mesh.Name;
            _doc.Scene.MeshDescription = $"Imported OBJ '{Path.GetFileName(path)}': {mesh.Summary()}";
            GameMeshWorkshopLoader.EnsureMaterialColors(_doc.Scene);
            _viewport.SetScene(_doc.Scene, resetCamera: true);
            RefreshDocumentUi();
            SetStatus($"Imported OBJ mesh '{mesh.Name}': {mesh.Summary()}");
        }
        catch (Exception ex) { SetStatus("OBJ import failed: " + ex.Message, true); }
    }

    private async Task ExportObjAsync()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        if (_doc.Scene.Mesh.IsEmpty) { SetStatus("There is no mesh to export. Load or import a mesh first.", true); return; }
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export mesh as Wavefront OBJ",
                SuggestedFileName = _doc.Entry.Key + ".obj",
                DefaultExtension = "obj",
                FileTypeChoices = new[] { new FilePickerFileType("Wavefront OBJ") { Patterns = new[] { "*.obj" } } },
                ShowOverwritePrompt = true
            });
            var path = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!path!.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)) path += ".obj";
            if (!_doc.Scene.Mesh.ExportObj(path, out var error)) { SetStatus("OBJ export failed: " + error, true); return; }
            SetStatus($"Mesh exported to {path} ({_doc.Scene.Mesh.VertexCountLabelForStatus()}).");
        }
        catch (Exception ex) { SetStatus("OBJ export failed: " + ex.Message, true); }
    }

    private void ReloadMesh()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        if (_doc.ContentType == WorkshopContentType.Map)
        {
            BuildMapTerrainPreview(_doc, "reload");
            GameMeshWorkshopLoader.EnsureMaterialColors(_doc.Scene, new[] { "Terrain" });
            _viewport.SetScene(_doc.Scene, resetCamera: true);
            RefreshDocumentUi();
            SetStatus("Reloaded the procedural map terrain grid preview.");
            return;
        }
        if (GameMeshWorkshopLoader.TryLoadGameMesh(_doc, out var message))
            SetStatus("Loaded real game mesh: " + message);
        else
        {
            GameMeshWorkshopLoader.UseFallbackPreview(_doc, message, out _);
            SetStatus("Real game mesh not available; " + message, true);
        }
        _viewport.SetScene(_doc.Scene, resetCamera: true);
        RefreshDocumentUi();
    }

    // ------------------------------------------------------------------ save / preview

    private async Task SaveAsync(bool saveAs)
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        var draft = _doc.Draft;
        var path = !saveAs ? draft.SourcePath : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save Xenon mod package",
                    SuggestedFileName = SafeFileName(draft.Manifest.Id) + ".xen",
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
            var result = CleanWorkshopExporter.ExportAndSave(_doc, path);
            _doc.Draft.SourcePath = Path.GetFullPath(path);
            _onDraftChanged?.Invoke(_doc.Draft);
            var message = _doc.Entry.IsNew
                ? $"Saved {path}: {_doc.Draft.Entries.Count} entries, {_doc.Entry.Assets.Count} assets on this entry, {result.Warnings.Count()} warning(s). The loader reads this .xen package."
                : $"Saved {path}: {_doc.Draft.Entries.Count} entries, {result.Warnings.Count()} warning(s). Override values were saved; the 3D scene and mesh are preview only and were not exported for this override.";
            SetStatus(message);
            RefreshDraftList(_doc.Entry.Id);
            RefreshDocumentUi();
        }
        catch (XenPackageException ex)
        {
            SetStatus("Not saved: " + FirstLine(ex.Message), true);
            RefreshIssuesText();
        }
        catch (Exception ex) { SetStatus("Not saved: " + ex.Message, true); }
    }

    private void PreviewExport()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        try
        {
            var preview = CleanWorkshopExporter.ExportPreview(_doc);
            var errors = preview.Validation.Errors.Count();
            var warnings = preview.Validation.Warnings.Count();
            var overrideNote = _doc.Entry.IsNew ? string.Empty : " Override: scene and mesh are preview only and are not attached.";
            var assetsText = preview.AttachedPaths.Count == 0 ? "no workshop assets" : $"{preview.AttachedPaths.Count} workshop assets ({string.Join(", ", preview.AttachedPaths)})";
            var status = $"Preview export: {assetsText}.{overrideNote} Validation: {(preview.Validation.IsValid ? "VALID" : "INVALID")}, {errors} error(s), {warnings} warning(s).";
            SetStatus(status, errors > 0);
            RefreshIssuesText();
            RefreshDocumentUi();
        }
        catch (Exception ex) { SetStatus("Preview export failed: " + ex.Message, true); }
    }
}
