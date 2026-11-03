using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore;
using ExileCore.PoEMemory.Components;
using ImGuiNET;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// New points that are written to targets.json in the original Radar format and bound to something
/// the game generates in every layout (a tile, an object or a room), so they are found again in a new instance.
/// Only entries marked "UserAdded" are ever rewritten; everything else in the file is kept as is.
/// </summary>
public partial class I16xaNeRadar
{
    private enum BindingKind { Entity, Tile, Room, Coordinates }

    private sealed record Binding(BindingKind Kind, string Key, Vector2[] Positions, float Distance);

    private sealed class PointDraft
    {
        public Vector2 Grid;
        public Vector2 WindowPos;
        public string Name;
        public Color Color;
        public List<Binding> Bindings;
        public int Selected;
        public bool AllZones;
        public int ExpectedCount = 1;
        public bool FocusName = true;
    }

    private static readonly string[] IgnoredEntityPrefixes =
    [
        "Metadata/Monsters", "Metadata/Characters", "Metadata/Projectiles", "Metadata/Effects",
        "Metadata/Pet", "Metadata/Items", "Metadata/NPC/League", "Metadata/MiscellaneousObjects/Lights",
    ];

    private readonly object _targetsFileLock = new();
    private PointDraft _draft;
    private bool _targetsDirty;
    private float _targetsDirtyAt;

    private string TargetsFile => Path.Combine(DirectoryFullName, "targets.json");

    #region targets.json

    private static JObject ToJson(TargetDescription t)
    {
        var o = new JObject { ["Name"] = t.Name, ["ExpectedCount"] = t.ExpectedCount, ["DisplayName"] = t.DisplayName };
        if (t.TargetType == TargetType.Entity) o["TargetType"] = "Entity";
        if (t.Rooms is { Length: > 0 }) o["Rooms"] = new JArray(t.Rooms.Cast<object>().ToArray());
        if (t.Color != null) o["Color"] = t.Color;
        o["UserAdded"] = true;
        return o;
    }

    /// <summary>Rewrites the user entries of targets.json, leaving every other entry and its order untouched.</summary>
    private void SaveUserTargets()
    {
        _targetsDirty = false;
        try
        {
            lock (_targetsFileLock)
            {
                var file = TargetsFile;
                var backup = file + ".bak";
                if (!File.Exists(backup)) File.Copy(file, backup);

                var root = JObject.Parse(File.ReadAllText(file));
                foreach (var property in root.Properties().ToList())
                {
                    if (property.Value is not JArray array) continue;
                    var userEntries = array.Where(x => x is JObject o && o.Value<bool?>("UserAdded") == true).ToList();
                    if (userEntries.Count == 0) continue;
                    foreach (var entry in userEntries) entry.Remove();
                    if (!array.HasValues) property.Remove();
                }

                foreach (var target in UserTargets())
                {
                    if (root[target.AreaKey] is not JArray array) root[target.AreaKey] = array = new JArray();
                    array.Add(ToJson(target));
                }

                var temp = file + ".tmp";
                File.WriteAllText(temp, root.ToString(Formatting.Indented));
                File.Move(temp, file, true);
            }
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to write targets.json: {ex.Message}");
        }
    }

    private void MarkTargetsDirty()
    {
        _targetsDirty = true;
        _targetsDirtyAt = Anim.Now;
    }

    private List<TargetDescription> UserTargets() =>
        _targetDescriptions.SelectMany(x => x.Value).Where(x => x.UserAdded).ToList();

    private bool AppliesToCurrentArea(TargetDescription target) =>
        target.AreaKey.ToLikeRegex().IsMatch(CurrentAreaId);

    /// <summary>Makes a freshly added entry live in the current zone without a full rescan.</summary>
    private void ApplyNewTarget(TargetDescription target)
    {
        if (!AppliesToCurrentArea(target)) return;
        _targetDescriptionsInArea = new Dictionary<string, TargetDescription>(_targetDescriptionsInArea) { [target.EqualityId] = target };

        if (target.TargetType == TargetType.Entity)
        {
            _currentZoneTargetEntityPaths = [.._currentZoneTargetEntityPaths, (target.Name.ToLikeRegex(), target)];
            foreach (var entity in GameController.Entities.ToList())
                EntityAdded(entity);
            return;
        }

        if (ClusterTarget(target) is not { } locations) return;
        _clusteredTargetLocations[target.EqualityId] = locations;
        foreach (var location in locations.Locations) AddRoute(location, locations, null);
    }

