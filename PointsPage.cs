using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore;
using Hexa.NET.ImGui;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>The Points page of the menu: placing settings on top, then the points of this zone and of every zone.</summary>
public partial class I16xaNeRadar
{
    private string _pointFilter = "";
    private string _confirmDeleteId;

    private void DrawPointsPage()
    {
        var c = Settings.CustomPoints;
        var hotkey = c.Hotkey.Value.ToString();
        PageHeader(T("Точки", "Points"), T("Ваши точки: как ставить, к чему привязывать и где они показываются.",
            "Your points: how to place them, what to bind them to and where they show."));

        Menu.ToggleRow(T("Клавиша точек", "Points hotkey"),
            T("Выключено: точки видны, но клавиша не работает.", "Off: points are shown but the key does nothing."), c.Enable);
        Menu.Row(T("Клавиша", "Key"),
            T("Под курсором на большой карте - новая точка; над маркером - открыть точку.", "Under the cursor on the large map: a new point; over a marker: open the point."),
            new Vector2(150, Menu.ControlHeight), () =>
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(16, 9));
                if (c.Hotkey.DrawPickerButton("##i16xaNeRadarHotkey")) Input.RegisterKey(c.Hotkey.Value);
                ImGui.PopStyleVar();
            }, c.Enable);
        Menu.SwatchRow(T("Цвет новых точек", "New point colour"), null, "##newPointColor", c.DefaultColor);
        var scope = Menu.ChoiceRow(T("Точки без привязки", "Unbound points"),
            T("Что выбрано по умолчанию для точек по координатам. Вся зона - для городов и убежища.",
                "The default for points placed by coordinates. The whole zone suits towns and the hideout."),
            "##coordScope", [T("Только этот заход", "This instance only"), T("Вся зона", "The whole zone")], c.InstanceOnlyByDefault ? 0 : 1);
        if (scope >= 0) c.InstanceOnlyByDefault.Value = scope == 0;
        Menu.ToggleRow(T("Окно при добавлении", "Window when adding"),
            T("Выключено: точка сохраняется сразу, с привязкой к ближайшему уникальному объекту или тайлу (если такого нет - по координатам).",
                "Off: the point is saved at once, bound to the nearest unique object or tile (or by coordinates if there is none)."), c.OpenEditorOnAdd);

        if (_showAll)
        {
            Menu.SliderRow(T("Радиус поиска привязок", "Binding search radius"),
                T("На сколько клеток вокруг места искать объекты и тайлы.", "How many cells around the spot to look for objects and tiles."), c.SearchRadius);
            var t = Settings.Scan;
            Menu.ToggleRow(T("Искать и по путям тайлов", "Match tile paths too"),
                T("Привязка к .tdt-путям тайлов, не только к их именам. Действует после пересканирования.", "Bind to tile .tdt paths, not only to tile names. Applies after a rescan."),
                t.MatchTilePaths);
            Menu.ToggleRow(T("Убирать снимаемые преграды", "Ignore removable blockades"),
                T("Строить пути сквозь двери и рычаги. Действует после пересканирования.", "Route through doors and levers. Applies after a rescan."), t.ClearTriggerableBlockades);
            var inGame = GameController.Game.IsInGameState;
            if (Menu.SegmentedRow(T("Зона", "Zone"), null, "##rescan", [T("Пересканировать", "Rescan")], -1, inGame) == 0) RescanArea();
            DrawDefaultSetReset();
        }

        MoreLink(inline: true);

        PageNote(T(
            $"{hotkey} на большой карте - новая точка под курсором, без карты - у персонажа. Привязка к объекту, тайлу или комнате ([1] - единственные в зоне) находит точку в любой раскладке; " +
            $"координаты - только в этой. Поиск в окне ищет по всей зоне, маска с * привязывает ко всем совпадениям. {hotkey} над маркером - переименовать, перекрасить, перепривязать или удалить.",
            $"{hotkey} on the large map places a point under the cursor, with the map closed at the player. A binding to an object, tile or room ([1] = the only one in the zone) finds the point in any layout; " +
            $"coordinates only in this one. The search in the window looks through the whole zone, a mask with * binds to every match. {hotkey} over a marker renames, recolours, rebinds or deletes it."));

        if (!GameController.Game.IsInGameState || _areaDimensions == null)
        {
            Menu.Heading(T("Точки этой зоны", "Points in this zone"));
            ImGui.TextDisabled(T("Зайдите в игру, чтобы управлять точками зоны.", "Enter the game to manage zone points."));
        }
        else
        {
            DrawZonePoints();
        }

        DrawAllPoints();
    }

    /// <summary>A heading of a list on the points page.</summary>
    private static void Section(string title) => Menu.Heading(title);

    /// <summary>A tooltip for the item just drawn.</summary>
    private static void Tip(string tip)
    {
        if (tip != null && ImGui.IsItemHovered()) Menu.Tip(tip);
    }

    private bool _confirmReset;

    /// <summary>The shipped set follows the language: Russian names or the original English ones.</summary>
    private void DrawDefaultSetReset()
    {
        Section(T("Стандартный набор точек", "Default point set"));
        ImGui.TextWrapped(T(
            "У каждого языка свой список точек: при смене языка список переключается. Русский начинается с набора с русскими названиями, English - с исходного английского. " +
            "Кнопка ниже возвращает список этого языка к стандартному набору.",
            "Each language has its own point list, swapped when the language changes. Русский starts from the set with Russian names, English from the original English set. " +
            "The button below resets this language's list to its default set."));

        if (!_confirmReset)
        {
            if (ImGui.Button(T("Заменить все точки русским набором", "Replace all points with the English set"))) _confirmReset = true;
            return;
        }

        ImGui.TextColored(new System.Numerics.Vector4(1f, 0.65f, 0.4f, 1f),
            T($"Все точки этого языка будут заменены. Старый список сохранится в {System.IO.Path.GetFileName(CustomPointsFile)}.before-reset.",
                $"All points of this language will be replaced. The old list is kept in {System.IO.Path.GetFileName(CustomPointsFile)}.before-reset."));
        ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.55f, 0.15f, 0.12f, 1f));
        if (ImGui.Button(T("Да, заменить", "Yes, replace")))
        {
            _confirmReset = false;
            ResetToDefaultPoints();
        }

        ImGui.PopStyleColor();
        ImGui.SameLine();
        if (ImGui.Button(T("Отмена", "Cancel"))) _confirmReset = false;
    }

    private void DrawZonePoints()
    {
        var points = CustomPointsInArea();
        Section($"{T("Точки этой зоны", "Points in this zone")} ({points.Count}) - {CurrentAreaId}");
        if (ImGui.Button(T("+ Новая точка у персонажа", "+ New point at player"))) OpenNewPoint(GetPlayerGrid(), ImGui.GetMousePos());
        if (points.Count == 0) ImGui.TextDisabled(T("В этой зоне точек пока нет.", "No points in this zone yet."));
        foreach (var point in points.OrderBy(p => !p.Enabled).ThenBy(p => p.Name))
            PointRow(point, "zone", true);
    }

    private void DrawAllPoints()
    {
        List<CustomPoint> all;
        lock (_customLock) all = _customPoints.ToList();
        Section($"{T("Все точки", "All points")} ({all.Count})");

        ImGui.SetNextItemWidth(ItemWidth);
        ImGui.InputTextWithHint("##pointFilter", T("Фильтр: название, зона или привязка", "Filter: name, zone or binding"), ref _pointFilter, 64);
        var filter = _pointFilter.Trim();
        bool Match(CustomPoint p) => filter.Length == 0 ||
                                     p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                     p.Area.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                     (p.Key?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);

        var groups = all.Where(Match).GroupBy(p => p.Area).OrderBy(g => g.Key == "*" ? 0 : IsMask(g.Key) ? 1 : 2).ThenBy(g => g.Key).ToList();
        if (groups.Count == 0) ImGui.TextDisabled(filter.Length > 0 ? T("Ничего не найдено.", "Nothing found.") : T("Точек пока нет.", "No points yet."));
        foreach (var group in groups)
        {
            var area = group.Key.Length == 0 ? "?" : group.Key;
            var title = area == "*" ? T("Все зоны (*)", "All zones (*)") : area;
            if (filter.Length > 0) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            if (!ImGui.TreeNode($"{title}  ({group.Count()})###area{area}")) continue;
            foreach (var point in group.OrderBy(p => p.Name)) PointRow(point, "all", false);
            ImGui.TreePop();
        }

        var hash = GameController.Game.IsInGameState ? CurrentAreaHash : 0;
        var stale = all.Count(p => p.Instance != null && p.Instance != hash);
        if (stale == 0) return;
        ImGui.Spacing();
        if (ImGui.SmallButton(T($"Удалить точки прошлых заходов ({stale})", $"Delete points of past instances ({stale})")))
        {
            lock (_customLock) _customPoints.RemoveAll(p => p.Instance != null && p.Instance != hash);
            SaveCustomPoints();
        }

        Tip(T("Точки 'только этот заход' из других копий зон", "\"This instance only\" points from other zone copies"));
    }

    /// <summary>One point in a menu list: on/off, colour, name; expands into an inline editor.</summary>
    private void PointRow(CustomPoint point, string list, bool inZone)
    {
        ImGui.PushID(list + point.Id);
        var enabled = point.Enabled;
        if (ImGui.Checkbox("##on", ref enabled)) SetPointEnabled(point, enabled);
        Tip(T("Показывать точку", "Show the point"));
        ImGui.SameLine();
        ImGui.ColorButton("##dot", ToVec4(point.Color), ImGuiColorEditFlags.NoTooltip, new Vector2(12, 12));
        ImGui.SameLine();
        if (!point.Enabled) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        var open = ImGui.TreeNode($"{point.Name}###node");
        if (!point.Enabled) ImGui.PopStyleColor();
        ImGui.SameLine();
        ImGui.TextDisabled(DescribeBinding(point) + (point.Instance != null ? T(", этот заход", ", this instance") : ""));

        if (open)
        {
            var name = point.Name;
            ImGui.SetNextItemWidth(ItemWidth);
            if (ImGui.InputText(T("Название", "Name"), ref name, 64))
            {
                point.Name = name;
                SaveCustomPointsSoon();
            }

            var color = point.Color;
            if (ColorRow(list + point.Id, ref color))
            {
                point.Color = color;
                SaveCustomPointsSoon();
            }

            var area = point.Area;
            ImGui.SetNextItemWidth(ItemWidth);
            if (ImGui.InputText(T("Зона или маска", "Zone or mask"), ref area, 128, ImGuiInputTextFlags.EnterReturnsTrue) && !string.IsNullOrWhiteSpace(area))
            {
                point.Area = area.Trim();
                RefreshPoint(point);
                SaveCustomPoints();
            }

            Tip(T("Id зоны, * - все зоны, Map* - все карты. Enter - применить", "Zone id, * = every zone, Map* = every map. Enter applies"));

            if (point.IsBound)
            {
                var key = point.Key;
                ImGui.SetNextItemWidth(ItemWidth);
                if (ImGui.InputText($"{KindName(point.Bind)}##key", ref key, 256, ImGuiInputTextFlags.EnterReturnsTrue) && !string.IsNullOrWhiteSpace(key))
                {
                    point.Key = key.Trim();
                    RefreshPoint(point);
                    SaveCustomPoints();
                }

                Tip(T("Имя или путь, к которому привязана точка; * и ? - маска. Enter - применить", "Name or path the point is bound to; * and ? make a mask. Enter applies"));
                var count = point.Count;
                ImGui.SetNextItemWidth(ItemWidth);
                if (ImGui.SliderInt(T("Сколько отмечать", "How many to mark"), ref count, 1, 20)) point.Count = count;
                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    // re-cluster once the slider is released, not on every step
                    RefreshPoint(point);
                    SaveCustomPoints();
                }
            }

            if (point.Instance != null)
            {
                ImGui.TextDisabled(T("Только для одного захода.", "One instance only."));
                ImGui.SameLine();
                if (ImGui.SmallButton(T("Показывать в каждом заходе", "Show in every instance")))
                {
                    point.Instance = null;
                    RefreshPoint(point);
                    SaveCustomPoints();
                }
            }

            if (inZone)
            {
                if (ImGui.Button(T("Открыть в окне точки", "Open in the point window"))) OpenEditor(point);
                Tip(T("Там можно перепривязать точку к другому объекту, тайлу или месту", "Rebind the point to another object, tile or spot there"));
                ImGui.SameLine();
            }

            if (_confirmDeleteId == point.Id)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.55f, 0.15f, 0.12f, 1f));
                if (ImGui.Button(T("Точно удалить", "Really delete")))
                {
                    _confirmDeleteId = null;
                    DeletePoint(point);
                }

                ImGui.PopStyleColor();
                ImGui.SameLine();
                if (ImGui.Button(T("Нет", "No"))) _confirmDeleteId = null;
            }
            else if (ImGui.Button(T("Удалить", "Delete")))
            {
                _confirmDeleteId = point.Id;
            }

            ImGui.TreePop();
        }

        ImGui.PopID();
    }

}
