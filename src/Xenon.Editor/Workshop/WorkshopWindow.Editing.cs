using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Xenon.Core.Editing;
using Xenon.Core.Packages;
using Xenon.Core.Scanning;
using Xenon.Workshop;

namespace Xenon.Editor.Workshop;

public sealed partial class WorkshopWindow
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------------ refresh

    private void RefreshDocumentUi()
    {
        var doc = _doc;
        if (doc == null)
        {
            _docTitle.Text = "No entry open";
        }
        else
        {
            var mode = doc.Entry.IsNew ? "[NEW]" : "[OVERRIDE]";
            _docTitle.Text = $"{doc.Entry.Name} {mode}\n{doc.Entry.Key} | {WorkshopModuleRegistry.TypeLabel(doc.ContentType)} | based on {doc.Entry.BasedOn} | module: {_module?.Title ?? "-"}";
        }
        _saveButton.IsEnabled = doc != null;
        _saveAsButton.IsEnabled = doc != null;
        _previewButton.IsEnabled = doc != null;
        _importObjButton.IsEnabled = doc != null;
        _exportObjButton.IsEnabled = doc != null && doc.Scene.Mesh != null && !doc.Scene.Mesh.IsEmpty;
        _reloadMeshButton.IsEnabled = doc != null;
        _resetViewButton.IsEnabled = doc != null;
        UpdateMeshInfo();
        RefreshPartTemplates();
        RefreshPartsList();
        RefreshHardpointsList();
        RefreshRightPanel();
    }

    private void UpdateMeshInfo()
    {
        var doc = _doc;
        if (doc == null) { _meshInfo.Text = string.Empty; return; }
        var mesh = doc.Scene.Mesh;
        if (mesh == null || mesh.IsEmpty)
        {
            _meshInfo.Text = "No mesh loaded. Use Import OBJ, or Reload game mesh to try the game model again.";
            return;
        }
        _meshInfo.Text = mesh.Summary() + "\n" + (string.IsNullOrWhiteSpace(doc.Scene.MeshDescription) ? "Source: " + mesh.Source : doc.Scene.MeshDescription);
    }

    private IReadOnlyList<WorkshopPartTemplate> SafePartTemplates(WorkshopDocument doc)
    {
        if (_module == null) return Array.Empty<WorkshopPartTemplate>();
        try { return (_module.Parts(doc) ?? Array.Empty<WorkshopPartTemplate>()).Where(p => p != null).ToList(); }
        catch { return Array.Empty<WorkshopPartTemplate>(); }
    }

    private void RefreshPartTemplates()
    {
        var doc = _doc;
        if (doc == null || _module == null)
        {
            _partTemplateCombo.ItemsSource = Array.Empty<WorkshopPartTemplate>();
            _addPartButton.IsEnabled = false;
            return;
        }
        var templates = SafePartTemplates(doc);
        var previous = (_partTemplateCombo.SelectedItem as WorkshopPartTemplate)?.Id;
        _partTemplateCombo.ItemsSource = templates;
        var index = templates.ToList().FindIndex(t => string.Equals(t.Id, previous, StringComparison.OrdinalIgnoreCase));
        _partTemplateCombo.SelectedIndex = index >= 0 ? index : (templates.Count > 0 ? 0 : -1);
        _addPartButton.IsEnabled = templates.Count > 0;
    }

    private void RefreshPartsList()
    {
        var doc = _doc;
        _refreshingUi = true;
        try
        {
            var rows = doc == null ? new List<PartRow>() : doc.Scene.Parts.Select((p, i) => new PartRow(i, p)).ToList();
            if (_selectedPartIndex >= rows.Count) _selectedPartIndex = rows.Count - 1;
            if (_selectedPartIndex < -1) _selectedPartIndex = -1;
            _partsList.ItemsSource = rows;
            _partsList.SelectedIndex = _selectedPartIndex;
        }
        finally { _refreshingUi = false; }
        FillPartEditor();
        var hasSelection = _selectedPartIndex >= 0 && doc != null && _selectedPartIndex < doc.Scene.Parts.Count;
        _removePartButton.IsEnabled = hasSelection;
        _togglePartButton.IsEnabled = hasSelection;
        _applyPartButton.IsEnabled = hasSelection;
    }

    private void FillPartEditor()
    {
        var part = _doc != null && _selectedPartIndex >= 0 && _selectedPartIndex < _doc.Scene.Parts.Count ? _doc.Scene.Parts[_selectedPartIndex] : null;
        if (part == null)
        {
            foreach (var box in new[] { _partX, _partY, _partZ, _partSx, _partSy, _partSz, _partMat }) box.Text = string.Empty;
            return;
        }
        _partX.Text = F(part.X); _partY.Text = F(part.Y); _partZ.Text = F(part.Z);
        _partSx.Text = F(part.ScaleX); _partSy.Text = F(part.ScaleY); _partSz.Text = F(part.ScaleZ);
        _partMat.Text = part.MaterialSlot;
    }

    private void AddPartFromTemplate()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        if (_partTemplateCombo.SelectedItem is not WorkshopPartTemplate template) { SetStatus("Pick a part template first.", true); return; }
        var part = new WorkshopPart
        {
            Id = UniquePartId(template.Id),
            Label = string.IsNullOrWhiteSpace(template.Label) ? template.Id : template.Label,
            PartType = string.IsNullOrWhiteSpace(template.PartType) ? "attachment" : template.PartType,
            X = template.X, Y = template.Y, Z = template.Z,
            ScaleX = template.ScaleX == 0 ? 1f : template.ScaleX,
            ScaleY = template.ScaleY == 0 ? 1f : template.ScaleY,
            ScaleZ = template.ScaleZ == 0 ? 1f : template.ScaleZ,
            MaterialSlot = string.IsNullOrWhiteSpace(template.DefaultMaterial) ? "Main" : template.DefaultMaterial,
            Visible = true
        };
        _doc.Scene.Parts.Add(part);
        _selectedPartIndex = _doc.Scene.Parts.Count - 1;
        GameMeshWorkshopLoader.EnsureMaterialColors(_doc.Scene, new[] { part.MaterialSlot });
        _viewport.SetScene(_doc.Scene);
        RefreshDocumentUi();
        SetStatus($"Added part '{part.Label}' ({part.PartType}) at {F(part.X)}, {F(part.Y)}, {F(part.Z)}.");
    }

    private string UniquePartId(string rawId)
    {
        var stem = new string((rawId ?? "part").ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray()).Trim('_');
        if (stem.Length == 0) stem = "part";
        if (stem.Length > 40) stem = stem.Substring(0, 40);
        var existing = _doc?.Scene.Parts.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(stem)) return stem;
        var n = 2;
        while (existing.Contains(stem + "_" + n)) n++;
        return stem + "_" + n;
    }

    private void RemoveSelectedPart()
    {
        if (_doc == null || _selectedPartIndex < 0 || _selectedPartIndex >= _doc.Scene.Parts.Count) { SetStatus("Select a part first.", true); return; }
        var removed = _doc.Scene.Parts[_selectedPartIndex];
        _doc.Scene.Parts.RemoveAt(_selectedPartIndex);
        if (_selectedPartIndex >= _doc.Scene.Parts.Count) _selectedPartIndex = _doc.Scene.Parts.Count - 1;
        _viewport.SetScene(_doc.Scene);
        RefreshPartsList();
        RefreshRightPanel();
        SetStatus($"Removed part '{removed.Label}'.");
    }

    private void ToggleSelectedPart()
    {
        if (_doc == null || _selectedPartIndex < 0 || _selectedPartIndex >= _doc.Scene.Parts.Count) { SetStatus("Select a part first.", true); return; }
        var part = _doc.Scene.Parts[_selectedPartIndex];
        part.Visible = !part.Visible;
        _viewport.SetScene(_doc.Scene);
        RefreshPartsList();
        SetStatus($"Part '{part.Label}' is now {(part.Visible ? "visible" : "hidden")} in the viewport and in the saved scene.");
    }

    private void ApplyPartEditor()
    {
        if (_doc == null || _selectedPartIndex < 0 || _selectedPartIndex >= _doc.Scene.Parts.Count) { SetStatus("Select a part first.", true); return; }
        if (!TryFloat(_partX.Text, out var x) || !TryFloat(_partY.Text, out var y) || !TryFloat(_partZ.Text, out var z) ||
            !TryFloat(_partSx.Text, out var sx) || !TryFloat(_partSy.Text, out var sy) || !TryFloat(_partSz.Text, out var sz))
        {
            SetStatus("Part position and scale must be numbers (use a dot for decimals).", true);
            return;
        }
        var part = _doc.Scene.Parts[_selectedPartIndex];
        var mat = (_partMat.Text ?? string.Empty).Trim();
        if (mat.Length == 0) mat = "Main";
        part.X = x; part.Y = y; part.Z = z;
        part.ScaleX = sx == 0 ? 0.001f : sx; part.ScaleY = sy == 0 ? 0.001f : sy; part.ScaleZ = sz == 0 ? 0.001f : sz;
        part.MaterialSlot = mat;
        GameMeshWorkshopLoader.EnsureMaterialColors(_doc.Scene, new[] { mat });
        _viewport.SetScene(_doc.Scene);
        RefreshPartsList();
        RefreshRightPanel();
        SetStatus($"Updated part '{part.Label}'.");
    }

    private void RefreshHardpointsList()
    {
        var doc = _doc;
        _refreshingUi = true;
        try
        {
            var rows = doc == null ? new List<HardpointRow>() : doc.Scene.Hardpoints.Select((h, i) => new HardpointRow(i, h)).ToList();
            if (_selectedHpIndex >= rows.Count) _selectedHpIndex = rows.Count - 1;
            if (_selectedHpIndex < -1) _selectedHpIndex = -1;
            _hardpointsList.ItemsSource = rows;
            _hardpointsList.SelectedIndex = _selectedHpIndex;
        }
        finally { _refreshingUi = false; }
        _viewport.SelectHardpoint(_selectedHpIndex);
        FillHardpointEditor();
        var hasSelection = _selectedHpIndex >= 0 && doc != null && _selectedHpIndex < doc.Scene.Hardpoints.Count;
        _removeHpButton.IsEnabled = hasSelection;
        _applyHpButton.IsEnabled = hasSelection;
    }

    private void FillHardpointEditor()
    {
        var hp = _doc != null && _selectedHpIndex >= 0 && _selectedHpIndex < _doc.Scene.Hardpoints.Count ? _doc.Scene.Hardpoints[_selectedHpIndex] : null;
        if (hp == null)
        {
            foreach (var box in new[] { _hpName, _hpX, _hpY, _hpZ, _hpWeapon, _hpAircraft, _hpIndex }) box.Text = string.Empty;
            return;
        }
        _hpName.Text = hp.Name; _hpX.Text = F(hp.X); _hpY.Text = F(hp.Y); _hpZ.Text = F(hp.Z);
        _hpWeapon.Text = hp.WeaponKey; _hpAircraft.Text = hp.AircraftKey; _hpIndex.Text = hp.Index.ToString(CultureInfo.InvariantCulture);
    }

    private void AddHardpoint()
    {
        if (_doc == null) { SetStatus("Open an entry first.", true); return; }
        var index = _doc.Scene.Hardpoints.Count;
        var hp = new WorkshopHardpoint { Name = "Hardpoint " + (index + 1), Index = index };
        if (string.Equals(_doc.Entry.Kind, XenKinds.Aircraft, StringComparison.Ordinal))
        {
            hp.AircraftKey = _doc.Entry.Key;
        }
        else if (string.Equals(_doc.Entry.Kind, XenKinds.Weapon, StringComparison.Ordinal))
        {
            hp.WeaponKey = _doc.Entry.Key;
            hp.AircraftKey = _doc.Draft.Entries.FirstOrDefault(e => e.IsNew && string.Equals(e.Kind, XenKinds.Aircraft, StringComparison.Ordinal))?.Key ?? string.Empty;
        }
        _doc.Scene.Hardpoints.Add(hp);
        _selectedHpIndex = _doc.Scene.Hardpoints.Count - 1;
        WorkshopHardpointSync.SyncIntegration(_doc);
        _viewport.SetScene(_doc.Scene);
        RefreshHardpointsList();
        RefreshIssuesText();
        SetStatus($"Added hardpoint '{hp.Name}' at index {hp.Index}." + HardpointNote());
    }

    private void RemoveSelectedHardpoint()
    {
        if (_doc == null || _selectedHpIndex < 0 || _selectedHpIndex >= _doc.Scene.Hardpoints.Count) { SetStatus("Select a hardpoint first.", true); return; }
        var removed = _doc.Scene.Hardpoints[_selectedHpIndex];
        _doc.Scene.Hardpoints.RemoveAt(_selectedHpIndex);
        if (_selectedHpIndex >= _doc.Scene.Hardpoints.Count) _selectedHpIndex = _doc.Scene.Hardpoints.Count - 1;
        WorkshopHardpointSync.SyncIntegration(_doc);
        _viewport.SetScene(_doc.Scene);
        RefreshHardpointsList();
        RefreshIssuesText();
        SetStatus($"Removed hardpoint '{removed.Name}'." + HardpointNote());
    }

    private void ApplyHardpointEditor()
    {
        if (_doc == null || _selectedHpIndex < 0 || _selectedHpIndex >= _doc.Scene.Hardpoints.Count) { SetStatus("Select a hardpoint first.", true); return; }
        if (!TryFloat(_hpX.Text, out var x) || !TryFloat(_hpY.Text, out var y) || !TryFloat(_hpZ.Text, out var z))
        {
            SetStatus("Hardpoint position must be numbers (use a dot for decimals).", true);
            return;
        }
        if (!int.TryParse((_hpIndex.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
        {
            SetStatus("Hardpoint index must be zero or greater.", true);
            return;
        }
        var hp = _doc.Scene.Hardpoints[_selectedHpIndex];
        hp.Name = string.IsNullOrWhiteSpace(_hpName.Text) ? "Hardpoint " + (index + 1) : _hpName.Text!.Trim();
        hp.X = x; hp.Y = y; hp.Z = z;
        hp.WeaponKey = (_hpWeapon.Text ?? string.Empty).Trim();
        hp.AircraftKey = (_hpAircraft.Text ?? string.Empty).Trim();
        hp.Index = index;

        var note = string.Empty;
        try
        {
            var targets = WorkshopHardpointSync.SyncIntegration(_doc);
            note = string.Equals(_doc.Entry.Kind, XenKinds.Weapon, StringComparison.Ordinal)
                ? $" integration.hardpoints now has {targets} explicit aircraft/index target(s) from the hardpoint markers."
                : string.Empty;
        }
        catch (Exception ex) { note = " Could not update integration.hardpoints: " + ex.Message; }
        _viewport.SetScene(_doc.Scene);
        RefreshHardpointsList();
        RefreshRightPanel();
        SetStatus($"Updated hardpoint '{hp.Name}'.{note}");
    }

    private string HardpointNote()
    {
        if (_doc == null) return string.Empty;
        if (string.Equals(_doc.Entry.Kind, XenKinds.Weapon, StringComparison.Ordinal))
        {
            try
            {
                var targets = WorkshopHardpointSync.SyncIntegration(_doc);
                return $" integration.hardpoints has {targets} explicit aircraft/index target(s).";
            }
            catch (Exception ex) { return " Could not update integration.hardpoints: " + ex.Message; }
        }
        return " Scene hardpoint markers for " + _doc.Entry.Kind + " entries are editor/visual metadata only; they do not add game hardpoint stations.";
    }

    // ------------------------------------------------------------------ right panel

    private void RefreshRightPanel()
    {
        _refreshingUi = true;
        try
        {
            _rightDynamicPanel.Children.Clear();
            var doc = _doc;
            var module = _module;
            if (doc == null || module == null)
            {
                _rightDynamicPanel.Children.Add(Label("Open a base model or an existing mod entry to edit stats, presets and materials.", 12, MutedBrush));
                return;
            }
            _rightDynamicPanel.Children.Add(Label($"{module.Title}: {module.Summary}", 11.5, MutedBrush));

            // Presets
            _rightDynamicPanel.Children.Add(SectionTitle("PRESETS", 6, 11));
            IReadOnlyList<WorkshopPreset> presets;
            try { presets = module.Presets(doc) ?? Array.Empty<WorkshopPreset>(); }
            catch (Exception ex) { presets = Array.Empty<WorkshopPreset>(); _rightDynamicPanel.Children.Add(Label("Preset list failed: " + ex.Message, 11, WarnBrush)); }
            if (presets.Count == 0)
            {
                _rightDynamicPanel.Children.Add(Label("No presets for this entry.", 11, MutedBrush));
            }
            else
            {
                foreach (var preset in presets)
                {
                    if (preset == null) continue;
                    var button = MakeButton(preset.Name);
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.HorizontalContentAlignment = HorizontalAlignment.Left;
                    button.Margin = new Thickness(0, 1, 0, 1);
                    if (!string.IsNullOrWhiteSpace(preset.Description)) ToolTip.SetTip(button, preset.Description);
                    var presetId = preset.Id;
                    var presetName = preset.Name;
                    var capturedDoc = doc;
                    button.Click += (_, _) =>
                    {
                        if (_refreshingUi || !ReferenceEquals(_doc, capturedDoc)) return;
                        try
                        {
                            module.ApplyPreset(capturedDoc, presetId, out var message);
                            SetStatus(string.IsNullOrWhiteSpace(message) ? $"Applied preset '{presetName}'." : message);
                            RefreshDocumentUi();
                        }
                        catch (Exception ex) { SetStatus("Preset failed: " + ex.Message, true); }
                    };
                    _rightDynamicPanel.Children.Add(button);
                }
            }

            // Placement flags
            _rightDynamicPanel.Children.Add(SectionTitle("PLACEMENT", 6, 11));
            var autoHangars = new CheckBox { Content = "Add new aircraft to every hangar that offers the base (autoHangars)", IsChecked = doc.Entry.Integration.AutoHangars, Foreground = TextBrush, FontSize = 11 };
            autoHangars.Click += (_, _) =>
            {
                doc.Entry.Integration.AutoHangars = autoHangars.IsChecked == true;
                SetStatus($"autoHangars = {(autoHangars.IsChecked == true ? "true" : "false")}.");
                RefreshIssuesText();
            };
            _rightDynamicPanel.Children.Add(autoHangars);
            var autoHardpoints = new CheckBox { Content = "Add new weapons to every hardpoint that offers the base (autoHardpoints)", IsChecked = doc.Entry.Integration.AutoHardpoints, Foreground = TextBrush, FontSize = 11 };
            autoHardpoints.Click += (_, _) =>
            {
                doc.Entry.Integration.AutoHardpoints = autoHardpoints.IsChecked == true;
                SetStatus($"autoHardpoints = {(autoHardpoints.IsChecked == true ? "true" : "false")}.");
                RefreshIssuesText();
            };
            _rightDynamicPanel.Children.Add(autoHardpoints);

            // Stat groups
            _rightDynamicPanel.Children.Add(SectionTitle("STATS", 6, 11));
            IReadOnlyList<WorkshopFieldGroup> groups;
            try { groups = module.StatGroups(doc) ?? Array.Empty<WorkshopFieldGroup>(); }
            catch (Exception ex) { groups = Array.Empty<WorkshopFieldGroup>(); _rightDynamicPanel.Children.Add(Label("Stat groups failed: " + ex.Message, 11, WarnBrush)); }
            if (groups.Count == 0) _rightDynamicPanel.Children.Add(Label("No curated stats for this content type. Use the main editor's value table for every field.", 11, MutedBrush));
            foreach (var group in groups)
            {
                if (group == null) continue;
                _rightDynamicPanel.Children.Add(new TextBlock { Text = (group.Title ?? "Stats").ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = TextBrush, Margin = new Thickness(0, 5, 0, 0) });
                if (!string.IsNullOrWhiteSpace(group.Description)) _rightDynamicPanel.Children.Add(Label(group.Description, 10.5, MutedBrush));
                foreach (var field in group.Fields ?? new List<WorkshopField>())
                {
                    if (field == null || string.IsNullOrWhiteSpace(field.Path)) continue;
                    var capturedDoc = doc;
                    var path = field.Path;
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,152"), Margin = new Thickness(0, 2, 0, 0), ColumnSpacing = 6 };
                    var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
                    labels.Children.Add(Label(string.IsNullOrWhiteSpace(field.Label) ? path : field.Label, 11.5, TextBrush));
                    labels.Children.Add(Label(path, 9.5, MutedBrush, mono: true, wrap: true));
                    row.Children.Add(labels);
                    var box = new TextBox
                    {
                        Text = string.IsNullOrWhiteSpace(field.Value) ? capturedDoc.FieldValue(path) : field.Value,
                        FontSize = 11, FontFamily = MonoFont,
                        Background = capturedDoc.IsModified(path) ? ModifiedBrush : InputBrush,
                        Foreground = TextBrush, BorderBrush = CardBorderBrush, BorderThickness = new Thickness(1),
                        Padding = new Thickness(6, 4), IsReadOnly = field.IsReadOnly,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (!string.IsNullOrWhiteSpace(field.Hint)) ToolTip.SetTip(box, field.Hint);
                    Grid.SetColumn(box, 1);
                    row.Children.Add(box);
                    if (!field.IsReadOnly)
                    {
                        void Commit()
                        {
                            if (_refreshingUi || !ReferenceEquals(_doc, capturedDoc) || box.IsReadOnly) return;
                            if (!capturedDoc.SetField(path, box.Text ?? string.Empty, out var error))
                            {
                                box.BorderBrush = DangerBrush;
                                SetStatus(string.IsNullOrWhiteSpace(error) ? "Invalid value for " + path + "." : error, true);
                                return;
                            }
                            capturedDoc.SyncMapSceneFromFields();
                            if (capturedDoc.ContentType == WorkshopContentType.Map) _viewport.SetScene(capturedDoc.Scene);
                            box.BorderBrush = CardBorderBrush;
                            box.Background = capturedDoc.IsModified(path) ? ModifiedBrush : InputBrush;
                            SetStatus($"{path} = {capturedDoc.FieldValue(path)}");
                            RefreshIssuesText();
                        }
                        box.LostFocus += (_, _) => Commit();
                        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
                    }
                    _rightDynamicPanel.Children.Add(row);
                }
            }

            // Material colours
            GameMeshWorkshopLoader.EnsureMaterialColors(doc.Scene);
            _rightDynamicPanel.Children.Add(SectionTitle("MATERIAL COLOURS", 6, 11));
            _rightDynamicPanel.Children.Add(Label("Hex colours (#RRGGBB or #RRGGBBAA) for material slots. Main colours the mesh; parts use their slot.", 10.5, MutedBrush));
            foreach (var slot in doc.Scene.MaterialColors.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var capturedDoc = doc;
                var capturedSlot = slot;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("92,*,Auto"), Margin = new Thickness(0, 2, 0, 0), ColumnSpacing = 5 };
                var swatch = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = TryBrush(capturedDoc.Scene.MaterialColors[slot]), VerticalAlignment = VerticalAlignment.Center };
                var slotPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                slotPanel.Children.Add(swatch);
                slotPanel.Children.Add(Label(slot, 11, TextBrush, wrap: false));
                row.Children.Add(slotPanel);
                var box = new TextBox { Text = capturedDoc.Scene.MaterialColors[slot], FontSize = 11, FontFamily = MonoFont, Background = InputBrush, Foreground = TextBrush, BorderBrush = CardBorderBrush, BorderThickness = new Thickness(1), Padding = new Thickness(6, 4) };
                Grid.SetColumn(box, 1);
                row.Children.Add(box);
                var apply = MakeButton("Set");
                apply.Padding = new Thickness(8, 4);
                apply.FontSize = 11;
                void CommitColor()
                {
                    if (_refreshingUi || !ReferenceEquals(_doc, capturedDoc)) return;
                    var text = (box.Text ?? string.Empty).Trim();
                    if (!IsHexColor(text))
                    {
                        box.BorderBrush = DangerBrush;
                        SetStatus("Material colour must be #RRGGBB or #RRGGBBAA.", true);
                        return;
                    }
                    box.BorderBrush = CardBorderBrush;
                    capturedDoc.Scene.MaterialColors[capturedSlot] = text;
                    swatch.Background = TryBrush(text);
                    _viewport.SetScene(capturedDoc.Scene);
                    SetStatus($"Material '{capturedSlot}' set to {text}.");
                    RefreshIssuesText();
                }
                box.LostFocus += (_, _) => CommitColor();
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitColor(); e.Handled = true; } };
                apply.Click += (_, _) => CommitColor();
                Grid.SetColumn(apply, 2);
                row.Children.Add(apply);
                _rightDynamicPanel.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            _rightDynamicPanel.Children.Add(Label("Right panel could not refresh completely: " + ex.Message, 11, DangerBrush));
        }
        finally
        {
            _refreshingUi = false;
        }
        RefreshIssuesText();
    }

    private void RefreshIssuesText()
    {
        var lines = new List<string>();
        var doc = _doc;
        if (doc == null)
        {
            _issuesText.Text = "No entry open.";
            _issuesText.Foreground = MutedBrush;
            return;
        }
        try
        {
            if (_module != null)
                foreach (var issue in _module.Validate(doc) ?? Array.Empty<WorkshopIssue>())
                    if (issue != null) lines.Add(issue.ToString());
        }
        catch (Exception ex) { lines.Add("WARNING [module] Checks failed: " + ex.Message); }

        try
        {
            var result = doc.Draft.Validate(doc.Catalog?.GameVersion);
            foreach (var error in result.Errors) lines.Add("ERROR [package] " + error.Code + " " + error.Path + ": " + error.Message);
            foreach (var warning in result.Warnings) lines.Add("WARNING [package] " + warning.Code + " " + warning.Path + ": " + warning.Message);
        }
        catch (Exception ex) { lines.Add("ERROR [package] Validation failed: " + ex.Message); }

        if (lines.Count == 0)
        {
            _issuesText.Text = "No problems found.";
            _issuesText.Foreground = OkayBrush;
        }
        else
        {
            _issuesText.Text = string.Join("\n", lines.Take(40)) + (lines.Count > 40 ? $"\n... and {lines.Count - 40} more." : string.Empty);
            _issuesText.Foreground = lines.Any(l => l.StartsWith("ERROR", StringComparison.Ordinal)) ? DangerBrush : WarnBrush;
        }
    }

    // ------------------------------------------------------------------ helpers

    private void SetStatus(string message, bool error = false)
    {
        _statusText.Text = message;
        _statusText.Foreground = error ? DangerBrush : MutedBrush;
    }

    private static string FirstLine(string text) =>
        text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;

    private static string F(float value) => value.ToString("0.####", Inv);

    private static bool TryFloat(string? text, out float value)
    {
        if (float.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, Inv, out value) && !float.IsNaN(value) && !float.IsInfinity(value)) return true;
        value = 0f;
        return false;
    }

    private static bool IsHexColor(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var raw = text.Trim();
        if (raw.Length != 7 && raw.Length != 9) return false;
        if (raw[0] != '#') return false;
        for (var i = 1; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (!Uri.IsHexDigit(ch)) return false;
        }
        return true;
    }

    private static IBrush TryBrush(string? hex)
    {
        if (IsHexColor(hex ?? string.Empty) && Color.TryParse(hex!.Trim(), out var color)) return new SolidColorBrush(color);
        return new SolidColorBrush(Color.Parse("#6FA8C9"));
    }

    private static string SafeFileName(string name)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var ch in name) builder.Append(Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch);
        return builder.Length == 0 ? "mod" : builder.ToString();
    }

    // ------------------------------------------------------------------ list rows

    private sealed class BaseRow
    {
        public BaseRow(GameCatalogEntry entry, WorkshopContentType type) { Entry = entry; Type = type; }
        public GameCatalogEntry Entry { get; }
        public WorkshopContentType Type { get; }
        public string Title => Entry.Name;
        public string Subtitle => $"{WorkshopModuleRegistry.TypeLabel(Type)} | {Entry.Key} | {Entry.DisplaySubtitle}";
    }

    private sealed class DraftRow
    {
        public DraftRow(XenDraftEntry entry) { Entry = entry; }
        public XenDraftEntry Entry { get; }
        public string Title => (Entry.IsNew ? "[NEW] " : "[CHANGE] ") + Entry.Name;
        public string Subtitle => $"{Entry.Kind} | {Entry.Key} | based on {Entry.BasedOn}";
    }

    private sealed class PartRow
    {
        public PartRow(int index, WorkshopPart part) { Index = index; Part = part; }
        public int Index { get; }
        public WorkshopPart Part { get; }
        public string Title => (Part.Visible ? "[x] " : "[ ] ") + (string.IsNullOrWhiteSpace(Part.Label) ? Part.Id : Part.Label) + " (" + Part.PartType + ")";
        public string Subtitle => $"{Part.MaterialSlot} | pos {F(Part.X)}, {F(Part.Y)}, {F(Part.Z)}";
    }

    private sealed class HardpointRow
    {
        public HardpointRow(int index, WorkshopHardpoint hp) { Index = index; Hardpoint = hp; }
        public int Index { get; }
        public WorkshopHardpoint Hardpoint { get; }
        public string Title => (string.IsNullOrWhiteSpace(Hardpoint.Name) ? "Hardpoint " + (Index + 1) : Hardpoint.Name) + (string.IsNullOrWhiteSpace(Hardpoint.WeaponKey) ? string.Empty : " -> " + Hardpoint.WeaponKey);
        public string Subtitle => $"pos {F(Hardpoint.X)}, {F(Hardpoint.Y)}, {F(Hardpoint.Z)} | index {Hardpoint.Index}" + (string.IsNullOrWhiteSpace(Hardpoint.AircraftKey) ? string.Empty : " | " + Hardpoint.AircraftKey);
    }
}

internal static class WorkshopControlExtensions
{
    public static T WithMargin<T>(this T control, double left, double top, double right, double bottom) where T : Control
    {
        control.Margin = new Thickness(left, top, right, bottom);
        return control;
    }

    public static string VertexCountLabelForStatus(this EditableMesh mesh) =>
        $"{mesh.Vertices.Count:N0} vertices, {mesh.TriangleCount:N0} triangles";
}
