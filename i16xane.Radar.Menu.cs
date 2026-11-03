using System;
using System.Linq;
using ExileCore;
using ExileCore.Shared.Nodes;
using ImGuiNET;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// The plugin menu: tabs with grouped settings, tooltips on everything that is not obvious,
/// and the editable lists of zone targets and custom points.
/// </summary>
public partial class I16xaNeRadar
{
    private const float ItemWidth = 240f;

    private static string T(string ru, string en) => Loc.T(ru, en);

    public override void DrawSettings()
    {
        Loc.En = Settings.Language == 1;
        var language = Settings.Language;
        ImGui.SetNextItemWidth(140);
        if (ImGui.Combo("Language / Язык", ref language, ["Русский", "English"], 2)) Settings.Language = language;
        Loc.En = Settings.Language == 1;

        if (!ImGui.BeginTabBar("##I16xaNeRadarTabs")) return;
        Tab(T("Карта", "Map") + "###map", DrawMapTab);
        Tab(T("Пути", "Paths") + "###paths", DrawPathsTab);
        Tab(T("Подписи и легенда", "Labels & legend") + "###labels", DrawLabelsTab);
        Tab(T("Анимации", "Animations") + "###anim", DrawAnimationTab);
        Tab(T("Цели", "Targets") + "###targets", DrawTargetsTab);
        Tab(T("Свои точки", "Custom points") + "###points", DrawCustomPointsTab);
        Tab(T("Прочее", "Other") + "###misc", DrawMiscTab);
        ImGui.EndTabBar();
    }

    private static void Tab(string name, Action body)
    {
        if (!ImGui.BeginTabItem(name)) return;
        ImGui.Spacing();
        body();
        ImGui.EndTabItem();
    }

    #region Widgets

    private static void Section(string title)
    {
        ImGui.Spacing();
        ImGui.SeparatorText(title);
    }

