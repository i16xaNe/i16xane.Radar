using System;
using ExileCore;
using Hexa.NET.ImGui;
using SharpDX;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace I16xaNeRadar;

/// <summary>
/// The plugin menu in the look of i16xaNe.UltimatumHelper: a sidebar with the sections and the language at the bottom,
/// the settings of the selected section as rows (label left, control right), and a live preview on the right.
/// The colours come from the ExileApi theme or are the built-in dark gold (Look - Menu colours), see <see cref="Menu"/>.
/// </summary>
public partial class I16xaNeRadar
{
    private const float SidebarWidth = 230f;
    private const float PreviewWidth = 340f;
    private const float ItemWidth = 230f;

    private enum MenuSection { Map, Paths, Markers, Legend, Points, Animation, Look }

    private MenuSection _section = MenuSection.Map;
    private bool _showAll;
    private string _menuErrorLogged;

    private static string T(string ru, string en) => Loc.T(ru, en);
    private static uint ToU32(Color c) => ImGuiCanvas.U32(c);
    private static string Percent(float v) => $"{v * 100:0}%";

    public override void DrawSettings()
    {
        SyncPointsLanguage();
        Loc.En = PointsEnglish;

        var avail = ImGui.GetContentRegionAvail();
        var width = Math.Max(640f, avail.X);
        var height = Math.Max(560f, avail.Y - 4);
        var origin = ImGui.GetCursorScreenPos();
        // the points page has long lists and needs the width; a narrow window drops the preview
        var showPreview = _section != MenuSection.Points && width >= 940f;
        var centerWidth = width - SidebarWidth - (showPreview ? PreviewWidth : 0);

        Menu.PushTheme(Settings.MenuFromTheme.Value);
        try
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(origin, origin + new Vector2(width, height), Menu.U32(Menu.Bg));
            dl.AddRectFilled(origin, origin + new Vector2(SidebarWidth, height), Menu.U32(Menu.SidebarBg));
            if (showPreview)
                dl.AddRectFilled(origin + new Vector2(width - PreviewWidth, 0), origin + new Vector2(width, height), Menu.U32(Menu.PreviewBg));
            dl.AddLine(origin + new Vector2(SidebarWidth, 0), origin + new Vector2(SidebarWidth, height), Menu.U32(Menu.Frame));
            if (showPreview)
                dl.AddLine(origin + new Vector2(width - PreviewWidth, 0), origin + new Vector2(width - PreviewWidth, height), Menu.U32(Menu.Frame));
            dl.AddRect(origin, origin + new Vector2(width, height), Menu.U32(Menu.Frame), 0, 1.5f);

            ImGui.SetCursorScreenPos(origin);
            if (ImGui.BeginChild("##radarSidebar", new Vector2(SidebarWidth, height), ImGuiChildFlags.None,
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground))
                Guarded(() => DrawSidebar(height));
            ImGui.EndChild();

            ImGui.SetCursorScreenPos(origin + new Vector2(SidebarWidth, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(30, 26));
            if (ImGui.BeginChild("##radarCenter", new Vector2(centerWidth, height), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoBackground))
                Guarded(DrawSectionPage);
            ImGui.EndChild();

            if (showPreview)
            {
                ImGui.SetCursorScreenPos(origin + new Vector2(width - PreviewWidth, 0));
                if (ImGui.BeginChild("##radarPreview", new Vector2(PreviewWidth, height), ImGuiChildFlags.AlwaysUseWindowPadding,
                        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground))
                    Guarded(() => DrawMenuPreview(height));
                ImGui.EndChild();
            }

            ImGui.PopStyleVar();
        }
        finally
        {
            Menu.PopTheme();
        }

        ImGui.SetCursorScreenPos(origin + new Vector2(0, height + 4));
        ImGui.Dummy(new Vector2(width, 1));
    }

