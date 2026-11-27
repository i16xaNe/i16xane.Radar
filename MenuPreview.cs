using System;
using System.Collections.Generic;
using System.Linq;
using GameOffsets.Native;
using Hexa.NET.ImGui;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// The preview next to the settings: a small made-up level with the outline, two paths, markers with labels and the legend.
/// It is drawn by the same code as the overlay (the outline from the same texture builder, the rest through the canvas),
/// so every change in the settings shows at once and looks the way it will in the game.
/// </summary>
public partial class I16xaNeRadar
{
    private const int PreviewW = 150;
    private const int PreviewH = 96;
    private const string PreviewSuffix = "_preview";

    private readonly OutlineCache _previewOutlineCache = new();
    private int[][] _previewTerrain;
    private OutlineParams? _previewOutlineBuilt;
    private LegendEntry[] _previewLegend;
    private bool _previewLegendEnglish;
    private int _previewRounding = -1;
    private List<PathPoint> _previewSamplesA;
    private List<PathPoint> _previewSamplesB;

    // the two points of the made-up level, walked from the player's room
    private static readonly Vector2 PreviewPlayer = new(22, 64);
    private static readonly Vector2[] PreviewPathA = [PreviewPlayer, new(36, 57), new(50, 49), new(62, 41), new(88, 37), new(106, 34)];
    private static readonly Vector2[] PreviewPathB = [PreviewPlayer, new(36, 57), new(50, 49), new(62, 41), new(88, 37), new(104, 42), new(111, 54), new(113, 70), new(122, 80)];

    private void DrawMenuPreview(float height)
    {
        var dl = ImGui.GetWindowDrawList();
        var width = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorScreenPos();
        Menu.Spaced(dl, T("ПРЕДПРОСМОТР", "PREVIEW"), start + new Vector2(0, 4), Menu.TextDim);
        ImGui.SetCursorScreenPos(start + new Vector2(0, 42));

        PreviewCaption(T("На карте", "On the map"));
        DrawScenePreview(width);

        ImGui.Dummy(new Vector2(1, 10));
        PreviewCaption(T("Легенда", "Legend"));
        DrawLegendPreview();

        // hint box at the bottom, as in i16xaNe.UltimatumHelper
        var hint = T("Пример меняется сразу: выберите стиль контура, линии, подписи или легенды слева.",
            "The example changes at once: pick an outline, line, label or legend style on the left.");
        var lines = Menu.Wrap(hint, width - 32);
        var boxH = lines.Length * ImGui.GetTextLineHeightWithSpacing() + 30;
        var o = ImGui.GetWindowPos();
        var min = new Vector2(start.X - 4, MathF.Max(ImGui.GetCursorScreenPos().Y + 10, o.Y + height - boxH - 26));
        var max = new Vector2(start.X + width + 4, min.Y + boxH);
        Menu.DashedRect(dl, min, max, Menu.SegmentBorder);
        for (var i = 0; i < lines.Length; i++)
            dl.AddText(min + new Vector2(16, 15 + i * ImGui.GetTextLineHeightWithSpacing()), Menu.U32(Menu.TextDim), lines[i]);
    }

    private static void PreviewCaption(string text)
    {
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddText(pos, Menu.U32(Menu.TextDim), text);
        ImGui.SetCursorScreenPos(pos + new Vector2(0, ImGui.GetTextLineHeight() + 12));
        ImGui.Dummy(new Vector2(1, 1));
    }

    /// <summary>Draws through the canvas into this window; the overlay's screen clipping is lifted meanwhile.</summary>
    private void WithPreviewCanvas(Action draw)
    {
        var savedRect = _rect;
        _canvasOverride = new ImGuiCanvas(ImGui.GetWindowDrawList());
        _rect = new RectangleF(-100000, -100000, 200000, 200000);
        try
        {
            draw();
        }
        finally
        {
            _canvasOverride = null;
            _rect = savedRect;
        }
    }

    #region Scene