    private static void Tip(string tip)
    {
        if (tip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
    }

    private static bool Check(string label, ToggleNode node, string tip = null)
    {
        var value = node.Value;
        var changed = ImGui.Checkbox(label, ref value);
        if (changed) node.Value = value;
        Tip(tip);
        return changed;
    }

    private static bool Slider(string label, RangeNode<float> node, string tip = null, string format = "%.2f")
    {
        var value = node.Value;
        ImGui.SetNextItemWidth(ItemWidth);
        var changed = ImGui.SliderFloat(label, ref value, node.Min, node.Max, format);
        if (changed) node.Value = value;
        Tip(tip);
        return changed;
    }

    private static bool Slider(string label, RangeNode<int> node, string tip = null)
    {
        var value = node.Value;
        ImGui.SetNextItemWidth(ItemWidth);
        var changed = ImGui.SliderInt(label, ref value, node.Min, node.Max);
        if (changed) node.Value = value;
        Tip(tip);
        return changed;
    }

    private static bool ColorPick(string label, ColorNode node, string tip = null)
    {
        var value = ToVec4(node.Value);
        var changed = ImGui.ColorEdit4(label, ref value, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar);
        if (changed) node.Value = FromVec4(value);
        Tip(tip);
        return changed;
    }

    private static bool Combo(string label, Func<int> get, Action<int> set, string[] names, string tip = null)
    {
        var index = Math.Clamp(get(), 0, names.Length - 1);
        ImGui.SetNextItemWidth(ItemWidth);
        var changed = ImGui.Combo(label, ref index, names, names.Length);
        if (changed) set(index);
        Tip(tip);
        return changed;
    }

    #endregion

    #region Tabs

    private void DrawMapTab()
    {
        var o = Settings.Outline;
        Section(T("Контур карты", "Map outline"));
        Check(T("Показывать контур", "Show outline"), o.Enable);
        ImGui.BeginDisabled(!o.Enable);
        if (Combo(T("Тип контура", "Outline style"), () => o.Type, v => o.Type = v, Styles.OutlineNames)) QueueOutlineTexture();
        ColorPick(T("Цвет линии", "Line colour"), o.EdgeColor);
        ColorPick(T("Цвет свечения", "Glow colour"), o.GlowColor, T("Ореол вокруг стен (в стилях «Свечение» и «Силуэт»)", "Halo around walls (Glow and Silhouette styles)"));
        ColorPick(T("Цвет заливки", "Fill colour"), o.FillColor, T("Оттенок проходимой зоны; прозрачность задаётся альфой цвета", "Tint of walkable area; opacity is the colour alpha"));
        if (Slider(T("Радиус свечения", "Glow radius"), o.GlowRadius)) QueueOutlineTexture();
        Slider(T("Яркость свечения", "Glow intensity"), o.GlowIntensity);
        if (Slider(T("Подсветка у стен", "Wall shading"), o.InnerShade, T("Заливка гуще у стен и прозрачнее в центре проходов", "Fill is denser near walls and clearer in the middle"))) QueueOutlineTexture();
        if (Slider(T("Толщина линии", "Line thickness"), o.EdgeThickness, T("В клетках сетки", "In grid cells"))) QueueOutlineTexture();
        if (Check(T("Учитывать рельеф", "Height adjust"), o.HeightAdjust, T("Сдвигать контур по высоте, как это делает игра", "Shift the outline by terrain height like the game does"))) QueueOutlineTexture();
        ImGui.EndDisabled();

        var m = Settings.Markers;
        Section(T("Маркеры целей", "Target markers"));
        Check(T("Показывать маркеры", "Show markers"), m.Enable);
        ImGui.BeginDisabled(!m.Enable);
        Slider(T("Размер маркера", "Marker size"), m.Size, null, "%.1f");
        Check(T("Раздвигать близкие маркеры", "Spread overlapping markers"), m.AvoidOverlap,
            T("Маркеры и подписи, которые накладываются, расходятся в стороны; к настоящему месту тянется тонкая линия",
                "Overlapping markers and labels move apart; a thin line points to the real spot"));
        Check(T("Стрелки к целям за краем экрана", "Arrows to off-screen targets"), m.OffscreenArrows,
            T("Для большой карты: указатели на цели вне видимой части", "Large map: pointers to targets outside the view"));
        ImGui.EndDisabled();
    }

    private void DrawPathsTab()
    {
        var map = Settings.MapPaths;
        Section(T("Пути на карте", "Paths on map"));
        Check(T("Показывать", "Show") + "##map", map.Enable);
        ImGui.BeginDisabled(!map.Enable);
        Combo(T("Тип линии", "Line style") + "##map", () => map.Line, v => map.Line = v, Styles.LineNames);
        Combo(T("Анимация", "Animation") + "##map", () => map.Flow, v => map.Flow = v, Styles.FlowNames);
        Slider(T("Толщина", "Thickness") + "##map", map.Thickness, null, "%.1f");
        Slider(T("Непрозрачность", "Opacity") + "##map", map.Opacity);
        Check(T("Тёмная подложка", "Dark underlay") + "##map", map.DarkUnderlay, T("Тень под линией, чтобы она читалась на любом фоне", "Shadow under the line so it reads on any background"));
        PathCommon("map", map.FlowSpacing, map.Smoothing, map.Rounding, map.NearFade);
        ImGui.EndDisabled();

        var world = Settings.WorldPaths;
        Section(T("Пути в мире", "Paths in world"));
        Check(T("Показывать", "Show") + "##world", world.Enable);
        ImGui.BeginDisabled(!world.Enable);
        Check(T("Только при закрытой карте", "Only while map is closed"), world.OnlyWithClosedMap);
        Combo(T("Тип линии", "Line style") + "##world", () => world.Line, v => world.Line = v, Styles.LineNames);
        Combo(T("Анимация", "Animation") + "##world", () => world.Flow, v => world.Flow = v, Styles.FlowNames);
        Slider(T("Толщина", "Thickness") + "##world", world.Thickness, null, "%.1f");
        Slider(T("Длина пути", "Path length"), world.MaxLength, T("Сколько клеток вперёд от персонажа рисовать", "How many cells ahead of the player to draw"));
        PathCommon("world", world.FlowSpacing, world.Smoothing, world.Rounding, world.NearFade);
        ImGui.EndDisabled();

        var a = Settings.Animation;
        Section(T("Движение путей", "Path motion"));
        Slider(T("Скорость анимации", "Animation speed"), a.FlowSpeed, T("Клеток сетки в секунду", "Grid cells per second"), "%.1f");
        Slider(T("Плавность", "Smooth follow"), a.PathInertia,
            T("Насколько мягко линия догоняет пересчитанный путь. Больше — плавнее, но с небольшой задержкой",
                "How softly the line follows a recomputed path. Higher is smoother but lags slightly"));
    }

    private static void PathCommon(string id, RangeNode<float> spacing, RangeNode<int> smoothing, RangeNode<int> rounding, RangeNode<float> nearFade)
    {
        Slider(T("Шаг анимации", "Animation spacing") + "##" + id, spacing, T("Расстояние между элементами анимации, в клетках", "Distance between animation elements, in cells"), "%.0f");
        Slider(T("Сглаживание", "Smoothing") + "##" + id, smoothing, T("Больше — плавнее линия и меньше дёргается при движении", "Higher means a smoother line that wobbles less"));
        Slider(T("Скругление углов", "Corner rounding") + "##" + id, rounding, T("Сколько раз скруглять изломы линии", "How many times corners are rounded"));
        Slider(T("Затухание у персонажа", "Fade near player") + "##" + id, nearFade,
            T("На скольких клетках от персонажа линия плавно проявляется (0 — выкл.)", "Over how many cells from the player the line fades in (0 = off)"), "%.0f");
    }

    private void DrawLabelsTab()
    {
        var m = Settings.Markers;
        Section(T("Подписи на карте", "Map labels"));
        Check(T("Показывать подписи", "Show labels"), m.ShowLabels);
        ImGui.BeginDisabled(!m.ShowLabels);
        Combo(T("Вид подписей", "Label style"), () => m.Badge, v => m.Badge = v, Styles.BadgeNames);
        Check(T("Расстояние в подписи", "Distance in label"), m.ShowDistanceInLabel);
        ImGui.EndDisabled();

        var l = Settings.Legend;
        Section(T("Легенда", "Legend"));
        Check(T("Показывать легенду", "Show legend"), l.Enable);
        ImGui.BeginDisabled(!l.Enable);
        Combo(T("Вид легенды", "Legend style"), () => l.Type, v => l.Type = v, Styles.LegendNames);
        Slider(T("Позиция X", "Position X"), l.PositionX);
        Slider(T("Позиция Y", "Position Y"), l.PositionY);
        Slider(T("Межстрочный интервал", "Row spacing"), l.RowSpacing, null, "%.1f");
        Check(T("Расстояние до целей", "Distance to targets"), l.ShowDistance);
        Slider(T("Максимум строк", "Max rows"), l.MaxRows);
        ImGui.EndDisabled();

        Section(T("Цвета подписей и легенды", "Label and legend colours"));
        ColorPick(T("Текст", "Text"), m.LabelTextColor);
        ColorPick(T("Фон", "Background"), m.LabelBackground);
        ColorPick(T("Рамка", "Frame"), m.FrameColor);
    }

    private void DrawAnimationTab()
    {
        var a = Settings.Animation;
        Section(T("Карта", "Map"));
        Check(T("Плавное появление контура", "Fade in outline"), a.FadeInMap, T("Контур проявляется при смене зоны", "Outline fades in on zone change"));
        if (a.FadeInMap) Slider(T("Длительность, сек", "Duration, sec"), a.FadeInDuration, null, "%.1f");
        Check(T("Кольцо сканирования", "Scan ring"), a.ScanRing, T("Расходящееся от персонажа кольцо при входе в зону", "Ring expanding from the player on zone entry"));
        Check(T("Плавное открытие карты", "Fade on map open"), a.MapOpenFade, T("Слои радара проявляются при открытии карты", "Radar layers fade in when the map opens"));
        Check(T("Дыхание контура", "Breathing outline"), a.BreathingOutline, T("Медленное изменение яркости контура", "Slow brightness change of the outline"));

        Section(T("Маркеры", "Markers"));
        Check(T("Пульсация", "Pulse"), a.PulsingMarkers);
        Check(T("Покачивание", "Bobbing"), a.MarkerBob, T("Маркеры слегка парят вверх-вниз", "Markers float up and down"));
        Check(T("Вращение", "Spin"), a.MarkerSpin);
        Check(T("Вспышка при приближении", "Flash when near"), a.ProximityFlash, T("Маркер вспыхивает и пульсирует чаще, когда цель рядом", "Marker flashes and pulses faster when close"));
        if (a.ProximityFlash) Slider(T("Дистанция приближения", "Near distance"), a.ProximityDistance, T("В клетках пути", "In path cells"));
        Check(T("Исчезновение целей", "Vanish burst"), a.VanishBurst, T("Вспышка с осколками, когда цель пропадает (например, сундук открыт)", "Shatter effect when a target is gone (e.g. chest opened)"));

        Section(T("Пути и легенда", "Paths and legend"));
        Check(T("Прорастание пути", "Path draw-in"), a.PathDrawIn, T("Новый путь плавно вырастает от персонажа", "A new path grows from the player"));
        Check(T("Дыхание путей", "Breathing paths"), a.PathBreathing, T("Медленное изменение яркости линий", "Slow brightness change of the lines"));
        Check(T("Анимация легенды", "Legend animation"), a.LegendAnimation, T("Плавные числа расстояния и подсветка ближайшей цели", "Rolling distances and a glow on the nearest target"));
    }

    private void DrawTargetsTab()
    {
        var t = Settings.Targets;
        Section(T("Поиск целей", "Target search"));
        Check(T("Разные цвета целей", "Distinct target colours"), t.UsePalette, T("Свой цвет каждой цели вместо одного общего", "Each target gets its own colour"));
        if (!t.UsePalette) ColorPick(T("Общий цвет целей", "Common target colour"), t.DefaultColor);
        Check(T("Искать и по путям тайлов", "Match tile paths too"), t.IncludeTilePathsAsTargets, T("Нужна перезагрузка", "Needs reload"));
        Check(T("Убирать снимаемые преграды", "Ignore removable blockades"), t.ClearTriggerableBlockades,
            T("Строить пути сквозь двери и рычаги. Нужна перезагрузка", "Route through doors and levers. Needs reload"));
        if (ImGui.Button(T("Перезагрузить targets.json и зону", "Reload targets.json and zone"))) ReloadTargets();

        Section(T("Цели этой зоны", "Targets in this zone"));
        ImGui.TextWrapped(T($"Совет: на карте наведите курсор на маркер и нажмите {Settings.CustomPoints.Hotkey.Value} — откроется его редактор. Изменения действуют для цели во всех зонах.",
            $"Tip: hover a marker on the map and press {Settings.CustomPoints.Hotkey.Value} to edit it. Changes apply to that target in every zone."));

        var targets = _clusteredTargetLocations
            .Where(x => !IsCustom(x.Key) && !x.Value.Target.UserAdded)
            .OrderBy(x => x.Value.DisplayName)
            .ToList();
        if (targets.Count == 0) ImGui.TextDisabled(T("В этой зоне стандартных целей нет.", "No standard targets in this zone."));

        foreach (var (key, target) in targets)
        {
            ImGui.PushID(key);
            var hidden = IsHidden(target.Target);
            var title = hidden ? $"{NameOf(target)} ({T("скрыта", "hidden")})" : NameOf(target);
            ImGui.ColorButton("##dot", ToVec4(CurrentColor(target)), ImGuiColorEditFlags.NoTooltip, new Vector2(12, 12));
            ImGui.SameLine();
            if (ImGui.TreeNode($"{title}###node"))
            {
                var visible = !hidden;
                if (ImGui.Checkbox(T("Показывать", "Show"), ref visible)) SetTargetHidden(target, !visible);

                var name = NameOf(target);
                ImGui.SetNextItemWidth(ItemWidth);
                if (ImGui.InputText(T("Название", "Name"), ref name, 64)) RenameTarget(target, name);
                ImGui.TextDisabled($"{T("Исходное имя", "Original name")}: {target.DisplayName}");

                ImGui.TextUnformatted(T("Цвет", "Colour"));
                DrawTargetColorChoice(key, target);

                if (GetOverride(key) is { IsEmpty: false } && ImGui.Button(T("Сбросить изменения", "Reset changes"))) ResetTarget(target);
                ImGui.TreePop();
            }

            ImGui.PopID();
        }

        System.Collections.Generic.List<TargetOverride> hiddenList;
        lock (_overrideLock) hiddenList = _overrides.Values.Where(x => x.Hidden).OrderBy(x => x.OriginalName).ToList();
        if (hiddenList.Count == 0) return;

        Section($"{T("Скрытые цели во всех зонах", "Hidden targets in all zones")} ({hiddenList.Count})");
        foreach (var o in hiddenList)
        {
            ImGui.PushID("hidden" + o.Key);
            if (ImGui.SmallButton(T("Вернуть", "Restore"))) UnhideByKey(o.Key);
            ImGui.SameLine();
            ImGui.TextUnformatted(string.IsNullOrWhiteSpace(o.Name) ? o.OriginalName : $"{o.Name} ({o.OriginalName})");
            ImGui.PopID();
        }
    }

    private void DrawCustomPointsTab()
    {
        var c = Settings.CustomPoints;
        var hotkey = c.Hotkey.Value.ToString();

        Section(T("Как это работает", "How it works"));
        ImGui.TextWrapped(T(
            $"1. Откройте большую карту, наведите курсор на нужное место и нажмите {hotkey}.\n" +
            "2. В окне выберите, к чему привязать точку: объект, тайл или комната. Такая точка записывается в targets.json и находится в любой раскладке зоны. «Без привязки» — точка только на этот заход.\n" +
            $"3. Чтобы изменить или удалить точку, наведите на неё курсор и снова нажмите {hotkey}.\n" +
            "Без открытой карты точка ставится там, где стоит персонаж.",
            $"1. Open the large map, hover the spot and press {hotkey}.\n" +
            "2. In the window pick what to bind the point to: an object, a tile or a room. Such a point is written to targets.json and is found in any layout of the zone. \"No binding\" keeps it for this instance only.\n" +
            $"3. To edit or delete a point, hover it and press {hotkey} again.\n" +
            "With the map closed the point is placed where the player stands."));

        Section(T("Настройки", "Settings"));
        Check(T("Включить свои точки", "Enable custom points"), c.Enable);
        ImGui.BeginDisabled(!c.Enable);
        ImGui.TextUnformatted(T("Клавиша:", "Hotkey:"));
        ImGui.SameLine();
        if (c.Hotkey.DrawPickerButton("##i16xaNeRadarHotkey")) Input.RegisterKey(c.Hotkey.Value);
        ColorPick(T("Цвет новых точек", "New point colour"), c.DefaultColor);
        Check(T("Новые точки — только на этот заход", "New points: this instance only"), c.InstanceOnlyByDefault,
            T("Для точек без привязки. Включено: точка исчезнет в новой копии зоны.\nВыключено: точка будет в зоне всегда (города, убежище).",
                "For unbound points. On: the point is gone in a new copy of the zone.\nOff: it stays in the zone (towns, hideout)."));
        Check(T("Показывать окно выбора привязки", "Show binding window"), c.OpenEditorOnAdd,
            T("Выключено: точка сохраняется сразу, с привязкой к ближайшему уникальному объекту или тайлу (если такого нет — без привязки)",
                "Off: the point is saved at once, bound to the nearest unique object or tile (or unbound if there is none)"));
        ImGui.EndDisabled();

        DrawUserTargetsList();

        Section(T("Точки без привязки (этот заход)", "Unbound points (this instance)"));
        if (!GameController.Game.IsInGameState || _areaDimensions == null)
        {
            ImGui.TextDisabled(T("Зайдите в игру, чтобы управлять точками зоны.", "Enter the game to manage zone points."));
            return;
        }

        if (ImGui.Button(T("+ Добавить точку у персонажа", "+ Add point at player"))) AddCustomPoint(GetPlayerGrid());

        var points = CustomPointsInArea();
        if (points.Count == 0) ImGui.TextDisabled(T("В этой зоне своих точек пока нет.", "No points in this zone yet."));
        foreach (var point in points)
        {
            ImGui.PushID(point.Id);
            ImGui.ColorButton("##dot", ToVec4(point.Color), ImGuiColorEditFlags.NoTooltip, new Vector2(12, 12));
            ImGui.SameLine();
            if (ImGui.TreeNode($"{point.Name}###node"))
            {
                var name = point.Name;
                ImGui.SetNextItemWidth(ItemWidth);
                if (ImGui.InputText(T("Название", "Name"), ref name, 64)) RenameCustomPoint(point, name);
                ImGui.TextUnformatted(T("Цвет", "Colour"));
                DrawColorChoice(point.Id, point);
                DrawInstanceToggle(point.Id, point);
                if (ImGui.Button(T("Удалить точку", "Delete point"))) DeleteCustomPoint(point);
                ImGui.TreePop();
            }

            ImGui.PopID();
        }

        int others;
        lock (_customLock) others = _customPoints.Count - points.Count;
        if (others <= 0) return;
        ImGui.Spacing();
        ImGui.TextDisabled($"{T("В других зонах сохранено точек", "Points saved in other zones")}: {others}");
        if (ImGui.SmallButton(T("Удалить точки всех других зон", "Delete points of all other zones")))
        {
            lock (_customLock) _customPoints = points;
            SaveCustomPoints();
        }
    }

    /// <summary>Entries added from the game to targets.json, this zone first.</summary>
    private void DrawUserTargetsList()
    {
        var area = CurrentAreaId;
        var entries = UserTargets()
            .OrderBy(x => AppliesToCurrentArea(x) ? 0 : 1)
            .ThenBy(x => x.DisplayName)
            .ToList();
        Section($"{T("Мои точки в targets.json", "My points in targets.json")} ({entries.Count})");
        if (entries.Count == 0)
        {
            ImGui.TextDisabled(T("Пока пусто. Поставьте точку клавишей и выберите привязку.", "Empty for now. Place a point with the hotkey and pick a binding."));
            return;
        }

        foreach (var target in entries)
        {
            ImGui.PushID($"user{target.AreaKey}{target.EqualityId}");
            var color = ParseAbgr(target.Color) ?? Settings.Targets.DefaultColor.Value;
            ImGui.ColorButton("##dot", ToVec4(color), ImGuiColorEditFlags.NoTooltip, new Vector2(12, 12));
            ImGui.SameLine();
            var here = AppliesToCurrentArea(target) ? "" : $"   [{target.AreaKey}]";
            if (ImGui.TreeNode($"{target.DisplayName}{here}###node"))
            {
                var name = target.DisplayName ?? "";
                ImGui.SetNextItemWidth(ItemWidth);
                if (ImGui.InputText(T("Название", "Name"), ref name, 64))
                {
                    if (_clusteredTargetLocations.TryGetValue(target.EqualityId, out var live) && ReferenceEquals(live.Target, target))
                        RenameTarget(live, name);
                    else
                    {
                        target.DisplayName = name;
                        MarkTargetsDirty();
                    }
                }

                ImGui.TextUnformatted(T("Цвет", "Colour"));
                if (ColorRow("user" + target.EqualityId, ref color))
                {
                    target.Color = ToAbgrHex(color);
                    MarkTargetsDirty();
                }

                ImGui.TextDisabled($"{T("Привязка", "Binding")}: {DescribeBinding(target)}; {T("отмечать", "count")}: {target.ExpectedCount}");
                ImGui.TextDisabled($"{T("Зона", "Zone")}: {(target.AreaKey == "*" ? T("все зоны", "all zones") : target.AreaKey)}{(target.AreaKey == area ? T(" (текущая)", " (current)") : "")}");
                if (ImGui.Button(T("Удалить из targets.json", "Delete from targets.json"))) RemoveUserTarget(target);
                ImGui.TreePop();
            }

            ImGui.PopID();
        }
    }

    private void DrawMiscTab()
    {
        var d = Settings.Debug;
        Section(T("Где рисовать", "Where to draw"));
        Check(T("В мирных зонах (города, убежище)", "In peaceful zones (towns, hideout)"), d.RenderInPeacefulZones);
        Check(T("Поверх полноэкранных панелей", "Over fullscreen panels"), d.IgnoreFullscreenPanels);
        Check(T("Поверх больших панелей", "Over large panels"), d.IgnoreLargePanels);

        Section(T("Подгонка под карту", "Map alignment"));
        Slider(T("Масштаб", "Scale"), d.CustomScale, T("Если контур не совпадает с картой игры", "If the outline does not match the game map"));
        Slider(T("Смещение X", "Offset X"), d.MapCenterOffsetX);
        Slider(T("Смещение Y", "Offset Y"), d.MapCenterOffsetY);

        Section(T("Производительность", "Performance"));
        if (Slider(T("Макс. размер текстуры", "Max texture size"), Settings.Outline.MaximumTextureDimension,
                T("Меньше — экономнее видеопамять, но контур грубее", "Lower saves video memory but the outline gets coarser")))
            QueueOutlineTexture();
    }

    #endregion
}