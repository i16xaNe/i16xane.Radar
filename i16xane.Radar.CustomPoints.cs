using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore;
using GameOffsets.Native;
using ImGuiNET;
using Newtonsoft.Json;
using SharpDX;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace I16xaNeRadar;

public class CustomPoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Area { get; set; } = "";

    /// <summary>Area hash of the one instance this point belongs to; null = every instance of the area.</summary>
    public uint? Instance { get; set; }

    public float X { get; set; }
    public float Y { get; set; }
    public uint Rgba { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Color Color
    {
        get => Color.FromRgba(Rgba);
        set => Rgba = (uint)value.ToRgba();
    }
}

/// <summary>
/// User-placed points: a hotkey drops a point under the cursor on the large map (or at the player),
/// a small in-game window edits it, and the plugin menu lists the points of the current zone.
/// Points are regular targets, so they get a marker, a path and a legend entry.
/// </summary>
public partial class I16xaNeRadar
{
    private const string CustomPrefix = "custom:";
    private const float HoverRadius = 14f;

    private readonly object _customLock = new();
    private List<CustomPoint> _customPoints = [];
    private readonly Dictionary<string, Vector2> _customLocations = new();
    private readonly Dictionary<string, Vector2> _markerScreen = new();
    private bool _customDirty;
    private float _customSavedAt;

    private CustomPoint _editing;
    private bool _editingIsNew;
    private Vector2 _editorPos;
    private bool _editorFocusName;
    private MapProjection _lastProjection;

    private string CustomPointsFile => Path.Combine(ConfigDirectory ?? DirectoryFullName, "custom_points.json");

    private void LoadCustomPoints()
    {
        try
        {
            if (!File.Exists(CustomPointsFile)) return;
            var points = JsonConvert.DeserializeObject<List<CustomPoint>>(File.ReadAllText(CustomPointsFile)) ?? [];
            // instance-only points are useless once that instance is gone; keep the file small
            points.RemoveAll(p => p.Instance != null && DateTime.UtcNow - p.CreatedUtc > TimeSpan.FromDays(7));
            lock (_customLock) _customPoints = points;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to load custom points: {ex.Message}");
        }
    }