    private void DrawScenePreview(float width)
    {
        var scale = width / PreviewW;
        var size = new Vector2(width, MathF.Round(PreviewH * scale));
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        ImGui.Dummy(size);

        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, ToU32(new Color(8, 8, 7)));
        dl.PushClipRect(min, max, true);
        try
        {
            Vector2 ToScreen(Vector2 grid) => min + grid * scale;

            if (Settings.Outline.Enable) DrawPreviewOutline(dl, min, max);

            WithPreviewCanvas(() =>
            {
                var player = ToScreen(PreviewPlayer);
                DrawPreviewScanRing(player, width);
                var rounding = Settings.MapPaths.Rounding.Value;
                if (_previewRounding != rounding)
                {
                    _previewRounding = rounding;
                    _previewSamplesA = SamplePreviewPath(PreviewPathA, rounding);
                    _previewSamplesB = SamplePreviewPath(PreviewPathB, rounding);
                }

                DrawPreviewPath(_previewSamplesA, ToScreen, Palette[2]);
                DrawPreviewPath(_previewSamplesB, ToScreen, Palette[3]);
                Canvas.DrawCircleFilled(player, 6, new Color(255, 245, 220, 60), 16);
                Canvas.DrawCircleFilled(player, 3.5f, new Color(255, 245, 220), 12);
                DrawPreviewMarker(ToScreen(PreviewPathA[^1]), Palette[2], T("Туда", "Exit"), _previewSamplesA[0].FromEnd, 0.1f);
                DrawPreviewMarker(ToScreen(PreviewPathB[^1]), Palette[3], T("Сундук", "Chest"), _previewSamplesB[0].FromEnd, 0.6f);
            });
        }
        finally
        {
            dl.PopClipRect();
        }