    /// <summary>A failing part of the menu is reported in place instead of breaking the whole settings window.</summary>
    private void Guarded(Action draw)
    {
        try
        {
            draw();
        }
        catch (Exception ex)
        {
            ImGui.TextColored(new Vector4(0.88f, 0.43f, 0.38f, 1f), ex.Message);
            if (_menuErrorLogged == ex.Message) return;
            _menuErrorLogged = ex.Message;
            DebugWindow.LogError($"i16xaNe.Radar settings menu: {ex}");
        }
    }

    #region Sidebar

    private (MenuSection Section, string Label)[] Sections =>
    [
        (MenuSection.Map, T("Карта", "Map")),
        (MenuSection.Paths, T("Пути", "Paths")),
        (MenuSection.Markers, T("Метки", "Markers")),
        (MenuSection.Legend, T("Легенда", "Legend")),
        (MenuSection.Points, T("Точки", "Points")),
        (MenuSection.Animation, T("Анимация", "Animation")),
        (MenuSection.Look, T("Вид", "Look")),
    ];

    private void DrawSidebar(float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var o = ImGui.GetWindowPos();

        Menu.SmallCaps(dl, "i16xaNe.Radar", o + new Vector2(28, 30), 1.3f, Menu.Gold);
        dl.AddLine(o + new Vector2(0, 86), o + new Vector2(SidebarWidth, 86), Menu.U32(Menu.Separator));

        var y = 104f;
        var step = MathF.Min(54, (height - y - 126) / 7);
        foreach (var (section, label) in Sections)
        {
            var min = o + new Vector2(14, y);
            var size = new Vector2(SidebarWidth - 28, step - 6);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##sec{section}", size))
            {
                _section = section;
                _showAll = false;
            }

            var hovered = ImGui.IsItemHovered();
            var on = _section == section;
            if (on)
            {
                dl.AddRectFilled(min, min + size, Menu.U32(Menu.ActiveBg));
                dl.AddRectFilled(min, min + new Vector2(3, size.Y), Menu.U32(Menu.Gold));
            }

            var cy = min.Y + size.Y / 2;
            Menu.Diamond(dl, new Vector2(min.X + 18, cy), on ? 6f : 5f, on ? Menu.Gold : hovered ? Menu.GoldDim : Menu.Mark);
            var ts = Menu.Measure(label, 1.1f);
            Menu.Text2(dl, label, new Vector2(min.X + 36, cy - ts.Y / 2), 1.1f, on ? Menu.Gold : hovered ? Menu.Text : Menu.TextSoft);
            if (hovered && !on) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            y += step;
        }

        // bottom: language and a short summary
        var bottom = o.Y + height;
        dl.AddLine(new Vector2(o.X, bottom - 118), new Vector2(o.X + SidebarWidth, bottom - 118), Menu.U32(Menu.Separator));
        ImGui.SetCursorScreenPos(new Vector2(o.X + 26, bottom - 104));
        DrawLanguageSwitch();

        var (first, second) = SidebarSummary();
        dl.AddText(new Vector2(o.X + 28, bottom - 62), Menu.U32(Menu.TextDim), first);
        dl.AddText(new Vector2(o.X + 28, bottom - 40), Menu.U32(Menu.TextDim), second);
        ImGui.SetCursorScreenPos(new Vector2(o.X, bottom - 2));
        ImGui.Dummy(new Vector2(1, 1));
    }

    private (string, string) SidebarSummary()
    {
        int total;
        lock (_customLock) total = _customPoints.Count;
        if (!GameController.Game.IsInGameState || _areaDimensions == null)
            return (T($"Точек: {total}", $"Points: {total}"), T("вне игры", "not in game"));
        return ($"{CurrentAreaId}: {T("точек", "points")} {CustomPointsInArea().Count}",
            T($"{Settings.CustomPoints.Hotkey.Value} - новая точка", $"{Settings.CustomPoints.Hotkey.Value} - new point"));
    }

