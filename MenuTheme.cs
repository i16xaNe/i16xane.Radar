using System;
using System.Linq;
using System.Numerics;
using ExileCore.Shared.Nodes;
using Hexa.NET.ImGui;

namespace I16xaNeRadar;

/// <summary>
/// Settings look: palette, the native ImGui colours to match it, and the custom widgets
/// (toggle switch, segmented buttons, slider, setting rows, small-caps titles).
/// The palette comes from the current ExileApi theme (ImGui style colours) or is the built-in dark-and-gold one.
/// </summary>
internal static class Menu
{
    // ---------------- palette (set by PushTheme every frame) ----------------

    public static Vector4 Bg, SidebarBg, PreviewBg, Frame, Separator;
    public static Vector4 Gold, GoldDim, GoldHover;           // accent: gold in the built-in look, the theme accent otherwise
    public static Vector4 Text, TextDim, TextSoft;
    public static Vector4 ActiveBg, SegmentBg, SegmentHoverBg, SegmentOnBg, SegmentBorder;
    public static Vector4 Knob, Track, ToggleOff, Mark;

    public static Vector4 Rgb(int r, int g, int b, int a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);
    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    public static Vector4 Alpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    /// <summary>Opaque mix of two colours (t = 0 -> a, 1 -> b).</summary>
    public static Vector4 Mix(Vector4 a, Vector4 b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, 1f);

    private static float Saturation(Vector4 c)
    {
        var max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        var min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        return max <= 0.001f ? 0 : (max - min) / max;
    }

    private static float Luma(Vector4 c) => 0.299f * c.X + 0.587f * c.Y + 0.114f * c.Z;

    /// <summary>The built-in dark-and-gold palette.</summary>
    private static void LoadGold()
    {
        Bg = Rgb(15, 14, 12);
        SidebarBg = Rgb(18, 17, 15);
        PreviewBg = Rgb(22, 20, 17);
        Frame = Rgb(58, 47, 30);
        Separator = Rgb(40, 35, 27);
        Gold = Rgb(224, 178, 82);
        GoldDim = Rgb(120, 94, 48);
        GoldHover = Rgb(240, 200, 110);
        Text = Rgb(216, 210, 196);
        TextDim = Rgb(140, 133, 122);
        TextSoft = Rgb(196, 189, 176);
        ActiveBg = Rgb(32, 26, 18);
        SegmentBg = Rgb(20, 18, 15);
        SegmentHoverBg = Rgb(28, 25, 20);
        SegmentOnBg = Rgb(43, 33, 18);
        SegmentBorder = Rgb(74, 64, 48);
        Knob = Rgb(26, 21, 16);
        Track = Rgb(58, 50, 38);
        ToggleOff = Rgb(36, 32, 26);
        Mark = Rgb(88, 72, 44);
    }

    /// <summary>
    /// Palette from the ExileApi theme: window background, text colours, and as accent the most saturated of the
    /// theme's check mark / slider / active button / header / tab colours.
    /// </summary>
    private static void LoadFromStyle()
    {
        // the style colours are a span in Hexa.NET.ImGui: read them each time instead of holding it in a lambda
        static Vector4 C(ImGuiCol col) => ImGui.GetStyle().Colors[(int)col];

        var window = C(ImGuiCol.WindowBg);
        Bg = Mix(Rgb(8, 8, 8), window, MathF.Max(window.W, 0.85f));
        Text = Alpha(C(ImGuiCol.Text), 1f);
        TextDim = Mix(Bg, C(ImGuiCol.TextDisabled), MathF.Max(C(ImGuiCol.TextDisabled).W, 0.8f));
        TextSoft = Mix(Text, Bg, 0.12f);

        ImGuiCol[] candidates = [ImGuiCol.CheckMark, ImGuiCol.SliderGrab, ImGuiCol.ButtonActive, ImGuiCol.HeaderActive, ImGuiCol.TabSelected, ImGuiCol.ButtonHovered];
        var accent = candidates.Select(C).OrderByDescending(Saturation).First();
        accent = Alpha(accent, 1f);
        // keep the accent readable on the background
        if (MathF.Abs(Luma(accent) - Luma(Bg)) < 0.3f) accent = Luma(Bg) < 0.5f ? Mix(accent, Rgb(255, 255, 255), 0.35f) : Mix(accent, Rgb(0, 0, 0), 0.35f);

        Gold = accent;
        GoldHover = Mix(accent, Rgb(255, 255, 255), 0.2f);
        GoldDim = Mix(Bg, accent, 0.5f);
        SidebarBg = Mix(Bg, Text, 0.025f);
        PreviewBg = Mix(Bg, Text, 0.045f);
        Frame = Mix(Bg, accent, 0.3f);
        Separator = Mix(Bg, Text, 0.1f);
        ActiveBg = Mix(Bg, accent, 0.13f);
        var frameBg = C(ImGuiCol.FrameBg);
        SegmentBg = Mix(Bg, frameBg, MathF.Max(frameBg.W, 0.5f));
        SegmentHoverBg = Mix(SegmentBg, accent, 0.08f);
        SegmentOnBg = Mix(Bg, accent, 0.2f);
        SegmentBorder = Mix(Bg, Text, 0.22f);
        Knob = Bg;
        Track = Mix(Bg, Text, 0.18f);
        ToggleOff = Mix(Bg, Text, 0.08f);
        Mark = Mix(Bg, accent, 0.4f);
    }