    private void RemoveUserTarget(TargetDescription target)
    {
        _targetDescriptions.AddOrUpdate(target.AreaKey, _ => [], (_, list) => list.Where(x => !ReferenceEquals(x, target)).ToList());
        var inArea = new Dictionary<string, TargetDescription>(_targetDescriptionsInArea);
        if (inArea.TryGetValue(target.EqualityId, out var current) && ReferenceEquals(current, target))
        {
            inArea.Remove(target.EqualityId);
            _targetDescriptionsInArea = inArea;
            _currentZoneTargetEntityPaths = _currentZoneTargetEntityPaths.Where(x => !ReferenceEquals(x.Target, target)).ToList();
            if (_clusteredTargetLocations.TryRemove(target.EqualityId, out var locations))
                foreach (var location in locations.Locations)
                {
                    RemoveRoute(location);
                    _hadRoute.Remove(location);
                }
        }

        if (_editingTargetKey == target.EqualityId) _editingTargetKey = null;
        SaveUserTargets();
    }

    #endregion

    #region Binding candidates

    private static string ShortName(string path)
    {
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        return name.EndsWith(".tdt") ? name[..^4] : name;
    }

    /// <summary>Things near the clicked spot that exist in every layout of the zone.</summary>
    private List<Binding> FindBindings(Vector2 grid)
    {
        var result = new List<Binding>();

        // objects (chests, shrines, NPCs, transitions...) by metadata path
        var entities = GameController.Entities
            .Select(e => (e.Path, Pos: e.GetComponent<Positioned>()?.GridPosNum))
            .Where(x => x.Pos != null && !string.IsNullOrEmpty(x.Path) && !IgnoredEntityPrefixes.Any(p => x.Path.StartsWith(p)))
            .GroupBy(x => x.Path)
            .Select(g => new Binding(BindingKind.Entity, g.Key, g.Select(x => x.Pos.Value).ToArray(),
                g.Min(x => Vector2.Distance(x.Pos.Value, grid))))
            .Where(b => b.Distance <= 30)
            .OrderBy(b => b.Distance)
            .Take(5);
        result.AddRange(entities);

        // terrain tiles; unique ones first, they are the most reliable anchors
        var tiles = _allTargetLocations
            .Where(x => !x.Key.StartsWith("Metadata/") || x.Key.EndsWith(".tdt"))
            .Select(x => new Binding(BindingKind.Tile, x.Key, x.Value.Select(p => new Vector2(p.X, p.Y)).ToArray(),
                x.Value.Min(p => Vector2.Distance(new Vector2(p.X, p.Y), grid))))
            .Where(b => b.Distance <= 40)
            .OrderBy(b => b.Positions.Length == 1 ? 0 : 1)
            .ThenBy(b => b.Distance)
            .Take(6);
        result.AddRange(tiles);

        foreach (var (name, rooms) in _rooms)
        {
            if (!rooms.Any(r => grid.X >= r.MinX && grid.X <= r.MaxX && grid.Y >= r.MinY && grid.Y <= r.MaxY)) continue;
            result.Add(new Binding(BindingKind.Room, name,
                rooms.Select(r => new Vector2((r.MinX + r.MaxX) / 2f, (r.MinY + r.MaxY) / 2f)).ToArray(), 0));
        }

        result.Add(new Binding(BindingKind.Coordinates, null, [grid], 0));
        return result;
    }

    private static int DefaultBinding(List<Binding> bindings)
    {
        var unique = bindings.FindIndex(b => b.Kind is BindingKind.Entity or BindingKind.Tile && b.Positions.Length == 1 && b.Distance <= 15);
        return unique >= 0 ? unique : bindings.Count - 1;
    }

