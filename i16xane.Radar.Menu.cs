using System;
using System.Collections.Generic;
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
        LanguageButton("ru", "RU", 0, DrawRussianFlag);
        ImGui.SameLine(0, 6);
        LanguageButton("en", "EN", 1, DrawBritishFlag);
        Loc.En = Settings.Language == 1;
        SyncPointsLanguage();
        ImGui.Spacing();

        var pushed = PushThemedTabColors();
        if (ImGui.BeginTabBar("##I16xaNeRadarTabs"))
        {
            Tab(T("Карта", "Map") + "###map", DrawMapTab);
            Tab(T("Пути", "Paths") + "###paths", DrawPathsTab);
            Tab(T("Подписи и легенда", "Labels & legend") + "###labels", DrawLabelsTab);
            Tab(T("Анимации", "Animations") + "###anim", DrawAnimationTab);
            Tab(T("Точки", "Points") + "###points", DrawPointsTab);
            Tab(T("Прочее", "Other") + "###misc", DrawMiscTab);
            ImGui.EndTabBar();
        }

        ImGui.PopStyleColor(pushed);
    }

    private static System.Numerics.Vector4 StyleColor(ImGuiCol col) => ImGui.GetStyle().Colors[(int)col];

    /// <summary>
    /// Many ExileApi themes (Default, Sakura...) leave the tab colours at the stock ImGui blue.
    /// Then the tabs take the theme's header and button colours, so they match the rest of the menu.
    /// A theme with its own tab colours is left alone. Returns how many colours were pushed.
    /// </summary>
    private static int PushThemedTabColors()
    {
        var tab = StyleColor(ImGuiCol.Tab);
        var stockBlue = MathF.Abs(tab.X - 0.18f) < 0.03f && MathF.Abs(tab.Y - 0.35f) < 0.03f && MathF.Abs(tab.Z - 0.58f) < 0.03f;
        if (!stockBlue) return 0;

        ImGui.PushStyleColor(ImGuiCol.Tab, StyleColor(ImGuiCol.Header));
        ImGui.PushStyleColor(ImGuiCol.TabHovered, StyleColor(ImGuiCol.ButtonHovered));
        ImGui.PushStyleColor(ImGuiCol.TabActive, StyleColor(ImGuiCol.Button));
        ImGui.PushStyleColor(ImGuiCol.TabUnfocused, StyleColor(ImGuiCol.Header));
        ImGui.PushStyleColor(ImGuiCol.TabUnfocusedActive, StyleColor(ImGuiCol.Button));
        return 5;
    }

    private static void Tab(string name, Action body)
    {
        if (!ImGui.BeginTabItem(name)) return;
        ImGui.Spacing();
        body();
        ImGui.EndTabItem();
    }

    #region Widgets

    private static uint Rgba(int r, int g, int b, int a = 255) =>
        ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(r / 255f, g / 255f, b / 255f, a / 255f));

    /// <summary>
    /// A flag + code button in the colours of the current ExileApi theme; the selected language uses
    /// the theme's active button colour. Flags are drawn with shapes because the HUD font has no flag emoji.
    /// </summary>
    private void LanguageButton(string id, string label, int language, Action<ImDrawListPtr, Vector2, Vector2> drawFlag)
    {
        var selected = Settings.Language == language;
        var flagSize = new Vector2(22, 14);
        var textSize = ImGui.CalcTextSize(label);
        var pad = new Vector2(5, 3);
        var size = new Vector2(pad.X + flagSize.X + 5 + textSize.X + pad.X, MathF.Max(flagSize.Y, textSize.Y) + pad.Y * 2);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##lang{id}", size);
        var hovered = ImGui.IsItemHovered();

        var dl = ImGui.GetWindowDrawList();
        var rounding = ImGui.GetStyle().FrameRounding;
        var background = selected ? ImGuiCol.ButtonActive : hovered ? ImGuiCol.ButtonHovered : ImGuiCol.FrameBg;
        dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(background), rounding);
        dl.AddRect(pos, pos + size, ImGui.GetColorU32(selected ? ImGuiCol.CheckMark : ImGuiCol.Border), rounding);

        var flagPos = new Vector2(pos.X + pad.X, pos.Y + (size.Y - flagSize.Y) / 2);
        drawFlag(dl, flagPos, flagSize);
        dl.AddRect(flagPos, flagPos + flagSize, Rgba(0, 0, 0, 140));
        dl.AddText(new Vector2(flagPos.X + flagSize.X + 5, pos.Y + (size.Y - textSize.Y) / 2),
            ImGui.GetColorU32(selected || hovered ? ImGuiCol.Text : ImGuiCol.TextDisabled), label);

        if (hovered)
            ImGui.SetTooltip(language == 1
                ? "English. Each language has its own point list; switching swaps them"
                : "Русский. У каждого языка свой список точек; при смене языка они переключаются");
        if (clicked && !selected) Settings.Language = language;
    }

    private static void DrawRussianFlag(ImDrawListPtr dl, Vector2 p, Vector2 s)
    {
        var third = s.Y / 3;
        dl.AddRectFilled(p, new Vector2(p.X + s.X, p.Y + third), Rgba(255, 255, 255));
        dl.AddRectFilled(new Vector2(p.X, p.Y + third), new Vector2(p.X + s.X, p.Y + third * 2), Rgba(0, 57, 166));
        dl.AddRectFilled(new Vector2(p.X, p.Y + third * 2), p + s, Rgba(213, 43, 30));
    }

    private static void DrawBritishFlag(ImDrawListPtr dl, Vector2 p, Vector2 s)
    {
        var white = Rgba(255, 255, 255);
        var red = Rgba(200, 16, 46);
        var centre = p + s / 2;
        dl.PushClipRect(p, p + s, true);
        dl.AddRectFilled(p, p + s, Rgba(1, 33, 105));

        // diagonals: wide white saltire with a thin red one on top
        var topRight = new Vector2(p.X + s.X, p.Y);
        var bottomLeft = new Vector2(p.X, p.Y + s.Y);
        dl.AddLine(p, p + s, white, s.Y * 0.3f);
        dl.AddLine(topRight, bottomLeft, white, s.Y * 0.3f);
        dl.AddLine(p, p + s, red, s.Y * 0.12f);
        dl.AddLine(topRight, bottomLeft, red, s.Y * 0.12f);

        // upright cross: white border, red centre
        var w = s.Y * 0.2f;
        dl.AddRectFilled(new Vector2(p.X, centre.Y - w), new Vector2(p.X + s.X, centre.Y + w), white);
        dl.AddRectFilled(new Vector2(centre.X - w, p.Y), new Vector2(centre.X + w, p.Y + s.Y), white);
        var r = s.Y * 0.11f;
        dl.AddRectFilled(new Vector2(p.X, centre.Y - r), new Vector2(p.X + s.X, centre.Y + r), red);
        dl.AddRectFilled(new Vector2(centre.X - r, p.Y), new Vector2(centre.X + r, p.Y + s.Y), red);
        dl.PopClipRect();
    }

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
        ColorPick(T("Цвет свечения", "Glow colour"), o.GlowColor, T("Ореол вокруг стен (в стилях 'Свечение' и 'Силуэт')", "Halo around walls (Glow and Silhouette styles)"));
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
            T("Насколько мягко линия догоняет пересчитанный путь. Больше - плавнее, но с небольшой задержкой",
                "How softly the line follows a recomputed path. Higher is smoother but lags slightly"));
    }

    private static void PathCommon(string id, RangeNode<float> spacing, RangeNode<int> smoothing, RangeNode<int> rounding, RangeNode<float> nearFade)
    {
        Slider(T("Шаг анимации", "Animation spacing") + "##" + id, spacing, T("Расстояние между элементами анимации, в клетках", "Distance between animation elements, in cells"), "%.0f");
        Slider(T("Сглаживание", "Smoothing") + "##" + id, smoothing, T("Больше - плавнее линия и меньше дёргается при движении", "Higher means a smoother line that wobbles less"));
        Slider(T("Скругление углов", "Corner rounding") + "##" + id, rounding, T("Сколько раз скруглять изломы линии", "How many times corners are rounded"));
        Slider(T("Затухание у персонажа", "Fade near player") + "##" + id, nearFade,
            T("На скольких клетках от персонажа линия плавно проявляется (0 - выкл.)", "Over how many cells from the player the line fades in (0 = off)"), "%.0f");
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

    private string _pointFilter = "";
    private string _confirmDeleteId;

    private void DrawPointsTab()
    {
        var c = Settings.CustomPoints;
        var hotkey = c.Hotkey.Value.ToString();

        Section(T("Как это работает", "How it works"));
        ImGui.TextWrapped(T(
            $"- Откройте большую карту, наведите курсор на место и нажмите {hotkey}. Без карты точка ставится у персонажа.\n" +
            "- В окне выберите привязку. Объект, тайл или комната ([1] - единственные в зоне) находятся в любой раскладке зоны; координаты - только в этой.\n" +
            "- Нужного нет рядом - впишите часть имени в поиск: он ищет по всей зоне. Маска с * привязывает ко всем совпадениям.\n" +
            $"- {hotkey} над маркером открывает точку: переименовать, перекрасить, перепривязать, выключить или удалить.",
            $"- Open the large map, hover a spot and press {hotkey}. With the map closed the point goes to the player.\n" +
            "- Pick a binding in the window. An object, tile or room ([1] = the only one in the zone) is found in any layout; coordinates only in this one.\n" +
            "- Nothing suitable nearby? Type part of a name into the search: it looks through the whole zone. A mask with * binds to every match.\n" +
            $"- {hotkey} over a marker opens the point: rename, recolour, rebind, disable or delete."));

        Section(T("Настройки", "Settings"));
        Check(T("Клавиша добавления и правки точек", "Hotkey to add and edit points"), c.Enable, T("Выключено: точки показываются, но клавиша не работает", "Off: points are shown but the hotkey does nothing"));
        ImGui.BeginDisabled(!c.Enable);
        ImGui.TextUnformatted(T("Клавиша:", "Hotkey:"));
        ImGui.SameLine();
        if (c.Hotkey.DrawPickerButton("##i16xaNeRadarHotkey")) Input.RegisterKey(c.Hotkey.Value);
        ImGui.EndDisabled();
        ColorPick(T("Цвет новых точек", "New point colour"), c.DefaultColor);
        Check(T("Точки по координатам - только на этот заход", "Coordinate points: this instance only"), c.InstanceOnlyByDefault,
            T("Что выбрано по умолчанию для точек без привязки.\nВключено: точка исчезнет в новой копии зоны. Выключено: останется в зоне (города, убежище).",
                "Default for points without a binding.\nOn: gone in a new copy of the zone. Off: stays in the zone (towns, hideout)."));
        Check(T("Показывать окно при добавлении", "Show the window when adding"), c.OpenEditorOnAdd,
            T("Выключено: точка сохраняется сразу, с привязкой к ближайшему уникальному объекту или тайлу (если такого нет - по координатам)",
                "Off: the point is saved at once, bound to the nearest unique object or tile (or by coordinates if there is none)"));
        Slider(T("Радиус поиска привязок", "Binding search radius"), c.SearchRadius, T("На сколько клеток вокруг места искать объекты и тайлы", "How many cells around the spot to look for objects and tiles"));

        var t = Settings.Targets;
        Check(T("Искать и по путям тайлов", "Match tile paths too"), t.IncludeTilePathsAsTargets, T("Привязка к .tdt-путям тайлов, не только к их именам", "Bind to tile .tdt paths, not only to tile names"));
        Check(T("Убирать снимаемые преграды", "Ignore removable blockades"), t.ClearTriggerableBlockades, T("Строить пути сквозь двери и рычаги", "Route through doors and levers"));
        if (GameController.Game.IsInGameState && ImGui.Button(T("Пересканировать зону", "Rescan zone"))) RescanArea();

        DrawDefaultSetReset();

        if (!GameController.Game.IsInGameState || _areaDimensions == null)
        {
            Section(T("Точки этой зоны", "Points in this zone"));
            ImGui.TextDisabled(T("Зайдите в игру, чтобы управлять точками зоны.", "Enter the game to manage zone points."));
        }
        else
        {
            DrawZonePoints();
        }

        DrawAllPoints();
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
                T("Меньше - экономнее видеопамять, но контур грубее", "Lower saves video memory but the outline gets coarser")))
            QueueOutlineTexture();
    }

    #endregion
}