        dl.AddRect(min, max, Menu.U32(Menu.SegmentBorder));
    }

    /// <summary>The outline of the made-up level from the same texture builder and layer tints as the map.</summary>
    private void DrawPreviewOutline(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        var o = Settings.Outline;
        var p = new OutlineParams(Styles.Get<OutlineStyle>(o.Type, Styles.OutlineNames), o.EdgeThickness.Value, o.GlowRadius.Value, o.InnerShade.Value, false, 4096);
        if (_previewOutlineBuilt != p)
        {
            // a few thousand cells: quick enough to rebuild right here when the style changes
            _previewTerrain ??= BuildPreviewTerrain();
            UploadTextures(BuildOutlineTextures(_previewOutlineCache, _previewTerrain, null, new Vector2i(PreviewW, PreviewH), p, PreviewSuffix));
            _previewOutlineBuilt = p;
        }

        var alpha = Settings.Animation.BreathingOutline ? 0.85f + 0.15f * Anim.Wave(4f) : 1f;
        DrawOutlineLayers(alpha, (texture, tint, offset) =>
        {
            var name = texture + PreviewSuffix;
            if (tint.A == 0 || !Graphics.HasImage(name)) return;
            dl.AddImage(Menu.Texture(Graphics.GetTextureId(name)), min + offset, max + offset, Vector2.Zero, Vector2.One, ToU32(tint));
        });
    }

    /// <summary>Four rooms joined by corridors, with slightly wavy walls so the outline looks like a real level.</summary>
    private static int[][] BuildPreviewTerrain()
    {
        var terrain = new int[PreviewH][];
        for (var y = 0; y < PreviewH; y++)
        {
            terrain[y] = new int[PreviewW];
            for (var x = 0; x < PreviewW; x++)
                terrain[y][x] = PreviewWalkable(x, y) ? 5 : 0;
        }

        return terrain;
    }

    private static bool PreviewWalkable(int x, int y)
    {
        var wobble = 1.4f * MathF.Sin(x * 0.45f) * MathF.Cos(y * 0.38f);

        bool Room(float cx, float cy, float rx, float ry)
        {
            var dx = (x - cx) / (rx + wobble);
            var dy = (y - cy) / (ry + wobble);
            return dx * dx + dy * dy <= 1;
        }

        bool Corridor(float ax, float ay, float bx, float by, float radius)
        {
            var a = new Vector2(ax, ay);
            var ab = new Vector2(bx, by) - a;
            var t = Math.Clamp(Vector2.Dot(new Vector2(x, y) - a, ab) / ab.LengthSquared(), 0, 1);
            return Vector2.Distance(new Vector2(x, y), a + ab * t) <= radius + wobble * 0.5f;
        }

        return Room(24, 62, 18, 15) || Room(106, 34, 22, 16) || Room(120, 80, 24, 11) || Room(26, 17, 14, 9) ||
               Corridor(36, 57, 62, 41, 4.5f) || Corridor(62, 41, 90, 37, 4.5f) || Corridor(108, 46, 113, 72, 4) || Corridor(22, 48, 24, 24, 4);
    }

    private static float PathLength(Vector2[] path)
    {
        var length = 0f;
        for (var i = 1; i < path.Length; i++) length += Vector2.Distance(path[i - 1], path[i]);
        return length;
    }

    private void DrawPreviewScanRing(Vector2 player, float width)
    {
        if (!Settings.Animation.ScanRing) return;
        var t = Anim.Now % 5f / 1.8f;
        if (t >= 1) return;
        var color = Settings.Outline.EdgeColor.Value;
        var radius = Anim.EaseOutCubic(t) * width * 0.75f;
        var fade = (1 - t) * 0.7f;
        Canvas.DrawCircle(player, radius, color.WithAlpha(fade), 2f, 64);
        Canvas.DrawCircle(player, radius * 0.88f, color.WithAlpha(fade * 0.3f), 1f, 64);
    }

    private static List<PathPoint> SamplePreviewPath(Vector2[] corners, int rounding)
    {
        var total = PathLength(corners);
        var samples = new List<PathPoint>((int)total + corners.Length);
        var walked = 0f;
        for (var i = 1; i < corners.Length; i++)
        {
            var a = corners[i - 1];
            var b = corners[i];
            var length = Vector2.Distance(a, b);
            for (var d = 0f; d < length; d += 1f)
                samples.Add(new PathPoint(Vector2.Lerp(a, b, d / length), total - walked - d));
            walked += length;
        }

        samples.Add(new PathPoint(corners[^1], 0));
        return RoundCorners(samples, rounding);
    }

    /// <summary>A map path with spacing and fade adjusted for the preview scale.</summary>
    private void DrawPreviewPath(List<PathPoint> samples, Func<Vector2, Vector2> toScreen, Color color)
    {
        var s = Settings.MapPaths;
        if (!s.Enable) return;

        const float previewScale = 0.35f;
        var screen = samples.Select(x => toScreen(x.Grid)).ToArray();

        var breathing = Settings.Animation.PathBreathing ? 0.75f + 0.25f * Anim.Wave(2.8f, color.R / 255f) : 1f;
        var look = new PathLook(
            Styles.Get<PathLineStyle>(s.Line, Styles.LineNames),
            Styles.Get<PathFlowStyle>(s.Flow, Styles.FlowNames),
            s.Thickness.Value, s.Opacity.Value * breathing, s.DarkUnderlay.Value, MathF.Max(4f, s.FlowSpacing.Value * previewScale), 7f);
        var nearLength = s.NearFade.Value * previewScale;
        var start = samples[0].FromEnd;
        DrawStyledPath(samples, screen, color, look, nearLength > 0.01f ? d => NearFade(start - d, nearLength) : null);
    }

    private void DrawPreviewMarker(Vector2 pos, Color color, string label, float distance, float phase)
    {
        var m = Settings.Markers;
        if (!m.Enable) return;
        var anim = Settings.Animation;
        if (anim.MarkerBob) pos.Y -= 2.5f * MathF.Sin((Anim.Now / 1.8f + phase) * MathF.Tau);
        var angle = anim.MarkerSpin ? Anim.Now * 0.9f + phase * MathF.Tau : 0f;
        DrawMarker(pos, color, 1f, phase, 1f, angle, false, float.PositiveInfinity);
        if (m.ShowLabels) DrawLabel(label, pos, color, 1f, (int)distance);
    }

    #endregion

    #region Legend

    private void DrawLegendPreview()
    {
        if (!Settings.Legend.Enable)
        {
            ImGui.GetWindowDrawList().AddText(ImGui.GetCursorScreenPos(), Menu.U32(Menu.TextDim), T("Легенда выключена.", "The legend is off."));
            ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight()));
            return;
        }

        if (_previewLegend == null || _previewLegendEnglish != Loc.En)
        {
            _previewLegendEnglish = Loc.En;
            _previewLegend =
            [
                PreviewEntry(T("Туда", "Exit"), Palette[2], 42),
                PreviewEntry(T("Сундук", "Chest"), Palette[3], 71),
                PreviewEntry(T("Путевая точка", "Waypoint"), Palette[0], 118),
            ];
        }

        var count = Math.Clamp(Settings.Legend.MaxRows.Value, 1, _previewLegend.Length);
        var origin = ImGui.GetCursorScreenPos() + new Vector2(1, 2);
        var size = Vector2.Zero;
        WithPreviewCanvas(() => size = DrawLegendPanel(_previewLegend, count, origin, ImGui.GetIO().DeltaTime));
        ImGui.Dummy(size + new Vector2(2, 6));
    }

    private static LegendEntry PreviewEntry(string name, Color color, int distance) =>
        new(new RouteState { Color = () => color, CreatedAt = 0 }, name, distance);

    #endregion
}