    private static string BindingLabel(Binding b) => b.Kind switch
    {
        BindingKind.Entity => $"{T("Объект", "Object")}: {ShortName(b.Key)}",
        BindingKind.Tile => $"{T("Тайл", "Tile")}: {ShortName(b.Key)}",
        BindingKind.Room => $"{T("Комната", "Room")}: {ShortName(b.Key)}",
        _ => T("Без привязки — только координаты", "No binding — coordinates only"),
    };

    private static string BindingDetails(Binding b) => b.Kind switch
    {
        BindingKind.Coordinates => T("Точка сохранится только для этого захода: в новой раскладке координаты будут другими.", "Kept for this instance only: coordinates differ in a new layout."),
        BindingKind.Room => T($"{b.Positions.Length} шт. в зоне. Точка встанет в центр комнаты.", $"{b.Positions.Length} in zone. The point goes to the room centre."),
        _ => T($"{b.Distance:0} кл. от курсора, {b.Positions.Length} шт. в зоне.", $"{b.Distance:0} cells from cursor, {b.Positions.Length} in zone."),
    };

    #endregion

    #region New point window

    private void OpenDraft(Vector2 grid, Vector2 mouse)
    {
        var bindings = FindBindings(grid);
        var selected = DefaultBinding(bindings);
        _draft = new PointDraft
        {
            Grid = grid,
            WindowPos = mouse + new Vector2(16, 16),
            Name = bindings[selected].Kind == BindingKind.Coordinates ? T("Новая точка", "New point") : ShortName(bindings[selected].Key),
            Color = Settings.CustomPoints.DefaultColor.Value,
            Bindings = bindings,
            Selected = selected,
        };
        _editing = null;
        _editingTargetKey = null;
        if (!Settings.CustomPoints.OpenEditorOnAdd) SaveDraft(_draft);
    }

    private string DraftConflict(PointDraft draft, Binding binding)
    {
        if (binding.Kind == BindingKind.Coordinates) return null;
        // same identity rule as TargetDescription.EqualityId
        var id = binding.Kind == BindingKind.Room ? $"{binding.Key}#{binding.Key}" : $"{binding.Key}#";
        return _targetDescriptionsInArea.TryGetValue(id, out var existing)
            ? T($"Уже отмечено как «{existing.DisplayName ?? existing.Name}». Измените ту точку через {Settings.CustomPoints.Hotkey.Value}.", $"Already marked as \"{existing.DisplayName ?? existing.Name}\". Edit that point with {Settings.CustomPoints.Hotkey.Value}.")
            : null;
    }

    private void SaveDraft(PointDraft draft)
    {
        _draft = null;
        var binding = draft.Bindings[draft.Selected];
        if (binding.Kind == BindingKind.Coordinates)
        {
            var point = AddCustomPoint(draft.Grid);
            point.Color = draft.Color;
            RenameCustomPoint(point, draft.Name);
            point.Instance = CurrentAreaHash;
            SaveCustomPoints();
            return;
        }

        if (DraftConflict(draft, binding) != null) return;
        var target = new TargetDescription
        {
            Name = binding.Key,
            DisplayName = string.IsNullOrWhiteSpace(draft.Name) ? ShortName(binding.Key) : draft.Name,
            Color = ToAbgrHex(draft.Color),
            TargetType = binding.Kind == BindingKind.Entity ? TargetType.Entity : TargetType.Tile,
            Rooms = binding.Kind == BindingKind.Room ? [binding.Key] : null,
            ExpectedCount = binding.Positions.Length > 1 ? Math.Clamp(draft.ExpectedCount, 1, binding.Positions.Length) : 1,
            UserAdded = true,
            AreaKey = draft.AllZones ? "*" : CurrentAreaId,
        };
        _targetDescriptions.AddOrUpdate(target.AreaKey, _ => [target], (_, list) => [..list, target]);
        ApplyNewTarget(target);
        SaveUserTargets();
    }