    // ---------------- native widgets in the same colours ----------------

    /// <summary>Native ImGui colours for the built-in look; with the theme look only the child background is cleared.</summary>
    private static (ImGuiCol, Vector4)[] GoldColours() =>
    [
        (ImGuiCol.Text, Text), (ImGuiCol.TextDisabled, TextDim),
        (ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0)), (ImGuiCol.PopupBg, Rgb(18, 17, 15, 250)),
        (ImGuiCol.Border, SegmentBorder), (ImGuiCol.FrameBg, SegmentBg), (ImGuiCol.FrameBgHovered, Rgb(30, 26, 20)),
        (ImGuiCol.FrameBgActive, SegmentOnBg), (ImGuiCol.Button, Rgb(30, 26, 20)), (ImGuiCol.ButtonHovered, SegmentOnBg),
        (ImGuiCol.ButtonActive, Rgb(60, 46, 24)), (ImGuiCol.Header, SegmentOnBg), (ImGuiCol.HeaderHovered, Rgb(52, 40, 22)),
        (ImGuiCol.HeaderActive, Rgb(60, 46, 24)), (ImGuiCol.CheckMark, Gold), (ImGuiCol.SliderGrab, Gold),
        (ImGuiCol.SliderGrabActive, GoldHover), (ImGuiCol.TableHeaderBg, Rgb(24, 21, 17)),
        (ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0)), (ImGuiCol.TableRowBgAlt, Rgb(255, 240, 210, 8)),
        (ImGuiCol.TableBorderLight, Separator), (ImGuiCol.TableBorderStrong, Frame),
        (ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0)), (ImGuiCol.ScrollbarGrab, Track),
        (ImGuiCol.ScrollbarGrabHovered, GoldDim), (ImGuiCol.ScrollbarGrabActive, Gold),
        (ImGuiCol.TextSelectedBg, Rgb(224, 178, 82, 90)), (ImGuiCol.ModalWindowDimBg, Rgb(0, 0, 0, 150)),
        (ImGuiCol.TitleBgActive, SegmentOnBg), (ImGuiCol.TitleBg, SegmentBg),
    ];

    private static int _pushedColours;

    /// <param name="fromTheme">true: colours from the ExileApi theme; false: the built-in dark-and-gold look.</param>
    public static void PushTheme(bool fromTheme)
    {
        (ImGuiCol, Vector4)[] colours;
        if (fromTheme)
        {
            LoadFromStyle();
            colours = [(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0))];
        }
        else
        {
            LoadGold();
            colours = GoldColours();
        }
        foreach (var (col, value) in colours) ImGui.PushStyleColor(col, value);
        _pushedColours = colours.Length;
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 2f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 2f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
    }

    public static void PopTheme()
    {
        ImGui.PopStyleVar(4);
        ImGui.PopStyleColor(_pushedColours);
    }

    // ---------------- text ----------------

    /// <summary>Text at a scale of the current font; <paramref name="bold"/> draws it twice, half a pixel apart.</summary>
    public static void Text2(ImDrawListPtr dl, string text, Vector2 pos, float scale, Vector4 color, bool bold = false)
    {
        // the draw list writes in the current font at its current size: push the size, draw, restore
        ImGui.PushFont(ImGui.GetFont(), ImGui.GetFontSize() * scale);
        dl.AddText(pos, U32(color), text);
        if (bold) dl.AddText(pos + new Vector2(0.6f, 0), U32(color), text);
        ImGui.PopFont();
    }

    /// <summary>ExileApi hands out textures as plain ids; Hexa.NET.ImGui draws them through an <see cref="ImTextureRef"/>.</summary>
    public static ImTextureRef Texture(nint id) => new() { TexID = id };

    public static Vector2 Measure(string text, float scale = 1f) => ImGui.CalcTextSize(text) * scale;

    /// <summary>Small caps: capitals at full size, the rest as smaller capitals on the same baseline. Returns the width.</summary>
    public static float SmallCaps(ImDrawListPtr dl, string text, Vector2 pos, float scale, Vector4 color)
    {
        var x = pos.X;
        var full = scale;
        var small = scale * 0.78f;
        var fullH = Measure("A", full).Y;
        foreach (var ch in text)
        {
            var isSmall = char.IsLower(ch);
            var s = isSmall ? small : full;
            var glyph = char.ToUpperInvariant(ch).ToString();
            var h = Measure("A", s).Y;
            Text2(dl, glyph, new Vector2(x, pos.Y + (fullH - h) * 0.8f), s, color, true);
            x += Measure(glyph, s).X + scale * 0.6f;
        }
        return x - pos.X;
    }

    /// <summary>Letter-spaced caption, e.g. "PREVIEW".</summary>
    public static void Spaced(ImDrawListPtr dl, string text, Vector2 pos, Vector4 color, float spacing = 2.5f)
    {
        var x = pos.X;
        foreach (var ch in text)
        {
            var s = ch.ToString();
            dl.AddText(new Vector2(x, pos.Y), U32(color), s);
            x += ImGui.CalcTextSize(s).X + spacing;
        }
    }

    /// <summary>Wraps text to the width; returns the lines.</summary>
    public static string[] Wrap(string text, float width)
    {
        var lines = new System.Collections.Generic.List<string>();
        foreach (var paragraph in (text ?? "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : $"{line} {word}";
                if (line.Length > 0 && ImGui.CalcTextSize(candidate).X > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return lines.ToArray();
    }

    /// <summary>Small filled triangle pointing up / right / left (the font has no arrow glyphs).</summary>
    public static void Arrow(ImDrawListPtr dl, Vector2 c, float size, Vector4 color, char dir)
    {
        var h = size / 2;
        var col = U32(color);
        switch (dir)
        {
            case 'u': dl.AddTriangleFilled(new Vector2(c.X - h, c.Y + h * 0.8f), new Vector2(c.X + h, c.Y + h * 0.8f), new Vector2(c.X, c.Y - h), col); break;
            case 'l': dl.AddTriangleFilled(new Vector2(c.X + h * 0.8f, c.Y - h), new Vector2(c.X + h * 0.8f, c.Y + h), new Vector2(c.X - h, c.Y), col); break;
            default: dl.AddTriangleFilled(new Vector2(c.X - h * 0.8f, c.Y - h), new Vector2(c.X - h * 0.8f, c.Y + h), new Vector2(c.X + h, c.Y), col); break;
        }
    }

    public static void Diamond(ImDrawListPtr dl, Vector2 c, float r, Vector4 color) =>
        dl.AddQuadFilled(new Vector2(c.X, c.Y - r), new Vector2(c.X + r, c.Y), new Vector2(c.X, c.Y + r), new Vector2(c.X - r, c.Y), U32(color));

    public static void DashedRect(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4 color, float dash = 5f, float gap = 4f)
    {
        var col = U32(color);
        void Dashes(Vector2 a, Vector2 b)
        {
            var len = Vector2.Distance(a, b);
            var dir = (b - a) / len;
            for (var t = 0f; t < len; t += dash + gap) dl.AddLine(a + dir * t, a + dir * MathF.Min(t + dash, len), col, 1f);
        }
        Dashes(min, new Vector2(max.X, min.Y));
        Dashes(new Vector2(max.X, min.Y), max);
        Dashes(max, new Vector2(min.X, max.Y));
        Dashes(new Vector2(min.X, max.Y), min);
    }

    // ---------------- controls (drawn at the cursor) ----------------

    public const float ControlHeight = 34f;
    public static readonly Vector2 ToggleSize = new(52, 28);

    /// <summary>Pill switch: gold with a dark knob on the right when on.</summary>
    public static bool Toggle(string id, ToggleNode node)
    {
        var v = node.Value;
        if (!Toggle(id, ref v)) return false;
        node.Value = v;
        return true;
    }

    public static bool Toggle(string id, ref bool value)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, ToggleSize);
        var hovered = ImGui.IsItemHovered();
        if (clicked) value = !value;

        var dl = ImGui.GetWindowDrawList();
        var max = pos + ToggleSize;
        var r = ToggleSize.Y / 2;
        if (value)
        {
            dl.AddRectFilled(pos, max, U32(hovered ? GoldHover : Gold), r);
            dl.AddCircleFilled(new Vector2(max.X - r, pos.Y + r), r - 4, U32(Knob), 24);
        }
        else
        {
            dl.AddRectFilled(pos, max, U32(ToggleOff), r);
            dl.AddRect(pos, max, U32(hovered ? GoldDim : SegmentBorder), r, 1f);
            dl.AddCircleFilled(new Vector2(pos.X + r, pos.Y + r), r - 5, U32(TextDim), 24);
        }
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    private const float SegmentPad = 20f, SegmentGap = 6f;

    public static float SegmentedWidth(string[] items) =>
        items.Sum(i => ImGui.CalcTextSize(i).X + SegmentPad * 2) + SegmentGap * (items.Length - 1);

    /// <summary>Row of framed buttons, the selected one gold. Returns the clicked index, or -1.</summary>
    public static int Segmented(string id, string[] items, int selected)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var clicked = -1;
        for (var i = 0; i < items.Length; i++)
        {
            var w = ImGui.CalcTextSize(items[i]).X + SegmentPad * 2;
            ImGui.SetCursorScreenPos(pos);
            if (ImGui.InvisibleButton($"{id}.{i}", new Vector2(w, ControlHeight))) clicked = i;
            var hovered = ImGui.IsItemHovered();
            var on = i == selected;
            var max = pos + new Vector2(w, ControlHeight);
            dl.AddRectFilled(pos, max, U32(on ? SegmentOnBg : hovered ? SegmentHoverBg : SegmentBg), 2f);
            dl.AddRect(pos, max, U32(on ? Gold : hovered ? GoldDim : SegmentBorder), 2f, on ? 1.5f : 1f);
            var ts = ImGui.CalcTextSize(items[i]);
            dl.AddText(pos + new Vector2((w - ts.X) / 2, (ControlHeight - ts.Y) / 2), U32(on ? Gold : Text), items[i]);
            if (hovered && !on) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            pos.X += w + SegmentGap;
        }
        return clicked;
    }

    public const float SliderWidth = 260f;

    /// <summary>Gold track with a round knob and the value on the left.</summary>
    public static bool Slider(string id, RangeNode<int> node, Func<int, string> format = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(SliderWidth, ControlHeight);
        ImGui.InvisibleButton(id, size);
        var active = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();

        const float labelW = 58f;
        var left = pos.X + labelW;
        var right = pos.X + size.X - 10;
        var cy = pos.Y + size.Y / 2;
        var changed = false;
        if (active)
        {
            var t = Math.Clamp((ImGui.GetMousePos().X - left) / (right - left), 0f, 1f);
            var v = (int)MathF.Round(node.Min + t * (node.Max - node.Min));
            if (v != node.Value)
            {
                node.Value = v;
                changed = true;
            }
        }

        var dl = ImGui.GetWindowDrawList();
        var frac = node.Max == node.Min ? 0f : (node.Value - node.Min) / (float)(node.Max - node.Min);
        var knobX = left + (right - left) * frac;
        dl.AddLine(new Vector2(left, cy), new Vector2(right, cy), U32(Track), 4f);
        dl.AddLine(new Vector2(left, cy), new Vector2(knobX, cy), U32(Gold), 4f);
        dl.AddCircleFilled(new Vector2(knobX, cy), active || hovered ? 9f : 8f, U32(Gold), 24);
        dl.AddCircleFilled(new Vector2(knobX, cy), 3f, U32(Knob), 12);

        var text = format?.Invoke(node.Value) ?? node.Value.ToString();
        var ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(pos.X + labelW - 12 - ts.X, cy - ts.Y / 2), U32(active ? Gold : Text), text);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return changed;
    }

    /// <summary>Colour swatch that opens the picker.</summary>
    public static void Swatch(string id, ColorNode node)
    {
        var c = node.Value;
        var v = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(9, 9));
        if (ImGui.ColorEdit4(id, ref v, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.AlphaBar))
            node.Value = new SharpDX.Color(ToByte(v.X), ToByte(v.Y), ToByte(v.Z), ToByte(v.W));
        ImGui.PopStyleVar();
    }

    private static byte ToByte(float channel) => (byte)Math.Clamp(MathF.Round(channel * 255f), 0f, 255f);

    // ---------------- rows ----------------

    public const float RowHeight = 58f;

    /// <summary>
    /// One setting: label on the left (hover it for <paramref name="help"/>), the control right-aligned,
    /// a thin line under it. <paramref name="control"/> draws at the cursor.
    /// </summary>
    public static void Row(string label, string help, Vector2 controlSize, Action control, bool enabled = true)
    {
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;

        var ts = ImGui.CalcTextSize(label);
        var labelPos = new Vector2(start.X, start.Y + (RowHeight - ts.Y) / 2);
        Text2(dl, label, labelPos, 1.08f, enabled ? Text : TextDim);
        if (!string.IsNullOrEmpty(help))
        {
            var lw = Measure(label, 1.08f).X;
            var c = new Vector2(labelPos.X + lw + 13, start.Y + RowHeight / 2);
            dl.AddCircle(c, 7f, U32(GoldDim), 16, 1f);
            var q = ImGui.CalcTextSize("?") * 0.85f;
            Text2(dl, "?", c - q / 2, 0.85f, GoldDim);
            if (ImGui.IsMouseHoveringRect(labelPos, new Vector2(c.X + 8, labelPos.Y + ts.Y + 2))) Tip(help);
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X + w - controlSize.X, start.Y + (RowHeight - controlSize.Y) / 2));
        if (!enabled) ImGui.BeginDisabled();
        control();
        if (!enabled) ImGui.EndDisabled();

        dl.AddLine(new Vector2(start.X, start.Y + RowHeight), new Vector2(start.X + w, start.Y + RowHeight), U32(Separator), 1f);
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + RowHeight + 1));
        ImGui.Dummy(new Vector2(w, 1));
    }

    // the rows return true when the value was changed in this frame

    public static bool ToggleRow(string label, string help, ToggleNode node, bool enabled = true)
    {
        var changed = false;
        Row(label, help, ToggleSize, () => changed = Toggle($"##t{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node)}", node), enabled);
        return changed;
    }

    public static bool SliderRow(string label, string help, RangeNode<int> node, Func<int, string> format = null, bool enabled = true)
    {
        var changed = false;
        Row(label, help, new Vector2(SliderWidth, ControlHeight),
            () => changed = Slider($"##s{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node)}", node, format), enabled);
        return changed;
    }

    /// <summary>Segmented row; returns the clicked index or -1.</summary>
    public static int SegmentedRow(string label, string help, string id, string[] items, int selected, bool enabled = true)
    {
        var clicked = -1;
        Row(label, help, new Vector2(SegmentedWidth(items), ControlHeight), () => clicked = Segmented(id, items, selected), enabled);
        return clicked;
    }

    public static void Tip(string text)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    // ---------------- rows only the radar needs ----------------

    /// <summary>The same slider for a fractional value.</summary>
    public static bool Slider(string id, RangeNode<float> node, Func<float, string> format = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(SliderWidth, ControlHeight);
        ImGui.InvisibleButton(id, size);
        var active = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();

        const float labelW = 58f;
        var left = pos.X + labelW;
        var right = pos.X + size.X - 10;
        var cy = pos.Y + size.Y / 2;
        var changed = false;
        if (active)
        {
            var t = Math.Clamp((ImGui.GetMousePos().X - left) / (right - left), 0f, 1f);
            var v = node.Min + t * (node.Max - node.Min);
            if (MathF.Abs(v - node.Value) > 1e-4f)
            {
                node.Value = v;
                changed = true;
            }
        }

        var dl = ImGui.GetWindowDrawList();
        var frac = node.Max <= node.Min ? 0f : Math.Clamp((node.Value - node.Min) / (node.Max - node.Min), 0f, 1f);
        var knobX = left + (right - left) * frac;
        dl.AddLine(new Vector2(left, cy), new Vector2(right, cy), U32(Track), 4f);
        dl.AddLine(new Vector2(left, cy), new Vector2(knobX, cy), U32(Gold), 4f);
        dl.AddCircleFilled(new Vector2(knobX, cy), active || hovered ? 9f : 8f, U32(Gold), 24);
        dl.AddCircleFilled(new Vector2(knobX, cy), 3f, U32(Knob), 12);

        var text = format?.Invoke(node.Value) ?? node.Value.ToString("0.##");
        var ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(pos.X + labelW - 12 - ts.X, cy - ts.Y / 2), U32(active ? Gold : Text), text);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return changed;
    }

    public static bool SliderRow(string label, string help, RangeNode<float> node, Func<float, string> format = null, bool enabled = true)
    {
        var changed = false;
        Row(label, help, new Vector2(SliderWidth, ControlHeight),
            () => changed = Slider($"##f{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node)}", node, format), enabled);
        return changed;
    }

    public static void SwatchRow(string label, string help, string id, ColorNode node, bool enabled = true) =>
        Row(label, help, new Vector2(36, 36), () => Swatch(id, node), enabled);

    /// <summary>
    /// A segmented row that fits: on one line with the label when there is room, otherwise the label on top and the
    /// buttons below, wrapping onto as many lines as needed. Returns the clicked index or -1.
    /// </summary>
    public static int ChoiceRow(string label, string help, string id, string[] items, int selected, bool enabled = true)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var labelWidth = Measure(label, 1.08f).X + (string.IsNullOrEmpty(help) ? 0 : 30) + 28;
        if (SegmentedWidth(items) <= avail - labelWidth) return SegmentedRow(label, help, id, items, selected, enabled);

        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var labelPos = new Vector2(start.X, start.Y + 16);
        Text2(dl, label, labelPos, 1.08f, enabled ? Text : TextDim);
        if (!string.IsNullOrEmpty(help))
        {
            var lw = Measure(label, 1.08f).X;
            var ts = ImGui.CalcTextSize(label);
            var c = new Vector2(labelPos.X + lw + 13, labelPos.Y + ts.Y / 2);
            dl.AddCircle(c, 7f, U32(GoldDim), 16, 1f);
            var q = ImGui.CalcTextSize("?") * 0.85f;
            Text2(dl, "?", c - q / 2, 0.85f, GoldDim);
            if (ImGui.IsMouseHoveringRect(labelPos, new Vector2(c.X + 8, labelPos.Y + ts.Y + 2))) Tip(help);
        }

        if (!enabled) ImGui.BeginDisabled();
        var clicked = -1;
        var x = start.X;
        var y = labelPos.Y + ImGui.GetTextLineHeight() + 14;
        for (var i = 0; i < items.Length; i++)
        {
            var w = ImGui.CalcTextSize(items[i]).X + SegmentPad * 2;
            if (x > start.X && x + w > start.X + avail)
            {
                x = start.X;
                y += ControlHeight + SegmentGap;
            }

            var pos = new Vector2(x, y);
            ImGui.SetCursorScreenPos(pos);
            if (ImGui.InvisibleButton($"{id}.{i}", new Vector2(w, ControlHeight))) clicked = i;
            var hovered = ImGui.IsItemHovered();
            var on = i == selected;
            var max = pos + new Vector2(w, ControlHeight);
            dl.AddRectFilled(pos, max, U32(on ? SegmentOnBg : hovered ? SegmentHoverBg : SegmentBg), 2f);
            dl.AddRect(pos, max, U32(on ? Gold : hovered ? GoldDim : SegmentBorder), 2f, on ? 1.5f : 1f);
            var size = ImGui.CalcTextSize(items[i]);
            dl.AddText(pos + new Vector2((w - size.X) / 2, (ControlHeight - size.Y) / 2), U32(on ? Gold : Text), items[i]);
            if (hovered && !on) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            x += w + SegmentGap;
        }

        if (!enabled) ImGui.EndDisabled();
        var bottom = y + ControlHeight + 14;
        dl.AddLine(new Vector2(start.X, bottom), new Vector2(start.X + avail, bottom), U32(Separator), 1f);
        ImGui.SetCursorScreenPos(new Vector2(start.X, bottom + 1));
        ImGui.Dummy(new Vector2(avail, 1));
        return clicked == selected ? -1 : clicked;
    }

    /// <summary>A small heading inside a page, for lists: dim text and a line.</summary>
    public static void Heading(string text)
    {
        var dl = ImGui.GetWindowDrawList();
        ImGui.Dummy(new Vector2(1, 10));
        var pos = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        Spaced(dl, text.ToUpperInvariant(), pos, TextDim, 1.5f);
        var h = ImGui.GetTextLineHeight();
        dl.AddLine(new Vector2(pos.X, pos.Y + h + 6), new Vector2(pos.X + w, pos.Y + h + 6), U32(Separator), 1f);
        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + h + 12));
        ImGui.Dummy(new Vector2(1, 1));
    }
}
