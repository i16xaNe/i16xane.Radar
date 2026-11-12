using System;
using ExileCore;
using ImGuiNET;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// The drawing calls markers, labels, paths and the legend are made of. Normally they go to the HUD overlay;
/// while the menu preview draws, the same code draws into the menu window, so the preview is the real thing.
/// </summary>
internal abstract class Canvas
{
    public abstract void DrawLine(Vector2 a, Vector2 b, float width, Color color);
    public abstract void DrawLine(Vector2 a, Vector2 b, float width, Color colorA, Color colorB);
    public abstract void DrawPolyLine(Vector2[] points, Color color, float width, ImDrawFlags flags = ImDrawFlags.None);
    public abstract void DrawCircle(Vector2 center, float radius, Color color, float thickness, int segments);
    public abstract void DrawCircleFilled(Vector2 center, float radius, Color color, int segments);
    public abstract void DrawConvexPolyFilled(Vector2[] points, Color color);
    public abstract void DrawBox(Vector2 a, Vector2 b, Color color, float rounding = 0);
    public abstract void DrawFrame(Vector2 a, Vector2 b, Color color, int thickness);
    public abstract void DrawFrame(Vector2 a, Vector2 b, Color color, float rounding, int thickness, int flags);
    public abstract void DrawRectFilledMultiColor(Vector2 a, Vector2 b, Color topLeft, Color topRight, Color bottomRight, Color bottomLeft);
    public abstract void DrawText(string text, Vector2 position, Color color);
    public abstract Vector2 MeasureText(string text);
}

/// <summary>The HUD overlay.</summary>
internal sealed class GraphicsCanvas(Graphics graphics) : Canvas
{
    public override void DrawLine(Vector2 a, Vector2 b, float width, Color color) => graphics.DrawLine(a, b, width, color);
    public override void DrawLine(Vector2 a, Vector2 b, float width, Color colorA, Color colorB) => graphics.DrawLine(a, b, width, colorA, colorB);
    public override void DrawPolyLine(Vector2[] points, Color color, float width, ImDrawFlags flags = ImDrawFlags.None) => graphics.DrawPolyLine(points, color, width, flags);
    public override void DrawCircle(Vector2 center, float radius, Color color, float thickness, int segments) => graphics.DrawCircle(center, radius, color, thickness, segments);
    public override void DrawCircleFilled(Vector2 center, float radius, Color color, int segments) => graphics.DrawCircleFilled(center, radius, color, segments);
    public override void DrawConvexPolyFilled(Vector2[] points, Color color) => graphics.DrawConvexPolyFilled(points, color);
    public override void DrawBox(Vector2 a, Vector2 b, Color color, float rounding = 0) => graphics.DrawBox(a, b, color, rounding);
    public override void DrawFrame(Vector2 a, Vector2 b, Color color, int thickness) => graphics.DrawFrame(a, b, color, thickness);

    public override void DrawFrame(Vector2 a, Vector2 b, Color color, float rounding, int thickness, int flags) =>
        graphics.DrawFrame(a, b, color, rounding, thickness, flags);

    public override void DrawRectFilledMultiColor(Vector2 a, Vector2 b, Color topLeft, Color topRight, Color bottomRight, Color bottomLeft) =>
        graphics.DrawRectFilledMultiColor(a, b, topLeft, topRight, bottomRight, bottomLeft);

    public override void DrawText(string text, Vector2 position, Color color) => graphics.DrawText(text, position, color);
    public override Vector2 MeasureText(string text) => graphics.MeasureText(text);
}

/// <summary>An ImGui window: the menu preview.</summary>
internal sealed class ImGuiCanvas(ImDrawListPtr drawList) : Canvas
{
    /// <summary>A colour as ImGui packs it.</summary>
    public static uint U32(Color c) => ((uint)c.A << 24) | ((uint)c.B << 16) | ((uint)c.G << 8) | c.R;

    public override void DrawLine(Vector2 a, Vector2 b, float width, Color color) => drawList.AddLine(a, b, U32(color), width);

    public override void DrawLine(Vector2 a, Vector2 b, float width, Color colorA, Color colorB)
    {
        // ImGui has no gradient line: a few pieces stepping from one colour to the other
        const int steps = 4;
        for (var i = 0; i < steps; i++)
        {
            var t0 = i / (float)steps;
            var t1 = (i + 1) / (float)steps;
            drawList.AddLine(Vector2.Lerp(a, b, t0), Vector2.Lerp(a, b, t1), U32(Color.Lerp(colorA, colorB, (t0 + t1) / 2)), width);
        }
    }

    public override void DrawPolyLine(Vector2[] points, Color color, float width, ImDrawFlags flags = ImDrawFlags.None)
    {
        if (points.Length < 2) return;
        drawList.AddPolyline(ref points[0], points.Length, U32(color), flags, width);
    }

    public override void DrawCircle(Vector2 center, float radius, Color color, float thickness, int segments) =>
        drawList.AddCircle(center, radius, U32(color), segments, thickness);

    public override void DrawCircleFilled(Vector2 center, float radius, Color color, int segments) =>
        drawList.AddCircleFilled(center, radius, U32(color), segments);

    public override void DrawConvexPolyFilled(Vector2[] points, Color color)
    {
        if (points.Length < 3) return;
        drawList.AddConvexPolyFilled(ref points[0], points.Length, U32(color));
    }

    public override void DrawBox(Vector2 a, Vector2 b, Color color, float rounding = 0) => drawList.AddRectFilled(a, b, U32(color), rounding);
    public override void DrawFrame(Vector2 a, Vector2 b, Color color, int thickness) => drawList.AddRect(a, b, U32(color), 0, ImDrawFlags.None, thickness);

    public override void DrawFrame(Vector2 a, Vector2 b, Color color, float rounding, int thickness, int flags) =>
        drawList.AddRect(a, b, U32(color), rounding, (ImDrawFlags)flags, thickness);

    public override void DrawRectFilledMultiColor(Vector2 a, Vector2 b, Color topLeft, Color topRight, Color bottomRight, Color bottomLeft) =>
        drawList.AddRectFilledMultiColor(a, b, U32(topLeft), U32(topRight), U32(bottomRight), U32(bottomLeft));

    public override void DrawText(string text, Vector2 position, Color color) =>
        drawList.AddText(new Vector2(MathF.Round(position.X), MathF.Round(position.Y)), U32(color), text);

    public override Vector2 MeasureText(string text) => ImGui.CalcTextSize(text);
}