    private void SaveCustomPoints()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CustomPointsFile)!);
            string json;
            lock (_customLock) json = JsonConvert.SerializeObject(_customPoints, Formatting.Indented);
            File.WriteAllText(CustomPointsFile, json);
            SaveOverrides();
            _customDirty = false;
            _customSavedAt = Anim.Now;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to save custom points: {ex.Message}");
        }
    }

    private void SaveCustomPointsSoon() => _customDirty = true;

    private string CurrentAreaId => GameController.Area.CurrentArea?.Area?.Id ?? "";
    private uint CurrentAreaHash => GameController.IngameState.Data.CurrentAreaHash;

    private List<CustomPoint> CustomPointsInArea()
    {
        var area = CurrentAreaId;
        var hash = CurrentAreaHash;
        lock (_customLock)
            return _customPoints.Where(p => p.Area == area && (p.Instance == null || p.Instance == hash)).ToList();
    }

    /// <summary>Called from ScanArea after the regular targets are clustered.</summary>
    private void RegisterCustomPointsInArea()
    {
        _customLocations.Clear();
        if (!Settings.CustomPoints.Enable) return;
        foreach (var point in CustomPointsInArea()) RegisterCustomPoint(point, false);
    }

    private void RegisterCustomPoint(CustomPoint point, bool startRoute)
    {
        if (_areaDimensions is not { } dims) return;
        var cell = new Vector2i(Math.Clamp((int)point.X, 0, dims.X - 1), Math.Clamp((int)point.Y, 0, dims.Y - 1));
        if (!IsGridWalkable(cell) && GetAllNeighborTiles(cell).Take(20000).Where(IsGridWalkable).Select(x => (Vector2i?)x).FirstOrDefault() is { } walkable)
            cell = walkable;

        var location = new Vector2(cell.X, cell.Y);
        var key = CustomPrefix + point.Id;
        var targetLocations = new TargetLocations
        {
            Locations = [location],
            Target = new TargetDescription { Name = key, DisplayName = point.Name },
        };
        _clusteredTargetLocations[key] = targetLocations;
        _locationColors[location] = () => point.Color;
        _customLocations[point.Id] = location;
        _markerSeenAt.TryRemove(location, out _);
        _vanishing.Remove(location);
        if (startRoute) AddRoute(location, targetLocations, null);
    }

    private CustomPoint AddCustomPoint(Vector2 grid)
    {
        var s = Settings.CustomPoints;
        var point = new CustomPoint
        {
            Area = CurrentAreaId,
            Instance = s.InstanceOnlyByDefault ? CurrentAreaHash : null,
            X = grid.X,
            Y = grid.Y,
            Color = s.DefaultColor.Value,
        };
        lock (_customLock)
        {
            point.Name = $"{T("Точка", "Point")} {_customPoints.Count(p => p.Area == point.Area) + 1}";
            _customPoints.Add(point);
        }

        RegisterCustomPoint(point, true);
        SaveCustomPoints();
        return point;
    }

    private void DeleteCustomPoint(CustomPoint point)
    {
        lock (_customLock) _customPoints.Remove(point);
        _clusteredTargetLocations.TryRemove(CustomPrefix + point.Id, out _);
        if (_customLocations.Remove(point.Id, out var location))
        {
            RemoveRoute(location);
            _hadRoute.Remove(location);
        }

        if (_editing == point) _editing = null;
        SaveCustomPoints();
    }

    private void RenameCustomPoint(CustomPoint point, string name)
    {
        point.Name = name;
        if (_clusteredTargetLocations.TryGetValue(CustomPrefix + point.Id, out var targetLocations))
            targetLocations.Target.DisplayName = name;
        if (_customLocations.TryGetValue(point.Id, out var location) && _routes.TryGetValue(location, out var route))
            route.Name = name;
        SaveCustomPointsSoon();
    }

    private void OpenEditor(CustomPoint point, bool isNew)
    {
        _editingTargetKey = null;
        _editing = point;
        _editingIsNew = isNew;
        _editorPos = ImGui.GetMousePos() + new Vector2(16, 16);
        _editorFocusName = isNew;
    }

    /// <summary>Render thread: hotkey adds a point under the cursor or opens the one being hovered.</summary>
    private void HandleCustomPointHotkey(bool largeMapVisible)
    {
        var s = Settings.CustomPoints;
        if (!s.Enable || !s.Hotkey.PressedOnce()) return;
        if (GameController.Game.IngameState.Data.LocalPlayer == null || _areaDimensions == null) return;

        var mouse = ImGui.GetMousePos();
        var hovered = _markerScreen
            .Where(x => Vector2.Distance(x.Value, mouse) <= HoverRadius)
            .OrderBy(x => Vector2.Distance(x.Value, mouse))
            .Select(x => x.Key)
            .FirstOrDefault();
        if (hovered != null)
        {
            if (IsCustom(hovered))
            {
                CustomPoint point;
                lock (_customLock) point = _customPoints.FirstOrDefault(p => CustomPrefix + p.Id == hovered);
                if (point != null) OpenEditor(point, false);
            }
            else
            {
                // standard target: rename / recolour / hide
                _editing = null;
                _editingTargetKey = hovered;
                _editorPos = mouse + new Vector2(16, 16);
            }

            return;
        }

        var grid = largeMapVisible && _lastProjection != null && _rect.Contains(mouse.X, mouse.Y)
            ? _lastProjection.FromScreen(mouse)
            : GetPlayerGrid();
        var dims = _areaDimensions.Value;
        if (grid.X < 0 || grid.Y < 0 || grid.X >= dims.X || grid.Y >= dims.Y) return;

        OpenDraft(grid, mouse);
    }

    private static Vector4 ToVec4(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
    private static Color FromVec4(Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    /// <summary>Colour picker followed by the PoE palette as one-click swatches.</summary>
    private static bool ColorRow(string id, ref Color color)
    {
        var changed = false;
        var v = ToVec4(color);
        if (ImGui.ColorEdit4($"##color{id}", ref v, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
        {
            color = FromVec4(v);
            changed = true;
        }

        for (var i = 0; i < Palette.Length; i++)
        {
            ImGui.SameLine(0, 4);
            if (ImGui.ColorButton($"##swatch{id}{i}", ToVec4(Palette[i]), ImGuiColorEditFlags.NoTooltip, new Vector2(16, 16)))
            {
                color = Palette[i];
                changed = true;
            }
        }

        return changed;
    }

    private void DrawColorChoice(string id, CustomPoint point)
    {
        var color = point.Color;
        if (!ColorRow(id, ref color)) return;
        point.Color = color;
        SaveCustomPointsSoon();
    }
    private void DrawInstanceToggle(string id, CustomPoint point)
    {
        var instanceOnly = point.Instance != null;
        if (ImGui.Checkbox($"{T("Только этот заход", "This instance only")}##{id}", ref instanceOnly))
        {
            point.Instance = instanceOnly ? CurrentAreaHash : null;
            SaveCustomPointsSoon();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(T("Включено: точка пропадёт в новой копии зоны.\nВыключено: точка будет в этой зоне всегда (города, убежище).", "On: the point is gone in a new copy of the zone.\nOff: it stays in this zone (towns, hideout)."));
    }

    /// <summary>Render thread: in-game editor window for the point being edited.</summary>
    private void DrawCustomPointEditor()
    {
        if (_customDirty && Anim.Now - _customSavedAt > 1.5f) SaveCustomPoints();
        DrawTargetEditor();
        var point = _editing;
        if (point == null) return;

        ImGui.SetNextWindowPos(_editorPos, ImGuiCond.Appearing);
        var open = true;
        if (ImGui.Begin(T("Своя точка", "Custom point") + "###I16xaNeRadarEditor", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.TextDisabled(_editingIsNew ? T("Новая точка добавлена", "New point added") : T("Редактирование точки", "Edit point"));

            var name = point.Name;
            if (_editorFocusName)
            {
                ImGui.SetKeyboardFocusHere();
                _editorFocusName = false;
            }

            ImGui.SetNextItemWidth(220);
            if (ImGui.InputText(T("Название", "Name"), ref name, 64)) RenameCustomPoint(point, name);

            ImGui.TextUnformatted(T("Цвет", "Colour"));
            DrawColorChoice("editor", point);
            DrawInstanceToggle("editor", point);

            ImGui.Separator();
            if (ImGui.Button(T("Готово", "Done")) || ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter))
                open = false;
            ImGui.SameLine();
            if (ImGui.Button(T("Удалить точку", "Delete point")))
            {
                DeleteCustomPoint(point);
                open = false;
            }

            ImGui.TextDisabled($"{Settings.CustomPoints.Hotkey.Value} {T("над точкой — снова открыть это окно", "over the point reopens this window")}");
        }

        ImGui.End();
        if (!open)
        {
            _editing = null;
            SaveCustomPoints();
        }
    }
}
