using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory.Components;
using GameOffsets.Native;
using Hexa.NET.ImGui;
using SharpDX;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace I16xaNeRadar;

/// <summary>
/// The in-game point window: one place to add a point, bind it to something the game generates
/// in every layout (object, tile, room) or keep plain coordinates, pick where it applies, and edit it later.
/// </summary>
public partial class I16xaNeRadar
{
    private const float HoverRadius = 14f;

    private enum PointScope { Instance, Zone, AllZones, Mask }

    /// <summary>A binding option. Positions are shown on the map; Found is how many matches the zone has.</summary>
    private sealed record Binding(BindKind Kind, string Key, Vector2[] Positions, float Distance, int Found, bool Current = false);

    private sealed class PointEditor
    {
        public CustomPoint Point;
        public Vector2 Grid;
        public Vector2 WindowPos;
        public bool PlaceWindow = true;
        public string Name = "";
        public bool NameEdited;
        public Color Color;
        public List<Binding> Bindings = [];
        public int Selected;
        public int Hovered = -1;
        public int Count = 1;
        public PointScope Scope;
        public bool ScopeEdited;
        public string Mask = "";
        public string Search = "";
        public bool Picking;
        public bool FocusName = true;

        public Binding Binding => Bindings[Math.Clamp(Selected, 0, Bindings.Count - 1)];
    }

    private static readonly string[] IgnoredEntityPrefixes =
    [
        "Metadata/Monsters", "Metadata/Characters", "Metadata/Projectiles", "Metadata/Effects",
        "Metadata/Pet", "Metadata/Items", "Metadata/NPC/League", "Metadata/MiscellaneousObjects/Lights",
    ];

    /// <summary>Markers drawn this frame: where on the screen, and whose point.</summary>
    private readonly List<(Vector2 Pos, string PointId)> _markerScreen = [];
    private MapProjection _lastProjection;
    private PointEditor _editor;

    #region Binding candidates