    /// <summary>Render thread: the "new point" window and the delayed save of edited entries.</summary>
    private void DrawNewPointWindow()
    {
        if (_targetsDirty && Anim.Now - _targetsDirtyAt > 1.5f) SaveUserTargets();
        var draft = _draft;
        if (draft == null) return;

        ImGui.SetNextWindowPos(draft.WindowPos, ImGuiCond.Appearing);
        var open = true;
        if (ImGui.Begin(T("Новая точка", "New point") + "###I16xaNeRadarNew", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            if (draft.FocusName)
            {
                ImGui.SetKeyboardFocusHere();
                draft.FocusName = false;
            }

            ImGui.SetNextItemWidth(260);
            ImGui.InputText(T("Название", "Name"), ref draft.Name, 64);
            ImGui.TextUnformatted(T("Цвет", "Colour"));
            ColorRow("draft", ref draft.Color);

            ImGui.SeparatorText(T("К чему привязать", "Bind to"));
            ImGui.TextDisabled(T("Привязка к объекту, тайлу или комнате сохраняет точку в targets.json —\nона найдётся и в другой раскладке зоны.", "Binding to an object, tile or room saves the point to targets.json —\nit is found again in any layout of the zone."));
            for (var i = 0; i < draft.Bindings.Count; i++)
            {
                var b = draft.Bindings[i];
                if (ImGui.RadioButton($"{BindingLabel(b)}##b{i}", ref draft.Selected, i)) draft.ExpectedCount = 1;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(b.Key ?? T("Координаты на карте", "Map coordinates"));
            }

            var selected = draft.Bindings[draft.Selected];
            ImGui.TextDisabled(BindingDetails(selected));
            if (selected.Kind != BindingKind.Coordinates && selected.Positions.Length > 1)
            {
                ImGui.SetNextItemWidth(160);
                ImGui.SliderInt(T("Сколько отмечать", "How many to mark"), ref draft.ExpectedCount, 1, Math.Min(selected.Positions.Length, 20));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Таких мест в зоне несколько: 1 — одна метка в их центре, больше — отдельные метки", "There are several such places: 1 = one mark at their centre, more = separate marks"));
            }

            if (selected.Kind != BindingKind.Coordinates)
            {
                ImGui.SeparatorText(T("Где действует", "Applies to"));
                var allZones = draft.AllZones ? 1 : 0;
                if (ImGui.RadioButton($"{T("Только в этой зоне", "This zone only")} ({CurrentAreaId})", ref allZones, 0)) draft.AllZones = false;
                if (ImGui.RadioButton(T("Во всех зонах", "All zones"), ref allZones, 1)) draft.AllZones = true;
            }

            var conflict = DraftConflict(draft, selected);
            if (conflict != null) ImGui.TextColored(new System.Numerics.Vector4(1f, 0.6f, 0.4f, 1f), conflict);

            ImGui.Separator();
            ImGui.BeginDisabled(conflict != null);
            var save = ImGui.Button(selected.Kind == BindingKind.Coordinates ? T("Сохранить", "Save") : T("Сохранить в targets.json", "Save to targets.json")) ||
                       conflict == null && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button(T("Отмена", "Cancel"))) open = false;
            if (save) SaveDraft(draft);
        }

        ImGui.End();
        if (!open) _draft = null;
    }

    /// <summary>Inside the map clip: shows where the chosen binding will put the point.</summary>
    private void DrawDraftPreview(MapProjection p)
    {
        var draft = _draft;
        if (draft == null) return;
        var color = draft.Color;
        var pulse = Anim.Wave(1.2f);

        var click = p.ToScreen(draft.Grid);
        Graphics.DrawLine(click - new Vector2(6, 0), click + new Vector2(6, 0), 1.5f, color.WithAlpha(0.6f));
        Graphics.DrawLine(click - new Vector2(0, 6), click + new Vector2(0, 6), 1.5f, color.WithAlpha(0.6f));

        foreach (var position in draft.Bindings[draft.Selected].Positions)
        {
            var pos = p.ToScreen(position);
            Graphics.DrawCircle(pos, 9 + pulse * 5, color.WithAlpha(0.9f - 0.5f * pulse), 2f, 32);
            Graphics.DrawConvexPolyFilled(Diamond(pos, 4f), color);
        }
    }

    #endregion
}