    private void DrawLanguageSwitch()
    {
        var size = new Vector2(64, 28);
        var changed = false;
        if (LanguageButton("RU", false, !PointsEnglish, size))
        {
            Settings.Language = 0;
            changed = true;
        }
        ImGui.SameLine(0, 8);
        if (LanguageButton("EN", true, PointsEnglish, size))
        {
            Settings.Language = 1;
            changed = true;
        }
        if (changed) SyncPointsLanguage();
        Loc.En = PointsEnglish;
    }

    /// <summary>Flag + language code in the segmented style; returns true when a not selected language is clicked.</summary>
    private static bool LanguageButton(string code, bool english, bool selected, Vector2 size)
    {
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##lang.{code}", size);
        var hovered = ImGui.IsItemHovered();
        var max = min + size;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Menu.U32(selected ? Menu.SegmentOnBg : Menu.SegmentBg), 2f);
        dl.AddRect(min, max, Menu.U32(selected ? Menu.Gold : hovered ? Menu.GoldDim : Menu.SegmentBorder), 2f, selected ? 1.5f : 1f);

        const float flagHeight = 12f;
        var flagMin = new Vector2(min.X + 9, min.Y + (size.Y - flagHeight) / 2);
        DrawFlag(english, flagMin, flagHeight);
        var ts = ImGui.CalcTextSize(code);
        dl.AddText(new Vector2(flagMin.X + flagHeight * 1.5f + 7, min.Y + (size.Y - ts.Y) / 2), Menu.U32(selected ? Menu.Gold : Menu.Text), code);
        if (hovered && !selected) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (hovered)
            Menu.Tip(english
                ? "English. Each language has its own point list; switching swaps them."
                : "Русский. У каждого языка свой список точек; при смене языка они переключаются.");
        return clicked && !selected;
    }

    /// <summary>Small flag drawn with shapes (the HUD font has no flag emoji): Russian tricolour or the Union Jack.</summary>
    private static void DrawFlag(bool english, Vector2 min, float h)
    {
        var dl = ImGui.GetWindowDrawList();
        var max = min + new Vector2(h * 1.5f, h);
        uint C(float r, float g, float b) => ImGui.GetColorU32(new Vector4(r, g, b, 1f));

        dl.PushClipRect(min, max, true);
        if (!english)
        {
            var third = h / 3;
            dl.AddRectFilled(min, new Vector2(max.X, min.Y + third), C(1f, 1f, 1f));
            dl.AddRectFilled(new Vector2(min.X, min.Y + third), new Vector2(max.X, min.Y + third * 2), C(0f, 0.22f, 0.65f));
            dl.AddRectFilled(new Vector2(min.X, min.Y + third * 2), max, C(0.84f, 0.17f, 0.12f));
        }
        else
        {
            var white = C(1f, 1f, 1f);
            var red = C(0.78f, 0.06f, 0.18f);
            var center = (min + max) / 2;
            dl.AddRectFilled(min, max, C(0.004f, 0.13f, 0.41f));
            dl.AddLine(min, max, white, h * 0.22f);
            dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), white, h * 0.22f);
            dl.AddLine(min, max, red, h * 0.08f);
            dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), red, h * 0.08f);
            dl.AddRectFilled(new Vector2(center.X - h * 0.17f, min.Y), new Vector2(center.X + h * 0.17f, max.Y), white);
            dl.AddRectFilled(new Vector2(min.X, center.Y - h * 0.17f), new Vector2(max.X, center.Y + h * 0.17f), white);
            dl.AddRectFilled(new Vector2(center.X - h * 0.1f, min.Y), new Vector2(center.X + h * 0.1f, max.Y), red);
            dl.AddRectFilled(new Vector2(min.X, center.Y - h * 0.1f), new Vector2(max.X, center.Y + h * 0.1f), red);
        }

        dl.PopClipRect();
        dl.AddRect(min, max, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f)));
    }

    #endregion

    #region Page frame

    private static void PageHeader(string title, string subtitle)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        Menu.SmallCaps(dl, title, pos, 1.45f, Menu.Gold);
        var titleH = Menu.Measure("A", 1.45f).Y;
        var lines = Menu.Wrap(subtitle, ImGui.GetContentRegionAvail().X);
        for (var i = 0; i < lines.Length; i++)
            dl.AddText(pos + new Vector2(0, titleH + 12 + i * ImGui.GetTextLineHeightWithSpacing()), Menu.U32(Menu.TextDim), lines[i]);
        ImGui.SetCursorScreenPos(pos + new Vector2(0, titleH + 12 + ImGui.GetTextLineHeightWithSpacing() * lines.Length + 18));
        ImGui.Dummy(new Vector2(1, 1));
        var w = ImGui.GetContentRegionAvail().X;
        var y = ImGui.GetCursorScreenPos().Y;
        dl.AddLine(new Vector2(pos.X, y), new Vector2(pos.X + w, y), Menu.U32(Menu.Separator));
    }

    /// <summary>
    /// "All settings of the section" link with a drawn triangle (the font has no arrow glyphs).
    /// At the bottom of the page when it fits there; <paramref name="inline"/> keeps it right under the rows.
    /// </summary>
    private void MoreLink(bool inline = false)
    {
        var label = _showAll ? T("Меньше настроек", "Fewer settings") : T("Все настройки раздела", "All settings of the section");
        var bottom = ImGui.GetWindowPos().Y + ImGui.GetWindowHeight() - 56;
        var pos = ImGui.GetCursorScreenPos();
        if (!inline && pos.Y + 20 < bottom) pos.Y = bottom;
        else pos.Y += 18;
        ImGui.SetCursorScreenPos(pos);
        var ts = Menu.Measure(label, 1.08f);
        if (ImGui.InvisibleButton("##more", ts + new Vector2(22, 6))) _showAll = !_showAll;
        var hovered = ImGui.IsItemHovered();
        var color = hovered ? Menu.GoldHover : Menu.Gold;
        var dl = ImGui.GetWindowDrawList();
        Menu.Text2(dl, label, pos, 1.08f, color);
        Menu.Arrow(dl, new Vector2(pos.X + ts.X + 13, pos.Y + ts.Y / 2), ts.Y * 0.5f, color, _showAll);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.Dummy(new Vector2(1, 8));
    }

    private static int Index(int value, string[] names) => Math.Clamp(value, 0, names.Length - 1);

    /// <summary>A wrapped dim paragraph inside a page.</summary>
    private static void PageNote(string text)
    {
        ImGui.Dummy(new Vector2(1, 6));
        ImGui.PushStyleColor(ImGuiCol.Text, Menu.TextDim);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    private void DrawSectionPage()
    {
        switch (_section)
        {
            case MenuSection.Map:
                DrawMapPage();
                break;
            case MenuSection.Paths:
                DrawPathsPage();
                break;
            case MenuSection.Markers:
                DrawMarkersPage();
                break;
            case MenuSection.Legend:
                DrawLegendPage();
                break;
            case MenuSection.Points:
                DrawPointsPage();
                break;
            case MenuSection.Animation:
                DrawAnimationPage();
                break;
            case MenuSection.Look:
                DrawLookPage();
                break;
        }
    }

    #endregion

    #region Pages

    private void DrawMapPage()
    {
        var o = Settings.Outline;
        PageHeader(T("Карта", "Map"), T("Контур уровня поверх карты игры: стиль, цвета и свечение.", "The level outline over the game map: style, colours and glow."));
        Menu.ToggleRow(T("Показывать контур", "Show outline"), null, o.Enable);
        var on = o.Enable.Value;
        var style = Menu.ChoiceRow(T("Стиль", "Style"), null, "##outlineStyle", Styles.OutlineNames, Index(o.Type, Styles.OutlineNames), on);
        if (style >= 0)
        {
            o.Type = style;
            QueueOutlineTexture();
        }

        Menu.SwatchRow(T("Цвет линии", "Line colour"), null, "##edgeColor", o.EdgeColor, on);
        Menu.SwatchRow(T("Цвет заливки", "Fill colour"), T("Оттенок проходимой зоны; прозрачность задаётся альфой цвета.", "Tint of the walkable area; opacity is the colour alpha."),
            "##fillColor", o.FillColor, on);
        Menu.SwatchRow(T("Цвет свечения", "Glow colour"), T("Ореол вокруг стен в стилях 'Свечение' и 'Силуэт'.", "Halo around the walls in the Glow and Silhouette styles."),
            "##glowColor", o.GlowColor, on);

        if (_showAll)
        {
            if (Menu.SliderRow(T("Радиус свечения", "Glow radius"), null, o.GlowRadius, v => v.ToString("0.0"), on)) QueueOutlineTexture();
            Menu.SliderRow(T("Яркость свечения", "Glow intensity"), null, o.GlowIntensity, Percent, on);
            if (Menu.SliderRow(T("Подсветка у стен", "Wall shading"), T("Заливка гуще у стен и прозрачнее в центре проходов.", "The fill is denser near walls and clearer in the middle."),
                    o.InnerShade, Percent, on))
                QueueOutlineTexture();
            if (Menu.SliderRow(T("Толщина линии", "Line thickness"), T("В клетках сетки.", "In grid cells."), o.EdgeThickness, null, on)) QueueOutlineTexture();
            if (Menu.ToggleRow(T("Учитывать рельеф", "Height adjust"), T("Сдвигать контур по высоте, как это делает игра.", "Shift the outline by terrain height like the game does."),
                    o.HeightAdjust, on))
                QueueOutlineTexture();
            if (Menu.SliderRow(T("Размер текстуры", "Texture size"), T("Меньше - экономнее видеопамять, но контур грубее.", "Lower saves video memory but the outline gets coarser."),
                    o.MaximumTextureDimension, v => $"{v}px", on))
                QueueOutlineTexture();
        }

        MoreLink();
    }

    private void DrawPathsPage()
    {
        var map = Settings.MapPaths;
        var world = Settings.WorldPaths;
        PageHeader(T("Пути", "Paths"), T("Линии от персонажа к точкам: на карте и прямо в мире.", "Lines from the player to the points: on the map and in the world."));
        Menu.ToggleRow(T("Пути на карте", "Paths on the map"), null, map.Enable);
        var line = Menu.ChoiceRow(T("Линия", "Line"), null, "##mapLine", Styles.LineNames, Index(map.Line, Styles.LineNames), map.Enable);
        if (line >= 0) map.Line = line;
        var flow = Menu.ChoiceRow(T("Анимация", "Animation"), null, "##mapFlow", Styles.FlowNames, Index(map.Flow, Styles.FlowNames), map.Enable);
        if (flow >= 0) map.Flow = flow;
        Menu.ToggleRow(T("Пути в мире", "Paths in the world"), T("Линия по земле от персонажа вдоль пути.", "A line on the ground from the player along the path."), world.Enable);
        Menu.ToggleRow(T("Только при закрытой карте", "Only while the map is closed"), null, world.OnlyWithClosedMap, world.Enable);

        if (_showAll)
        {
            Menu.Heading(T("На карте", "On the map"));
            Menu.SliderRow(T("Толщина", "Thickness"), null, map.Thickness, v => v.ToString("0.0"), map.Enable);
            Menu.SliderRow(T("Непрозрачность", "Opacity"), null, map.Opacity, Percent, map.Enable);
            Menu.ToggleRow(T("Тёмная подложка", "Dark underlay"), T("Тень под линией, чтобы она читалась на любом фоне.", "A shadow under the line so it reads on any background."), map.DarkUnderlay, map.Enable);
            PathRows(map.FlowSpacing, map.Smoothing, map.Rounding, map.NearFade, map.Enable);

            Menu.Heading(T("В мире", "In the world"));
            var worldLine = Menu.ChoiceRow(T("Линия", "Line"), null, "##worldLine", Styles.LineNames, Index(world.Line, Styles.LineNames), world.Enable);
            if (worldLine >= 0) world.Line = worldLine;
            var worldFlow = Menu.ChoiceRow(T("Анимация", "Animation"), null, "##worldFlow", Styles.FlowNames, Index(world.Flow, Styles.FlowNames), world.Enable);
            if (worldFlow >= 0) world.Flow = worldFlow;
            Menu.SliderRow(T("Толщина", "Thickness"), null, world.Thickness, v => v.ToString("0.0"), world.Enable);
            Menu.SliderRow(T("Длина пути", "Path length"), T("Сколько клеток вперёд от персонажа рисовать.", "How many cells ahead of the player to draw."), world.MaxLength, null, world.Enable);
            PathRows(world.FlowSpacing, world.Smoothing, world.Rounding, world.NearFade, world.Enable);

            var a = Settings.Animation;
            Menu.Heading(T("Движение", "Motion"));
            Menu.SliderRow(T("Скорость анимации", "Animation speed"), T("Клеток сетки в секунду.", "Grid cells per second."), a.FlowSpeed, v => v.ToString("0.0"));
            Menu.SliderRow(T("Плавность", "Smooth follow"),
                T("Насколько мягко линия догоняет пересчитанный путь. Больше - плавнее, но с небольшой задержкой.",
                    "How softly the line follows a recomputed path. Higher is smoother but lags slightly."), a.PathInertia, Percent);
        }

        MoreLink();
    }

    private static void PathRows(ExileCore.Shared.Nodes.RangeNode<float> spacing, ExileCore.Shared.Nodes.RangeNode<int> smoothing,
        ExileCore.Shared.Nodes.RangeNode<int> rounding, ExileCore.Shared.Nodes.RangeNode<float> nearFade, bool enabled)
    {
        Menu.SliderRow(T("Шаг анимации", "Animation spacing"), T("Расстояние между элементами анимации, в клетках.", "Distance between animation elements, in cells."),
            spacing, v => v.ToString("0"), enabled);
        Menu.SliderRow(T("Сглаживание", "Smoothing"), T("Больше - плавнее линия и меньше дёргается при движении.", "Higher means a smoother line that wobbles less."), smoothing, null, enabled);
        Menu.SliderRow(T("Скругление углов", "Corner rounding"), T("Сколько раз скруглять изломы линии.", "How many times corners are rounded."), rounding, null, enabled);
        Menu.SliderRow(T("Затухание у персонажа", "Fade near the player"),
            T("На скольких клетках от персонажа линия плавно проявляется (0 - выкл.).", "Over how many cells from the player the line fades in (0 = off)."),
            nearFade, v => v.ToString("0"), enabled);
    }

    private static readonly float[] MarkerSizes = [10f, 15f, 20f];

    private void DrawMarkersPage()
    {
        var m = Settings.Markers;
        PageHeader(T("Метки", "Markers"), T("Маркеры точек на карте и подписи над ними.", "Point markers on the map and the labels above them."));
        Menu.ToggleRow(T("Показывать маркеры", "Show markers"), null, m.Enable);
        var sizeIndex = Array.FindIndex(MarkerSizes, s => MathF.Abs(s - m.Size.Value) < 0.05f);
        var size = Menu.ChoiceRow(T("Размер", "Size"), T("Точное значение - в 'Все настройки раздела'.", "The exact value is under 'All settings of the section'."),
            "##markerSize", [T("Мелко", "Small"), T("Обычно", "Normal"), T("Крупно", "Large")], sizeIndex, m.Enable);
        if (size >= 0) m.Size.Value = MarkerSizes[size];
        Menu.ToggleRow(T("Подписи", "Labels"), null, m.ShowLabels);
        var badge = Menu.ChoiceRow(T("Вид подписи", "Label style"), null, "##badge", Styles.BadgeNames, Index(m.Badge, Styles.BadgeNames), m.ShowLabels);
        if (badge >= 0) m.Badge = badge;
        Menu.ToggleRow(T("Раздвигать близкие", "Spread overlapping"),
            T("Маркеры и подписи, которые накладываются, расходятся в стороны; к настоящему месту тянется тонкая линия.",
                "Overlapping markers and labels move apart; a thin line points to the real spot."), m.AvoidOverlap, m.Enable);
        Menu.ToggleRow(T("Стрелки за краем экрана", "Arrows to off-screen points"),
            T("На большой карте: указатели на точки вне видимой части.", "Large map: pointers to points outside the view."), m.OffscreenArrows, m.Enable);

        if (_showAll)
        {
            Menu.SliderRow(T("Точный размер", "Exact size"), null, m.Size, v => v.ToString("0.0"), m.Enable);
            Menu.ToggleRow(T("Расстояние в подписи", "Distance in the label"), null, m.ShowDistanceInLabel, m.ShowLabels);
            Menu.Heading(T("Цвета подписей и легенды", "Label and legend colours"));
            Menu.SwatchRow(T("Текст", "Text"), null, "##labelText", m.LabelTextColor);
            Menu.SwatchRow(T("Фон", "Background"), null, "##labelBg", m.LabelBackground);
            Menu.SwatchRow(T("Рамка", "Frame"), null, "##labelFrame", m.FrameColor);
        }

        MoreLink();
    }

    private void DrawLegendPage()
    {
        var l = Settings.Legend;
        PageHeader(T("Легенда", "Legend"), T("Список точек на экране с расстоянием до каждой.", "A list of the points on the screen with the distance to each."));
        Menu.ToggleRow(T("Показывать легенду", "Show legend"), null, l.Enable);
        var style = Menu.ChoiceRow(T("Вид", "Style"), null, "##legendStyle", Styles.LegendNames, Index(l.Type, Styles.LegendNames), l.Enable);
        if (style >= 0) l.Type = style;
        Menu.ToggleRow(T("Расстояние до точек", "Distance to points"), null, l.ShowDistance, l.Enable);
        Menu.SliderRow(T("Строк не больше", "Rows at most"), null, l.MaxRows, null, l.Enable);

        if (_showAll)
        {
            Menu.SliderRow(T("Позиция X", "Position X"), null, l.PositionX, v => $"{v}px", l.Enable);
            Menu.SliderRow(T("Позиция Y", "Position Y"), null, l.PositionY, v => $"{v}px", l.Enable);
            Menu.SliderRow(T("Межстрочный интервал", "Row spacing"), null, l.RowSpacing, v => v.ToString("0.0"), l.Enable);
            PageNote(T("Цвета текста, фона и рамки - в разделе 'Метки'.", "Text, background and frame colours are on the Markers page."));
        }

        MoreLink();
    }

    private void DrawAnimationPage()
    {
        var a = Settings.Animation;
        PageHeader(T("Анимация", "Animation"), T("Движение и эффекты: появление карты, пульсация, вспышки.", "Motion and effects: map fade-in, pulsing, flashes."));
        Menu.ToggleRow(T("Плавное появление контура", "Fade in the outline"), T("Контур проявляется при смене зоны.", "The outline fades in on zone change."), a.FadeInMap);
        Menu.ToggleRow(T("Кольцо сканирования", "Scan ring"), T("Расходящееся от персонажа кольцо при входе в зону.", "A ring expanding from the player on zone entry."), a.ScanRing);
        Menu.ToggleRow(T("Пульсация маркеров", "Pulsing markers"), null, a.PulsingMarkers);
        Menu.ToggleRow(T("Прорастание пути", "Path draw-in"), T("Новый путь плавно вырастает от персонажа.", "A new path grows from the player."), a.PathDrawIn);
        Menu.ToggleRow(T("Исчезновение точек", "Vanish burst"),
            T("Вспышка с осколками, когда точка пропадает (например, сундук открыт).", "A shatter effect when a point is gone (e.g. a chest opened)."), a.VanishBurst);

        if (_showAll)
        {
            Menu.SliderRow(T("Длительность появления", "Fade-in duration"), null, a.FadeInDuration, v => $"{v:0.0} {T("с", "s")}", a.FadeInMap);
            Menu.ToggleRow(T("Плавное открытие карты", "Fade on map open"), T("Слои радара проявляются при открытии карты.", "Radar layers fade in when the map opens."), a.MapOpenFade);
            Menu.ToggleRow(T("Дыхание контура", "Breathing outline"), T("Медленное изменение яркости контура.", "Slow brightness change of the outline."), a.BreathingOutline);
            Menu.ToggleRow(T("Покачивание маркеров", "Bobbing markers"), T("Маркеры слегка парят вверх-вниз.", "Markers float up and down."), a.MarkerBob);
            Menu.ToggleRow(T("Вращение маркеров", "Spinning markers"), null, a.MarkerSpin);
            Menu.ToggleRow(T("Вспышка при приближении", "Flash when near"),
                T("Маркер вспыхивает и пульсирует чаще, когда точка рядом.", "The marker flashes and pulses faster when close."), a.ProximityFlash);
            Menu.SliderRow(T("Дистанция приближения", "Near distance"), T("В клетках пути.", "In path cells."), a.ProximityDistance, null, a.ProximityFlash);
            Menu.ToggleRow(T("Дыхание путей", "Breathing paths"), T("Медленное изменение яркости линий.", "Slow brightness change of the lines."), a.PathBreathing);
            Menu.ToggleRow(T("Анимация легенды", "Legend animation"),
                T("Плавные числа расстояния и подсветка ближайшей точки.", "Rolling distances and a glow on the nearest point."), a.LegendAnimation);
        }

        MoreLink();
    }

    private void DrawLookPage()
    {
        PageHeader(T("Вид", "Look"), T("Цвета меню, где рисовать радар и подгонка под карту игры.", "Menu colours, where the radar draws and alignment with the game map."));
        var look = Menu.ChoiceRow(T("Цвета меню", "Menu colours"),
            T("Тема ExileApi: меню берёт фон, текст и акцент из текущей темы ExileApi. Тёмное золото: встроенный вид.",
                "ExileApi theme: the menu takes the background, text and accent colours of the current ExileApi theme. Dark gold: the built-in look."),
            "##menuLook", [T("Тема ExileApi", "ExileApi theme"), T("Тёмное золото", "Dark gold")], Settings.MenuFromTheme.Value ? 0 : 1);
        if (look >= 0) Settings.MenuFromTheme.Value = look == 0;

        var d = Settings.Display;
        Menu.ToggleRow(T("В мирных зонах", "In peaceful zones"), T("Города и убежище.", "Towns and the hideout."), d.RenderInPeacefulZones);
        Menu.ToggleRow(T("Поверх полноэкранных панелей", "Over fullscreen panels"), null, d.IgnoreFullscreenPanels);
        Menu.ToggleRow(T("Поверх больших панелей", "Over large panels"), null, d.IgnoreLargePanels);

        if (_showAll)
        {
            Menu.Heading(T("Подгонка под карту", "Map alignment"));
            Menu.SliderRow(T("Масштаб", "Scale"), T("Если контур не совпадает с картой игры.", "If the outline does not match the game map."), d.CustomScale, v => v.ToString("0.00"));
            Menu.SliderRow(T("Смещение X", "Offset X"), null, d.MapCenterOffsetX, v => $"{v}px");
            Menu.SliderRow(T("Смещение Y", "Offset Y"), null, d.MapCenterOffsetY, v => $"{v}px");
        }

        MoreLink();
    }

    #endregion
}