    private static string ShortName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 ? path[(slash + 1)..] : path;
        return name.EndsWith(".tdt") ? name[..^4] : name;
    }

    private IEnumerable<(string Path, Vector2 Pos)> ZoneEntities() =>
        GameController.Entities
            .Select(e => (e.Path, Pos: e.GetComponent<Positioned>()?.GridPosNum))
            .Where(x => x.Pos != null && !string.IsNullOrEmpty(x.Path) && !IgnoredEntityPrefixes.Any(p => x.Path.StartsWith(p)))
            .Select(x => (x.Path, x.Pos.Value));

    private static float MinDistance(IEnumerable<Vector2> positions, Vector2 grid) =>
        MathF.Sqrt(positions.Select(p => Vector2.DistanceSquared(p, grid)).DefaultIfEmpty(float.PositiveInfinity).Min());

    private static Vector2 ToVector(Vector2i v) => new(v.X, v.Y);

    /// <summary>
    /// Things near the spot that exist in every layout of the zone, or - with a search text -
    /// anything in the zone whose name contains it (a text with * or ? is used as a mask).
    /// </summary>
    private List<Binding> FindBindings(Vector2 grid, string search, Binding current)
    {
        var result = new List<Binding>();
        if (current != null) result.Add(current);
        var radius = Settings.CustomPoints.SearchRadius.Value;
        search = search?.Trim() ?? "";

        var entities = ZoneEntities().GroupBy(x => x.Path).Select(g => (Key: g.Key, Positions: g.Select(x => x.Pos).ToArray()));
        var tiles = _tiles.Select(x => (x.Key, x.Value));
        var rooms = _rooms.Select(x => (x.Key, x.Value));

        if (search.Length > 0)
        {
            if (IsMask(search))
            {
                // the mask itself is the binding
                var regex = Mask(search);
                AddMask(BindKind.Entity, entities.Where(x => regex.IsMatch(x.Key)).SelectMany(x => x.Positions));
                AddMask(BindKind.Tile, tiles.Where(x => regex.IsMatch(x.Key)).SelectMany(x => x.Value.Select(ToVector)));
                AddMask(BindKind.Room, rooms.Where(x => regex.IsMatch(x.Key)).SelectMany(x => Centres(x.Value)));
            }
            else
            {
                bool Has(string s) => s.Contains(search, StringComparison.OrdinalIgnoreCase);
                result.AddRange(entities.Where(x => Has(x.Key)).Select(x => Make(BindKind.Entity, x.Key, x.Positions))
                    .Concat(tiles.Where(x => Has(x.Key)).Select(x => Make(BindKind.Tile, x.Key, x.Value.Select(ToVector).ToArray())))
                    .Concat(rooms.Where(x => Has(x.Key)).Select(x => Make(BindKind.Room, x.Key, Centres(x.Value))))
                    .OrderBy(b => b.Distance)
                    .Take(15));
            }
        }
        else
        {
            // objects (chests, shrines, NPCs, transitions...) by metadata path
            result.AddRange(entities.Select(x => Make(BindKind.Entity, x.Key, x.Positions))
                .Where(b => b.Distance <= radius)
                .OrderBy(b => b.Distance)
                .Take(6));

            // terrain tiles; unique ones first, they are the most reliable anchors
            result.AddRange(tiles.Select(x => (x.Key, x.Value, Distance: MinDistance(x.Value.Select(ToVector), grid)))
                .Where(t => t.Distance <= radius * 1.4f)
                .OrderBy(t => t.Value.Length == 1 ? 0 : 1)
                .ThenBy(b => b.Distance)
                .Take(8)
                .Select(t => new Binding(BindKind.Tile, t.Key, t.Value.Select(ToVector).ToArray(), t.Distance, t.Value.Length)));

            foreach (var (name, bounds) in rooms.Where(x => x.Value.Any(r => grid.X >= r.MinX && grid.X <= r.MaxX && grid.Y >= r.MinY && grid.Y <= r.MaxY)))
                result.Add(new Binding(BindKind.Room, name, Centres(bounds), 0, bounds.Length));
        }

        if (current is not { Kind: BindKind.Coordinates } || current.Positions[0] != grid)
            result.Add(new Binding(BindKind.Coordinates, null, [grid], 0, 1));

        // the current binding is already first
        return result.Where((b, i) => i == 0 || current == null || b.Kind == BindKind.Coordinates || b.Kind != current.Kind ||
                                      !string.Equals(b.Key, current.Key, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Binding Make(BindKind kind, string key, Vector2[] positions) =>
            new(kind, key, positions, MinDistance(positions, grid), positions.Length);

        static Vector2[] Centres(Room[] bounds) => bounds.Select(r => ToVector(r.Centre)).ToArray();

        void AddMask(BindKind kind, IEnumerable<Vector2> positions)
        {
            var list = positions.Distinct().ToArray();
            if (list.Length > 0) result.Add(Make(kind, search, list));
        }
    }

    /// <summary>The nearest unique object or tile, if it is close; otherwise plain coordinates.</summary>
    private static int DefaultBinding(List<Binding> bindings)
    {
        var unique = -1;
        for (var i = 0; i < bindings.Count; i++)
        {
            var b = bindings[i];
            if (b.Current || b.Kind is not (BindKind.Entity or BindKind.Tile) || b.Found != 1 || b.Distance > 15) continue;
            if (unique < 0 || b.Distance < bindings[unique].Distance) unique = i;
        }
        if (unique >= 0) return unique;
        var coordinates = bindings.FindIndex(b => !b.Current && b.Kind == BindKind.Coordinates);
        return coordinates >= 0 ? coordinates : 0;
    }

    private static string KindName(BindKind kind) => kind switch
    {
        BindKind.Entity => T("Объект", "Object"),
        BindKind.Tile => T("Тайл", "Tile"),
        BindKind.Room => T("Комната", "Room"),
        _ => T("Координаты", "Coordinates"),
    };

    private static string BindingLabel(Binding b)
    {
        if (b.Kind == BindKind.Coordinates)
            return b.Current ? T("Текущее место (координаты)", "Current spot (coordinates)") : T("Без привязки - координаты этого места", "No binding - coordinates of this spot");
        var label = $"{KindName(b.Kind)}: {ShortName(b.Key)}";
        if (b.Current) label = $"{T("Текущая", "Current")} - {label}";
        if (b.Found == 1) label += "  [1]";
        else if (b.Found > 1) label += $"  x{b.Found}";
        return label;
    }

    private static string BindingDetails(Binding b) => b.Kind switch
    {
        BindKind.Coordinates => T("Точка стоит по координатам: в другой раскладке зоны она окажется не там.\nПодходит для городов, убежища или одного захода.",
            "Placed by coordinates: in another layout it ends up elsewhere.\nGood for towns, hideout or one instance."),
        BindKind.Room => T($"Найдено комнат: {b.Found}. Точка встанет в центр комнаты.", $"Rooms found: {b.Found}. The point goes to the room centre."),
        _ when b.Current => T($"Найдено в зоне: {b.Found}.", $"Found in zone: {b.Found}."),
        _ => T($"{b.Distance:0} кл. от места, в зоне: {b.Found}.", $"{b.Distance:0} cells from the spot, in zone: {b.Found}."),
    } + (b.Found == 1 && b.Kind is BindKind.Entity or BindKind.Tile ? T("\n[1] - единственный в зоне, самая надёжная привязка.", "\n[1] - the only one in the zone, the most reliable anchor.") : "");

    private static string DescribeBinding(CustomPoint p) => p.IsBound
        ? $"{KindName(p.Bind)}: {ShortName(p.Key)}{(p.Count > 1 ? $" x{p.Count}" : "")}"
        : $"{KindName(BindKind.Coordinates)} {p.X:0}, {p.Y:0}";

    #endregion

    #region Opening the window

    /// <summary>Render thread: the hotkey adds a point under the cursor, opens the hovered one, or moves the spot being picked.</summary>
    private void HandleCustomPointHotkey(bool largeMapVisible)
    {
        var s = Settings.CustomPoints;
        if (!s.Enable || !s.Hotkey.PressedOnce()) return;
        if (GameController.Game.IngameState.Data.LocalPlayer == null || _areaDimensions == null) return;

        var mouse = ImGui.GetMousePos();
        var grid = largeMapVisible && _lastProjection != null && _rect.Contains(mouse.X, mouse.Y)
            ? _lastProjection.FromScreen(mouse)
            : GetPlayerGrid();
        var dims = _areaDimensions.Value;
        var inside = grid.X >= 0 && grid.Y >= 0 && grid.X < dims.X && grid.Y < dims.Y;

        if (_editor is { Picking: true } picking)
        {
            if (inside) MoveEditorSpot(picking, grid);
            return;
        }

        var hovered = _markerScreen
            .Where(x => Vector2.Distance(x.Pos, mouse) <= HoverRadius)
            .OrderBy(x => Vector2.Distance(x.Pos, mouse))
            .Select(x => FindPoint(x.PointId))
            .FirstOrDefault(x => x != null);
        if (hovered != null)
        {
            OpenEditor(hovered, mouse);
            return;
        }

        if (!inside) return;
        // the window of a point not saved yet stays open: the hotkey just moves its spot
        if (_editor is { Point: null } draft) MoveEditorSpot(draft, grid);
        else OpenNewPoint(grid, mouse);
    }

    private void OpenNewPoint(Vector2 grid, Vector2 windowPos)
    {
        var ed = new PointEditor
        {
            Grid = grid,
            WindowPos = windowPos + new Vector2(16, 16),
            Color = Settings.CustomPoints.DefaultColor.Value,
            Bindings = FindBindings(grid, "", null),
        };
        SelectBinding(ed, DefaultBinding(ed.Bindings));
        _editor = ed;
        if (!Settings.CustomPoints.OpenEditorOnAdd) ApplyEditor(ed);
    }

    private void OpenEditor(CustomPoint point, Vector2? windowPos = null)
    {
        var located = _pointLocations.GetValueOrDefault(point.Id)?.Locations;
        var found = point.IsBound ? BindingCells(point.Bind, point.Key).Count : 1;
        var positions = located ?? (point.IsBound ? [] : [new Vector2(point.X, point.Y)]);
        var current = new Binding(point.IsBound ? point.Bind : BindKind.Coordinates, point.IsBound ? point.Key : null,
            positions, 0, found, Current: true);
        // points moved from targets.json have no stored spot; look around the player then
        var grid = positions.Length > 0 ? positions[0]
            : point.X != 0 || point.Y != 0 ? new Vector2(point.X, point.Y)
            : GetPlayerGrid();

        var ed = new PointEditor
        {
            Point = point,
            Grid = grid,
            WindowPos = (windowPos ?? ImGui.GetMousePos()) + new Vector2(16, 16),
            Name = point.Name,
            NameEdited = true,
            Color = point.Color,
            Count = Math.Max(1, point.Count),
            FocusName = false,
            Mask = point.Area,
            Scope = point.Instance != null ? PointScope.Instance
                : point.Area == "*" ? PointScope.AllZones
                : string.Equals(point.Area, CurrentAreaId, StringComparison.OrdinalIgnoreCase) ? PointScope.Zone
                : PointScope.Mask,
        };
        ed.Bindings = FindBindings(grid, "", current);
        _editor = ed;
    }

    private void MoveEditorSpot(PointEditor ed, Vector2 grid)
    {
        ed.Picking = false;
        ed.Grid = grid;
        ed.Search = "";
        var current = ed.Bindings.FirstOrDefault(b => b.Current);
        ed.Bindings = FindBindings(grid, "", current);
        SelectBinding(ed, DefaultBinding(ed.Bindings));
    }

    private void SelectBinding(PointEditor ed, int index)
    {
        ed.Selected = Math.Clamp(index, 0, ed.Bindings.Count - 1);
        var b = ed.Binding;
        ed.Count = b.Current ? Math.Max(1, ed.Point?.Count ?? 1) : 1;
        if (!ed.NameEdited) ed.Name = b.Kind == BindKind.Coordinates ? NewPointName(CurrentAreaId) : ShortName(b.Key);
        if (ed.Point == null && !ed.ScopeEdited)
            ed.Scope = b.Kind == BindKind.Coordinates && Settings.CustomPoints.InstanceOnlyByDefault ? PointScope.Instance : PointScope.Zone;
        if (b.Kind == BindKind.Coordinates && ed.Scope == PointScope.AllZones)
        {
            ed.Scope = PointScope.Zone;
            ed.ScopeEdited = true;
        }
    }

    #endregion

    #region Saving

    private CustomPoint FindDuplicate(PointEditor ed)
    {
        var b = ed.Binding;
        if (b.Kind == BindKind.Coordinates || b.Current) return null;
        return CustomPointsInArea().FirstOrDefault(p => p != ed.Point && p.Bind == b.Kind &&
                                                        string.Equals(p.Key, b.Key, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyEditor(PointEditor ed)
    {
        var b = ed.Binding;
        var isNew = ed.Point == null;
        var point = ed.Point ?? new CustomPoint();
        var oldLocation = (point.Bind, point.Key, point.Count, point.X, point.Y, point.Area, point.Instance);

        point.Name = string.IsNullOrWhiteSpace(ed.Name)
            ? b.Kind == BindKind.Coordinates ? NewPointName(CurrentAreaId) : ShortName(b.Key)
            : ed.Name.Trim();
        point.Color = ed.Color;
        point.Bind = b.Kind;
        point.Key = b.Kind == BindKind.Coordinates ? null : b.Key;
        point.Count = b.Current ? ed.Count : Math.Clamp(ed.Count, 1, Math.Max(1, b.Found));
        if (!b.Current)
        {
            var spot = b.Kind == BindKind.Coordinates ? b.Positions[0] : ed.Grid;
            point.X = spot.X;
            point.Y = spot.Y;
        }

        if (isNew || ed.ScopeEdited)
        {
            switch (ed.Scope)
            {
                case PointScope.Instance:
                    point.Area = CurrentAreaId;
                    if (point.Instance != CurrentAreaHash) point.CreatedUtc = DateTime.UtcNow;
                    point.Instance = CurrentAreaHash;
                    break;
                case PointScope.AllZones when b.Kind != BindKind.Coordinates:
                    point.Area = "*";
                    point.Instance = null;
                    break;
                case PointScope.Mask when !string.IsNullOrWhiteSpace(ed.Mask):
                    point.Area = ed.Mask.Trim();
                    point.Instance = null;
                    break;
                default:
                    point.Area = CurrentAreaId;
                    point.Instance = null;
                    break;
            }
        }

        _editor = null;
        if (isNew)
        {
            AddPoint(point);
            return;
        }

        if (oldLocation != (point.Bind, point.Key, point.Count, point.X, point.Y, point.Area, point.Instance))
            RefreshPoint(point);
        SaveCustomPoints();
    }

    #endregion

    #region Window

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

    /// <summary>
    /// Enter in the focused window with no field being typed into. The field state is taken before the
    /// widgets run, so the Enter that ends typing in the search box does not also save.
    /// </summary>
    private static bool EnterPressed(bool fieldWasActive) =>
        !fieldWasActive && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) &&
        (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

    /// <summary>Render thread: the point window.</summary>
    private void DrawPointEditor()
    {
        var ed = _editor;
        if (ed == null) return;
        if (ed.Point != null && FindPoint(ed.Point.Id) == null)
        {
            _editor = null;
            return;
        }

        var hotkey = Settings.CustomPoints.Hotkey.Value.ToString();
        if (ed.PlaceWindow)
        {
            ImGui.SetNextWindowPos(ed.WindowPos, ImGuiCond.Always);
            ed.PlaceWindow = false;
        }

        var open = true;
        var save = false;
        var fieldWasActive = ImGui.IsAnyItemActive();
        var title = ed.Point == null ? T("Новая точка", "New point") : T("Точка", "Point");
        if (ImGui.Begin($"{title}###I16xaNeRadarPoint", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            // name and colour
            if (ed.FocusName)
            {
                ImGui.SetKeyboardFocusHere();
                ed.FocusName = false;
            }

            var before = ed.Name;
            ImGui.SetNextItemWidth(280);
            if (ImGui.InputText(T("Название", "Name"), ref ed.Name, 64, ImGuiInputTextFlags.EnterReturnsTrue)) save = true;
            if (ed.Name != before) ed.NameEdited = true;
            ColorRow("editor", ref ed.Color);

            DrawBindingChoice(ed, hotkey);
            DrawScopeChoice(ed);

            var duplicate = FindDuplicate(ed);
            if (duplicate != null)
            {
                ImGui.TextColored(new Vector4(1f, 0.65f, 0.4f, 1f),
                    T($"Эта привязка уже есть у точки '{duplicate.Name}'.", $"Point \"{duplicate.Name}\" already uses this binding."));
                ImGui.SameLine();
                if (ImGui.SmallButton(T("Открыть её", "Open it"))) OpenEditor(duplicate, ed.WindowPos - new Vector2(16, 16));
            }

            // actions
            ImGui.Separator();
            if (ImGui.Button(ed.Point == null ? T("Добавить", "Add") : T("Сохранить", "Save")) || EnterPressed(fieldWasActive)) save = true;
            ImGui.SameLine();
            if (ImGui.Button(T("Отмена", "Cancel"))) open = false;
            if (ed.Point is { } point)
            {
                ImGui.SameLine();
                if (ImGui.Button(point.Enabled ? T("Выключить", "Disable") : T("Включить", "Enable")))
                    SetPointEnabled(point, !point.Enabled);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Выключенная точка не показывается, но остаётся в списке", "A disabled point is hidden but stays in the list"));
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.45f, 0.15f, 0.12f, 1f));
                if (ImGui.Button(T("Удалить", "Delete")))
                {
                    DeletePoint(point);
                    open = false;
                }

                ImGui.PopStyleColor();
                if (!point.Enabled) ImGui.TextDisabled(T("Точка выключена.", "The point is disabled."));
            }

            ImGui.TextDisabled(T($"{hotkey} над маркером - открыть точку, Enter - сохранить", $"{hotkey} over a marker opens it, Enter saves"));
        }

        ImGui.End();
        if (_editor != ed) return; // switched to another point or deleted
        if (save) ApplyEditor(ed);
        else if (!open) _editor = null;
    }

    private void DrawBindingChoice(PointEditor ed, string hotkey)
    {
        ImGui.SeparatorText(T("Привязка", "Binding"));
        if (ed.Picking)
        {
            ImGui.TextColored(new Vector4(1f, 0.85f, 0.45f, 1f),
                T($"Наведите курсор на нужное место большой карты и нажмите {hotkey}", $"Hover the spot on the large map and press {hotkey}"));
            if (ImGui.SmallButton(T("Отменить выбор места", "Cancel picking"))) ed.Picking = false;
        }
        else
        {
            if (ImGui.SmallButton(T("Выбрать другое место", "Pick another spot"))) ed.Picking = true;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(T("Ищет объекты и тайлы вокруг нового места.\nБез открытой карты - место персонажа.", "Looks for objects and tiles around a new spot.\nWith the map closed: the player's spot."));
            ImGui.SameLine();
            if (ImGui.SmallButton(T("У персонажа", "At player"))) MoveEditorSpot(ed, GetPlayerGrid());
        }

        ImGui.SetNextItemWidth(280);
        var search = ed.Search;
        if (ImGui.InputTextWithHint("##search", T("Поиск по зоне: часть имени или маска с *", "Search zone: part of a name or a mask with *"), ref search, 128))
        {
            ed.Search = search;
            var current = ed.Bindings.FirstOrDefault(b => b.Current);
            var selected = ed.Binding;
            ed.Bindings = FindBindings(ed.Grid, search, current);
            var keep = ed.Bindings.FindIndex(b => b.Kind == selected.Kind && b.Key == selected.Key && b.Current == selected.Current);
            if (keep >= 0) ed.Selected = keep;
            else SelectBinding(ed, current != null ? 0 : DefaultBinding(ed.Bindings));
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(T("Пусто - то, что рядом с местом. Текст - всё в зоне, где он есть в имени.\nМаска, например *waypoint*, привязывает точку ко всем совпадениям.",
                "Empty: things near the spot. Text: everything in the zone with it in the name.\nA mask such as *waypoint* binds to every match."));

        var rows = Math.Min(ed.Bindings.Count, 10);
        ed.Hovered = -1;
        if (ImGui.BeginChild("##bindings", new Vector2(420, rows * ImGui.GetFrameHeightWithSpacing() + 8), ImGuiChildFlags.Borders))
        {
            for (var i = 0; i < ed.Bindings.Count; i++)
            {
                var b = ed.Bindings[i];
                var selected = ed.Selected;
                if (ImGui.RadioButton($"{BindingLabel(b)}##b{i}", ref selected, i)) SelectBinding(ed, selected);
                if (ImGui.IsItemHovered())
                {
                    ed.Hovered = i;
                    ImGui.SetTooltip(b.Key ?? $"{b.Positions[0].X:0}, {b.Positions[0].Y:0}");
                }
            }
        }

        ImGui.EndChild();

        var binding = ed.Binding;
        ImGui.TextDisabled(BindingDetails(binding));
        if (binding.Kind != BindKind.Coordinates && binding.Found > 1)
        {
            ImGui.SetNextItemWidth(160);
            ImGui.SliderInt(T("Сколько отмечать", "How many to mark"), ref ed.Count, 1, Math.Min(binding.Found, 20));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(T("Таких мест в зоне несколько: 1 - одна метка в их центре, больше - отдельные метки", "There are several such places: 1 = one mark at their centre, more = separate marks"));
        }
    }

    private void DrawScopeChoice(PointEditor ed)
    {
        ImGui.SeparatorText(T("Где показывать", "Show in"));
        var coordinates = ed.Binding.Kind == BindKind.Coordinates;
        var scope = (int)ed.Scope;
        var changed = ImGui.RadioButton(T("Только этот заход", "This instance only"), ref scope, (int)PointScope.Instance);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Точка пропадёт в новой копии зоны (удаляется через 7 дней)", "Gone in a new copy of the zone (removed after 7 days)"));
        changed |= ImGui.RadioButton($"{T("Эта зона, любой заход", "This zone, any instance")} ({CurrentAreaId})", ref scope, (int)PointScope.Zone);

        ImGui.BeginDisabled(coordinates);
        changed |= ImGui.RadioButton(T("Все зоны", "All zones"), ref scope, (int)PointScope.AllZones);
        ImGui.EndDisabled();
        if (coordinates && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(T("Нужна привязка: координаты в разных зонах не совпадают", "Needs a binding: coordinates differ between zones"));

        changed |= ImGui.RadioButton(T("Зоны по маске", "Zones by mask"), ref scope, (int)PointScope.Mask);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Например Map* - все карты, 1_1_* - первый акт", "E.g. Map* = every map, 1_1_* = act one"));
        if (scope == (int)PointScope.Mask)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputText("##mask", ref ed.Mask, 128)) ed.ScopeEdited = true;
            if (!string.IsNullOrWhiteSpace(ed.Mask) && !MatchesBinding(ed.Mask.Trim(), CurrentAreaId))
                ImGui.TextColored(new Vector4(1f, 0.65f, 0.4f, 1f), T("Маска не подходит к текущей зоне - здесь точки не будет", "The mask does not match this zone - the point will not show here"));
        }

        if (!changed) return;
        ed.Scope = (PointScope)scope;
        ed.ScopeEdited = true;
        if (ed.Scope == PointScope.Mask && string.IsNullOrWhiteSpace(ed.Mask)) ed.Mask = CurrentAreaId;
    }

    /// <summary>Inside the map clip: where the chosen (and the hovered) binding puts the point.</summary>
    private void DrawEditorPreview(MapProjection p)
    {
        var ed = _editor;
        if (ed == null || ed.Bindings.Count == 0) return;
        var color = ed.Color;
        var pulse = Anim.Wave(1.2f);

        var spot = p.ToScreen(ed.Grid);
        var cross = ed.Picking ? new Color(255, 220, 120, 255) : color.WithAlpha(0.6f);
        Graphics.DrawLine(spot - new Vector2(6, 0), spot + new Vector2(6, 0), 1.5f, cross);
        Graphics.DrawLine(spot - new Vector2(0, 6), spot + new Vector2(0, 6), 1.5f, cross);

        if (ed.Hovered >= 0 && ed.Hovered < ed.Bindings.Count && ed.Hovered != ed.Selected)
        {
            foreach (var position in ed.Bindings[ed.Hovered].Positions)
                Graphics.DrawCircle(p.ToScreen(position), 7, new Color(255, 255, 255, 170), 1.5f, 24);
        }

        foreach (var position in ed.Binding.Positions)
        {
            var pos = p.ToScreen(position);
            Graphics.DrawCircle(pos, 9 + pulse * 5, color.WithAlpha(0.9f - 0.5f * pulse), 2f, 32);
            Graphics.DrawConvexPolyFilled(Diamond(pos, 4f), color);
        }
    }

    #endregion
}
