using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using ExileCore.PoEMemory.Components;
using Hexa.NET.ImGui;
using SharpDX;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace I16xaNeRadar;

public partial class I16xaNeRadar
{
    private static readonly Color Shadow = new Color(0, 0, 0, 255);

    private Canvas _overlayCanvas;
    private Canvas _canvasOverride;

    /// <summary>Where markers, labels, paths and the legend draw: the HUD, or the menu preview while it draws.</summary>
    private Canvas Canvas => _canvasOverride ?? (_overlayCanvas ??= new GraphicsCanvas(Graphics));
    private readonly List<(Vector2 Pos, Color Color, int Distance)> _offscreen = [];

    #region Map contour

    private void DrawOutline(MapProjection p)
    {
        var o = Settings.Outline;
        if (!o.Enable || !_outlineReady || _areaDimensions is not { } dims) return;

        var anim = Settings.Animation;
        var alpha = (anim.FadeInMap ? Anim.EaseOutCubic((Anim.Now - _textureShownAt) / anim.FadeInDuration) : 1f) * _mapFade;
        if (anim.BreathingOutline) alpha *= 0.85f + 0.15f * Anim.Wave(4f);

        var w = (float)dims.X;
        var h = (float)dims.Y;
        var q0 = p.ToScreen(new Vector2(0, 0), false);
        var q1 = p.ToScreen(new Vector2(w, 0), false);
        var q2 = p.ToScreen(new Vector2(w, h), false);
        var q3 = p.ToScreen(new Vector2(0, h), false);

        DrawOutlineLayers(alpha, (texture, tint, offset) =>
        {
            if (tint.A == 0 || !Graphics.HasImage(texture)) return;
            Graphics.DrawQuad(Graphics.GetTextureId(texture), q0 + offset, q1 + offset, q2 + offset, q3 + offset, tint);
        });
    }

    /// <summary>
    /// The texture layers of the chosen outline style with their tints, bottom first. Shared by the map and the menu preview,
    /// which draw the textures each in their own way.
    /// </summary>
    private void DrawOutlineLayers(float alpha, Action<string, Color, Vector2> layer)
    {
        var o = Settings.Outline;
        var edge = o.EdgeColor.Value;
        var fill = o.FillColor.Value;
        var glow = o.GlowColor.Value.WithAlpha(o.GlowIntensity.Value);
        switch (Styles.Get<OutlineStyle>(o.Type, Styles.OutlineNames))
        {
            case OutlineStyle.Glow:
                layer(FillTexture, fill.WithAlpha(alpha), default);
                layer(GlowTexture, glow.WithAlpha(alpha), default);
                layer(EdgeTexture, edge.WithAlpha(alpha), default);
                break;
            case OutlineStyle.Line:
                layer(EdgeTexture, edge.WithAlpha(alpha), default);
                break;
            case OutlineStyle.Double:
            case OutlineStyle.Dashed:
                layer(FillTexture, fill.WithAlpha(0.7f * alpha), default);
                layer(EdgeTexture, edge.WithAlpha(alpha), default);
                break;
            case OutlineStyle.Embossed:
                // dark drop shadow below-right and a light rim above-left, like carved stone
                layer(FillTexture, fill.WithAlpha(alpha), default);
                layer(EdgeTexture, Shadow.WithAlpha(0.75f * alpha), new Vector2(1.5f, 1.5f));
                layer(EdgeTexture, edge.Brighten(0.4f).WithAlpha(0.45f * alpha), new Vector2(-1f, -1f));
                layer(EdgeTexture, edge.WithAlpha(alpha), default);
                break;
            case OutlineStyle.Silhouette:
                layer(FillTexture, fill.WithAlpha(3f * alpha), default);
                layer(GlowTexture, glow.WithAlpha(0.5f * alpha), default);
                layer(EdgeTexture, edge.WithAlpha(0.45f * alpha), default);
                break;
        }
    }

    private void DrawScanRing(MapProjection p)
    {
        if (!Settings.Animation.ScanRing) return;
        const float duration = 1.8f;
        var startedAt = Settings.Outline.Enable ? _textureShownAt : _areaScannedAt;
        var t = (Anim.Now - startedAt) / duration;
        if (t is < 0 or > 1) return;

        var color = Settings.Outline.EdgeColor.Value;
        var radius = Anim.EaseOutCubic(t) * 380f;
        var fade = (1 - t) * 0.7f;
        DrawGridCircle(p, p.PlayerGrid, radius, color.WithAlpha(fade), 2f);
        DrawGridCircle(p, p.PlayerGrid, radius * 0.88f, color.WithAlpha(fade * 0.3f), 1f);
    }

    /// <summary>Circle in grid space, so it gets the same isometric squash as the map.</summary>
    private void DrawGridCircle(MapProjection p, Vector2 center, float radius, Color color, float thickness)
    {
        const int segments = 72;
        var pts = new Vector2[segments];
        for (var i = 0; i < segments; i++)
        {
            var a = i / (float)segments * MathF.Tau;
            pts[i] = p.ToScreen(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius);
        }

        Canvas.DrawPolyLine(pts, color, thickness, ImDrawFlags.Closed);
    }

    #endregion

    #region Path sampling

    /// <param name="Grid">smoothed grid position</param>
    /// <param name="FromEnd">walking distance to the target, in grid cells</param>
    private readonly record struct PathPoint(Vector2 Grid, float FromEnd);

    /// <summary>
    /// Turns a raw 8-directional path into a smooth polyline that stays calm while the player walks.
    /// <list type="bullet">
    /// <item>Cells are averaged over a window, removing the staircase of the 8-directional path.</item>
    /// <item>Points are resampled every <paramref name="spacing"/> cells of walking distance counted from the target,
    /// so point m always sits at the same spot of the road no matter how much of the path start was consumed.</item>
    /// <item>Each point m remembers where it was drawn last frame and glides towards its new position
    /// (factor <paramref name="follow"/>), so a recomputed path morphs instead of snapping.</item>
    /// </list>
    /// </summary>
    private static List<PathPoint> SamplePath(PathGeometry geometry, Vector2 playerGrid, float spacing, int window,
        float maxFromPlayer, float reveal, PathDisplay display, float follow)
    {
        var path = geometry.Path;
        var n = path.Count;
        var suffix = geometry.Suffix;
        var prefixX = geometry.PrefixX;
        var prefixY = geometry.PrefixY;

        Vector2 Smoothed(int i)
        {
            // the window shrinks towards the target so the line still ends exactly on the marker
            var w = Math.Min(window, n - 1 - i);
            var from = Math.Max(0, i - w);
            var to = i + w;
            var count = to - from + 1;
            return new Vector2(prefixX[to + 1] - prefixX[from], prefixY[to + 1] - prefixY[from]) / count;
        }

        var cursor = 0;
        Vector2 At(float d)
        {
            while (cursor < n - 1 && suffix[cursor + 1] >= d) cursor++;
            if (cursor >= n - 1) return Smoothed(n - 1);
            var span = suffix[cursor] - suffix[cursor + 1];
            var t = span <= 0 ? 0 : Anim.Clamp01((suffix[cursor] - d) / span);
            return Vector2.Lerp(Smoothed(cursor), Smoothed(cursor + 1), t);
        }

        var playerD = suffix[0] + Vector2.Distance(playerGrid, new Vector2(path[0].X, path[0].Y));
        var lowD = MathF.Max(0, MathF.Max(playerD - maxFromPlayer, playerD * (1 - Anim.Clamp01(reveal))));
        var result = new List<PathPoint>((int)((playerD - lowD) / spacing) + 3) { new(playerGrid, playerD) };
        var shownBefore = display.Shown;
        var next = display.Spare;
        next.Clear();

        var mStart = (int)MathF.Floor((playerD - 0.01f) / spacing);
        var mEnd = (int)MathF.Ceiling(lowD / spacing - 0.0001f);
        for (var m = mStart; m >= mEnd; m--)
        {
            var d = m * spacing;
            var target = At(d);
            var pos = m != 0 && shownBefore.TryGetValue(m, out var shown) ? shown + (target - shown) * follow : target;
            next[m] = pos;
            result.Add(new PathPoint(pos, d));
        }

        if (lowD > 0 && mEnd * spacing > lowD + 0.01f)
            result.Add(new PathPoint(At(lowD), lowD));

        display.Spare = shownBefore;
        display.Shown = next;
        return result;
    }

    /// <summary>How far a displayed path point moves towards its new position this frame.</summary>
    private float PathFollowFactor()
    {
        var inertia = Settings.Animation.PathInertia.Value;
        if (inertia <= 0.001f) return 1f;
        var rate = 3f + MathF.Pow(1 - inertia, 2) * 30f;
        return 1 - MathF.Exp(-_dt * rate);
    }
    /// <summary>Chaikin corner cutting; end points stay where they are.</summary>
    private static List<PathPoint> RoundCorners(List<PathPoint> points, int iterations)
    {
        for (var it = 0; it < iterations && points.Count > 2; it++)
        {
            var next = new List<PathPoint>(points.Count * 2) { points[0] };
            for (var i = 0; i < points.Count - 1; i++)
            {
                var a = points[i];
                var b = points[i + 1];
                next.Add(new PathPoint(Vector2.Lerp(a.Grid, b.Grid, 0.25f), a.FromEnd + (b.FromEnd - a.FromEnd) * 0.25f));
                next.Add(new PathPoint(Vector2.Lerp(a.Grid, b.Grid, 0.75f), a.FromEnd + (b.FromEnd - a.FromEnd) * 0.75f));
            }

            next.Add(points[^1]);
            points = next;
        }

        return points;
    }

    /// <summary>
    /// Calls <paramref name="draw"/> at every distance-to-target d = phase + m * spacing along the path.
    /// Tying positions to the distance left (instead of screen space) keeps them from jumping
    /// whenever the path is recomputed.
    /// </summary>
    private void ForEachLatticePoint(List<PathPoint> samples, IReadOnlyList<Vector2> screen, float spacing, float phase,
        Action<Vector2, Vector2, float> draw)
    {
        if (samples.Count < 2 || spacing <= 0) return;
        for (var k = 1; k < samples.Count; k++)
        {
            var dA = samples[k - 1].FromEnd;
            var dB = samples[k].FromEnd;
            if (dA - dB <= 0.001f) continue;

            var a = screen[k - 1];
            var seg = screen[k] - a;
            var segLen = seg.Length();
            if (segLen < 0.01f) continue;
            var dir = seg / segLen;

            for (var d = phase + MathF.Floor((dA - phase) / spacing) * spacing; d > dB; d -= spacing)
            {
                var pos = a + seg * ((dA - d) / (dA - dB));
                if (_rect.Contains(pos.X, pos.Y)) draw(pos, dir, d);
            }
        }
    }

    /// <summary>Calls <paramref name="draw"/> for every "on" stretch of a dash pattern anchored to the target.</summary>
    private static void ForEachDash(List<PathPoint> samples, IReadOnlyList<Vector2> screen, float period, float duty,
        Action<Vector2, Vector2, float> draw)
    {
        for (var k = 1; k < samples.Count; k++)
        {
            var dA = samples[k - 1].FromEnd;
            var dB = samples[k].FromEnd;
            if (dA - dB <= 0.001f) continue;
            var a = screen[k - 1];
            var b = screen[k];
            for (var m = MathF.Floor(dB / period); m * period <= dA; m++)
            {
                var lo = MathF.Max(m * period, dB);
                var hi = MathF.Min(m * period + duty * period, dA);
                if (hi <= lo) continue;
                draw(Vector2.Lerp(a, b, (dA - hi) / (dA - dB)), Vector2.Lerp(a, b, (dA - lo) / (dA - dB)), (lo + hi) / 2);
            }
        }
    }

    #endregion

    #region Styled paths

    private readonly record struct PathLook(
        PathLineStyle Line, PathFlowStyle Flow, float Thickness, float Opacity, bool Underlay, float FlowSpacing, float DashPeriod);

    /// <summary>One path in the chosen line and animation style. <paramref name="fade"/> multiplies the opacity by the distance left to the point; null for none.</summary>
    private void DrawStyledPath(List<PathPoint> samples, Vector2[] screen, Color color, PathLook look, Func<float, float> fade)
    {
        float F(float d) => look.Opacity * (fade?.Invoke(d) ?? 1f);
        var t = look.Thickness;

        switch (look.Line)
        {
            case PathLineStyle.Solid:
                DrawLineBody(samples, screen, color, t, look, fade);
                break;
            case PathLineStyle.Glow:
                DrawPolyFaded(samples, screen, t * 3.2f, color.WithAlpha(0.18f), look, fade);
                DrawLineBody(samples, screen, color, t, look, fade);
                break;
            case PathLineStyle.Double:
            {
                var (left, right) = OffsetSides(screen, t * 0.9f + 1f);
                DrawLineBody(samples, left, color, t * 0.55f + 0.5f, look, fade);
                DrawLineBody(samples, right, color, t * 0.55f + 0.5f, look, fade);
                break;
            }
            case PathLineStyle.Dashed:
                ForEachDash(samples, screen, look.DashPeriod, 0.55f, (a, b, d) =>
                {
                    if (!_rect.Contains(a.X, a.Y) && !_rect.Contains(b.X, b.Y)) return;
                    if (look.Underlay) Canvas.DrawLine(a, b, t + 2.5f, Shadow.WithAlpha(0.5f * F(d)));
                    Canvas.DrawLine(a, b, t, color.WithAlpha(F(d)));
                });
                break;
            case PathLineStyle.Dotted:
                ForEachLatticePoint(samples, screen, look.DashPeriod * 0.6f, 0, (pos, _, d) =>
                {
                    var r = MathF.Max(1.5f, t * 0.7f);
                    if (look.Underlay) Canvas.DrawCircleFilled(pos, r + 1.2f, Shadow.WithAlpha(0.5f * F(d)), 10);
                    Canvas.DrawCircleFilled(pos, r, color.WithAlpha(F(d)), 10);
                });
                break;
        }

        if (look.Flow == PathFlowStyle.None) return;

        var phase = look.FlowSpacing - Anim.Now * Settings.Animation.FlowSpeed.Value % look.FlowSpacing;
        var bright = color.Brighten(0.35f);
        var size = 3f + t * 1.5f;
        ForEachLatticePoint(samples, screen, look.FlowSpacing, phase, (pos, dir, d) =>
        {
            var a = F(d);
            if (a <= 0.01f) return;
            var perp = new Vector2(-dir.Y, dir.X);
            switch (look.Flow)
            {
                case PathFlowStyle.Dots:
                    Canvas.DrawCircleFilled(pos, MathF.Max(1.5f, t * 0.7f), bright.WithAlpha(0.9f * a), 10);
                    break;
                case PathFlowStyle.Chevrons:
                {
                    var tip = pos + dir * size * 0.6f;
                    var back = pos - dir * size * 0.6f;
                    Canvas.DrawLine(back + perp * size * 0.8f, tip, t * 0.6f + 1, bright.WithAlpha(0.9f * a));
                    Canvas.DrawLine(back - perp * size * 0.8f, tip, t * 0.6f + 1, bright.WithAlpha(0.9f * a));
                    break;
                }
                case PathFlowStyle.Arrows:
                {
                    Vector2[] Tri(float s) => [pos + dir * s, pos - dir * s * 0.5f + perp * s * 0.65f, pos - dir * s * 0.5f - perp * s * 0.65f];
                    Canvas.DrawConvexPolyFilled(Tri(size + 1.5f), Shadow.WithAlpha(0.7f * a));
                    Canvas.DrawConvexPolyFilled(Tri(size), bright.WithAlpha(a));
                    break;
                }
                case PathFlowStyle.Pulse:
                {
                    // comet: transparent tail fading into a bright head
                    var tail = pos - dir * size * 3.5f;
                    Canvas.DrawLine(tail, pos, t * 1.4f + 1, bright.WithAlpha(0), bright.WithAlpha(0.95f * a));
                    Canvas.DrawCircleFilled(pos, t * 0.7f + 1, bright.Brighten(0.3f).WithAlpha(a), 10);
                    break;
                }
            }
        });
    }

    private void DrawLineBody(List<PathPoint> samples, Vector2[] pts, Color color, float width, PathLook look, Func<float, float> fade)
    {
        if (look.Underlay) DrawPolyFaded(samples, pts, width + 2.5f, Shadow.WithAlpha(0.5f), look, fade);
        DrawPolyFaded(samples, pts, width, color, look, fade);
    }

    private void DrawPolyFaded(List<PathPoint> samples, Vector2[] pts, float width, Color color, PathLook look, Func<float, float> fade)
    {
        var opaqueColor = color.WithAlpha(look.Opacity);
        if (fade == null)
        {
            Canvas.DrawPolyLine(pts, opaqueColor, width);
            return;
        }

        // fully opaque stretches go out as one polyline (clean joints), fading ones per segment with a gradient
        var runStart = -1;
        void Flush(int end)
        {
            if (runStart < 0) return;
            var run = runStart == 0 && end == pts.Length ? pts : pts[runStart..end];
            Canvas.DrawPolyLine(run, opaqueColor, width);
            runStart = -1;
        }

        var fa = fade(samples[0].FromEnd);
        for (var i = 1; i < pts.Length; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            var fb = fade(samples[i].FromEnd);
            if (fa >= 0.999f && fb >= 0.999f)
            {
                if (runStart < 0) runStart = i - 1;
            }
            else
            {
                Flush(i);
                if ((fa > 0.001f || fb > 0.001f) && (_rect.Contains(a.X, a.Y) || _rect.Contains(b.X, b.Y)))
                    Canvas.DrawLine(a, b, width, color.WithAlpha(look.Opacity * fa), color.WithAlpha(look.Opacity * fb));
            }
            fa = fb;
        }

        Flush(pts.Length);
    }

    /// <summary>0 at the player, smoothly reaching 1 after <paramref name="length"/> cells along the path.</summary>
    private static float NearFade(float walked, float length)
    {
        if (length <= 0.01f) return 1f;
        var t = Anim.Clamp01(walked / length);
        return t * t * (3 - 2 * t);
    }

    private static (Vector2[] Left, Vector2[] Right) OffsetSides(Vector2[] pts, float offset)
    {
        var left = new Vector2[pts.Length];
        var right = new Vector2[pts.Length];
        for (var i = 0; i < pts.Length; i++)
        {
            var dir = pts[Math.Min(pts.Length - 1, i + 1)] - pts[Math.Max(0, i - 1)];
            var normal = dir.LengthSquared() > 0.0001f ? Vector2.Normalize(new Vector2(-dir.Y, dir.X)) : Vector2.Zero;
            left[i] = pts[i] + normal * offset;
            right[i] = pts[i] - normal * offset;
        }

        return (left, right);
    }

    #endregion

    #region Map paths

    private void DrawMapPaths(MapProjection p)
    {
        var s = Settings.MapPaths;
        if (!s.Enable) return;

        var look = new PathLook(
            Styles.Get<PathLineStyle>(s.Line, Styles.LineNames),
            Styles.Get<PathFlowStyle>(s.Flow, Styles.FlowNames),
            s.Thickness.Value, s.Opacity.Value * _mapFade, s.DarkUnderlay.Value, s.FlowSpacing.Value, 7f);
        var follow = PathFollowFactor();

        foreach (var (_, route) in _routes)
        {
            var path = route.Path;
            if (path is not { Count: > 0 } || !float.IsNaN(route.CompletedAt)) continue;

            var reveal = Settings.Animation.PathDrawIn ? Anim.EaseOutCubic((Anim.Now - route.CreatedAt) / 0.9f) : 1f;
            var samples = RoundCorners(SamplePath(PathGeometry.For(route, path), p.PlayerGrid, s.Smoothing.Value, s.Smoothing.Value, float.MaxValue, reveal,
                route.MapDisplay, follow), s.Rounding.Value);
            if (samples.Count < 2) continue;
            var screen = new Vector2[samples.Count];
            for (var i = 0; i < samples.Count; i++) screen[i] = p.ToScreen(samples[i].Grid);

            var start = samples[0].FromEnd;
            var nearLength = s.NearFade.Value;
            DrawStyledPath(samples, screen, route.Color(), look with { Opacity = look.Opacity * Breathing(route) },
                nearLength > 0.01f ? d => NearFade(start - d, nearLength) : null);
        }
    }

    #endregion

    #region World paths

    private void DrawWorldPaths(bool largeMapVisible, Vector2 playerGrid)
    {
        var s = Settings.WorldPaths;
        if (!s.Enable || s.OnlyWithClosedMap && largeMapVisible) return;

        var player = GameController.Game.IngameState.Data.LocalPlayer;
        var render = player?.GetComponent<Render>();
        if (render == null) return;
        var camera = GameController.IngameState.Camera;
        var look = new PathLook(
            Styles.Get<PathLineStyle>(s.Line, Styles.LineNames),
            Styles.Get<PathFlowStyle>(s.Flow, Styles.FlowNames),
            s.Thickness.Value, 0.7f, true, s.FlowSpacing.Value, 3.5f);
        var follow = PathFollowFactor();

        foreach (var (_, route) in _routes)
        {
            var path = route.Path;
            if (path is not { Count: > 0 } || !float.IsNaN(route.CompletedAt)) continue;

            var samples = RoundCorners(SamplePath(PathGeometry.For(route, path), playerGrid, s.Smoothing.Value, s.Smoothing.Value, s.MaxLength.Value, 1f,
                route.WorldDisplay, follow), s.Rounding.Value);
            if (samples.Count < 2) continue;
            var screen = new Vector2[samples.Count];
            screen[0] = camera.WorldToScreen(render.PosNum with { Z = render.UnclampedHeight });
            for (var i = 1; i < samples.Count; i++)
            {
                var g = samples[i].Grid;
                screen[i] = camera.WorldToScreen(new Vector3(g.X * GridToWorldMultiplier, g.Y * GridToWorldMultiplier, HeightAt((int)g.X, (int)g.Y)));
            }

            // fade by walked distance, so the fade itself stays put while the player moves
            var start = samples[0].FromEnd;
            var span = MathF.Max(1, start - samples[^1].FromEnd);
            var nearLength = s.NearFade.Value;
            DrawStyledPath(samples, screen, route.Color(), look with { Opacity = look.Opacity * Breathing(route) }, d =>
            {
                var t = Anim.Clamp01((start - d) / span);
                return (1 - t * t) * NearFade(start - d, nearLength);
            });
        }
    }

    #endregion

    private float Breathing(RouteState route) =>
        Settings.Animation.PathBreathing ? 0.75f + 0.25f * Anim.Wave(2.8f, route.CreatedAt * 0.37f % 1f) : 1f;

    #region Markers

    private sealed class MarkerItem
    {
        public MarkerKey Key;
        public Vector2 Anchor, Pos;
        public Color Color;
        public float Pop, Phase, NearBurst, Lift;
        public bool Near;
        public string Label;
        public int Distance;
    }

    private readonly ConcurrentDictionary<MarkerKey, Vector2> _markerOffsets = new();
    private readonly ConcurrentDictionary<MarkerKey, float> _labelLifts = new();

    private void DrawMarkers(MapProjection p, bool collectOffscreen)
    {
        var s = Settings.Markers;
        if (!s.Enable) return;

        var anim = Settings.Animation;
        var now = Anim.Now;
        var inner = _rect;
        inner.Inflate(-30, -30);
        var items = new List<MarkerItem>();
        // enumerated directly: .Values would copy the whole dictionary every frame
        foreach (var (_, target) in _pointLocations)
        {
            var point = target.Point;
            if (!point.Enabled) continue;
            var label = point.Name;
            var color = point.Color;
            foreach (var location in target.Locations)
            {
                var key = new MarkerKey(point.Id, location);
                var route = _routes.GetValueOrDefault(key);
                var pos = p.ToScreen(location);
                var phase = (location.X * 0.013f + location.Y * 0.007f) % 1f;

                if (route != null && !float.IsNaN(route.CompletedAt))
                {
                    if (anim.VanishBurst) DrawVanishBurst(pos, color, (now - route.CompletedAt) / 0.8f, phase);
                    continue;
                }

                var nearBurst = float.PositiveInfinity;
                var near = false;
                var distance = route?.Path?.Count ?? -1;
                if (route != null && anim.ProximityFlash)
                {
                    near = distance >= 0 && distance <= anim.ProximityDistance;
                    if (near && !route.IsNear) route.NearAt = now;
                    route.IsNear = near;
                    nearBurst = (now - route.NearAt) / 0.9f;
                }

                var seen = _markerSeenAt.GetOrAdd(key, now);
                var pop = Anim.EaseOutBack((now - seen) / 0.5f);
                if (collectOffscreen && !inner.Contains(pos.X, pos.Y))
                {
                    if (s.OffscreenArrows) _offscreen.Add((pos, color, distance));
                    continue;
                }

                items.Add(new MarkerItem
                {
                    Key = key, Anchor = pos, Pos = pos, Color = color, Pop = pop, Phase = phase,
                    Near = near, NearBurst = nearBurst, Label = label, Distance = distance,
                });
            }
        }

        if (s.AvoidOverlap) LayoutMarkers(items);

        foreach (var item in items)
        {
            // where the marker really is on the screen, after overlapping ones were moved apart: the hotkey looks here
            if (Vector2.Distance(item.Anchor, item.Pos) > 3)
            {
                // the marker was pushed aside: a thin leader shows where it really is
                Canvas.DrawLine(item.Anchor, item.Pos, 1.2f, item.Color.WithAlpha(0.55f * _mapFade));
                Canvas.DrawCircleFilled(item.Anchor, 2.5f, item.Color.WithAlpha(0.8f * _mapFade), 8);
            }

            var pos = item.Pos;
            if (anim.MarkerBob) pos.Y -= 2.5f * MathF.Sin((now / 1.8f + item.Phase) * MathF.Tau);
            _markerScreen.Add((pos, item.Key.PointId));
            var angle = anim.MarkerSpin ? now * 0.9f + item.Phase * MathF.Tau : 0f;
            DrawMarker(pos, item.Color, item.Pop, item.Phase, _mapFade, angle, item.Near, item.NearBurst);
            item.Pos = pos;
        }

        if (!s.ShowLabels) return;
        foreach (var item in items)
            DrawLabel(item.Label, item.Pos, item.Color, item.Pop * _mapFade, item.Distance, item.Lift);
    }

    /// <summary>
    /// Pushes overlapping markers apart and stacks their labels so nothing covers anything.
    /// Offsets are eased over time, so markers glide instead of jumping when the map moves.
    /// </summary>
    private void LayoutMarkers(List<MarkerItem> items)
    {
        var size = Settings.Markers.Size.Value;
        var minDistance = size * 2.6f;
        var minDistanceSquared = minDistance * minDistance;
        var targets = items.Select(x => x.Anchor).ToArray();
        for (var iteration = 0; iteration < 10; iteration++)
        {
            var moved = false;
            for (var i = 0; i < targets.Length; i++)
            for (var j = i + 1; j < targets.Length; j++)
            {
                var d = targets[j] - targets[i];
                var distanceSquared = d.LengthSquared();
                if (distanceSquared >= minDistanceSquared) continue;
                var length = MathF.Sqrt(distanceSquared);
                // identical spots get a stable direction from their index
                var dir = length > 0.01f ? d / length : new Vector2(MathF.Cos(j * 2.4f), MathF.Sin(j * 2.4f));
                var push = dir * (minDistance - length) / 2;
                targets[i] -= push;
                targets[j] += push;
                moved = true;
            }

            if (!moved) break;
        }

        var follow = 1 - MathF.Exp(-_dt * 10f);
        for (var i = 0; i < items.Count; i++)
        {
            var wanted = targets[i] - items[i].Anchor;
            var offset = _markerOffsets.TryGetValue(items[i].Key, out var shown) ? shown + (wanted - shown) * follow : wanted;
            _markerOffsets[items[i].Key] = offset;
            items[i].Pos = items[i].Anchor + offset;
        }

        if (!Settings.Markers.ShowLabels) return;

        // labels: place top to bottom; a label that would cover an earlier one is lifted above it
        var placed = new List<RectangleF>();
        foreach (var item in items.OrderBy(x => x.Pos.Y))
        {
            var labelSize = MeasureLabel(item.Label, item.Distance);
            if (labelSize == Vector2.Zero) continue;
            var bottom = item.Pos.Y - size * 1.6f - 7;
            var rect = new RectangleF(item.Pos.X - labelSize.X / 2, bottom - labelSize.Y, labelSize.X, labelSize.Y);
            var lift = 0f;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var blocker = float.PositiveInfinity;
                foreach (var other in placed)
                    if (other.Intersects(rect)) blocker = MathF.Min(blocker, other.Top);
                if (float.IsPositiveInfinity(blocker)) break;
                var step = rect.Bottom - blocker + 3;
                lift += step;
                rect.Y -= step;
            }

            placed.Add(rect);
            var shownLift = _labelLifts.TryGetValue(item.Key, out var l) ? l + (lift - l) * follow : lift;
            _labelLifts[item.Key] = shownLift;
            item.Lift = shownLift;
        }
    }

    /// <summary>Outer size of a label for the current badge style (matches DrawLabel).</summary>
    private Vector2 MeasureLabel(string text, int distance)
    {
        if (string.IsNullOrEmpty(text)) return Vector2.Zero;
        var m = Settings.Markers;
        var textSize = Canvas.MeasureText(text);
        var distText = m.ShowDistanceInLabel && distance > 0 ? distance.ToString() : null;
        var distW = distText != null ? Canvas.MeasureText(distText).X : 0;
        return Styles.Get<BadgeStyle>(m.Badge, Styles.BadgeNames) switch
        {
            BadgeStyle.Plate => new Vector2(textSize.X + (distText != null ? distW + 8 : 0) + 14, textSize.Y + 6),
            BadgeStyle.Scroll => new Vector2(textSize.X + (distText != null ? distW + 10 : 0) + 36, textSize.Y + 10),
            BadgeStyle.Pill => new Vector2(textSize.X + 26 + (distText != null ? distW + 14 : 0), textSize.Y + 6),
            BadgeStyle.Tag => new Vector2((distText != null ? distW + 12 : textSize.Y + 6) + textSize.X + 14, textSize.Y + 6),
            _ => Canvas.MeasureText(distText != null ? $"{text}  {distText}" : text),
        } + new Vector2(4, 2);
    }
    private void DrawMarker(Vector2 pos, Color color, float scale, float phase, float alpha, float angle, bool near, float nearBurst)
    {
        var size = Settings.Markers.Size * MathF.Max(0, scale) * (near ? 1.15f : 1f);
        if (size <= 0.1f || alpha <= 0.01f) return;

        if (nearBurst is >= 0 and < 1)
        {
            // one-off flash when the player comes close
            var e = Anim.EaseOutCubic(nearBurst);
            Canvas.DrawCircle(pos, size * (1.5f + e * 7f), color.Brighten(0.3f).WithAlpha((1 - nearBurst) * alpha), 2f, 48);
            Canvas.DrawCircleFilled(pos, size * 2.5f * (1 - e), color.WithAlpha(0.25f * (1 - nearBurst) * alpha), 24);
        }

        if (Settings.Animation.PulsingMarkers)
        {
            var period = near ? 1.1f : 2.6f;
            var ph = (Anim.Now / period + phase) % 1f;
            var fade = (1 - ph) * (1 - ph);
            Canvas.DrawCircle(pos, size * (1.4f + ph * 2.2f), color.WithAlpha(fade * (near ? 0.8f : 0.5f) * alpha), 1.2f, 40);
        }

        Canvas.DrawCircleFilled(pos, size * 1.8f, color.WithAlpha((near ? 0.18f : 0.1f) * alpha), 24);

        // dark rim, a darker frame of the target's own colour, then the gem
        Canvas.DrawConvexPolyFilled(Diamond(pos, size + 2.5f, angle), Shadow.WithAlpha(0.85f * alpha));
        Canvas.DrawConvexPolyFilled(Diamond(pos, size + 1f, angle), color.Darken(0.45f).WithAlpha(alpha));
        Canvas.DrawConvexPolyFilled(Diamond(pos, size, angle), color.WithAlpha(alpha));
        var shine = angle == 0 ? new Vector2(0, -size * 0.25f) : Vector2.Zero;
        Canvas.DrawConvexPolyFilled(Diamond(pos + shine, size * 0.35f, angle), color.Brighten(0.35f).WithAlpha(alpha));
    }

    /// <summary>Ring, flash and gem shards flying apart when a target is done.</summary>
    private void DrawVanishBurst(Vector2 pos, Color color, float t, float phase)
    {
        if (t is < 0 or >= 1) return;
        var e = Anim.EaseOutCubic(t);
        var size = Settings.Markers.Size.Value;
        var fade = (1 - t) * _mapFade;
        Canvas.DrawCircle(pos, size * (1.2f + e * 5f), color.Brighten(0.3f).WithAlpha(fade), 2f, 48);
        Canvas.DrawCircleFilled(pos, size * 1.6f * (1 - e), color.Brighten(0.5f).WithAlpha(fade), 20);
        const int shards = 6;
        for (var k = 0; k < shards; k++)
        {
            var a = (k / (float)shards + phase) * MathF.Tau;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var shardPos = pos + dir * size * (1 + e * 4.5f);
            Canvas.DrawConvexPolyFilled(Diamond(shardPos, size * 0.45f * (1 - t * 0.6f), a + t * 4f), color.WithAlpha(fade));
        }
    }

    private static Vector2[] Diamond(Vector2 c, float s, float angle = 0)
    {
        Vector2[] pts = [new(0, -s * 1.25f), new(s, 0), new(0, s * 1.25f), new(-s, 0)];
        if (angle != 0)
        {
            var (sin, cos) = MathF.SinCos(angle);
            for (var i = 0; i < pts.Length; i++)
                pts[i] = new Vector2(pts[i].X * cos - pts[i].Y * sin, pts[i].X * sin + pts[i].Y * cos);
        }

        for (var i = 0; i < pts.Length; i++) pts[i] += c;
        return pts;
    }
    private void DrawPanel(Vector2 p1, Vector2 p2, float alpha)
    {
        Canvas.DrawBox(p1, p2, Settings.Markers.LabelBackground.Value.WithAlpha(alpha), 2f);
        Canvas.DrawFrame(p1, p2, Settings.Markers.FrameColor.Value.WithAlpha(alpha), 1);
    }

    private void DrawOutlinedText(string text, Vector2 pos, Color color, float alpha)
    {
        var shadow = Shadow.WithAlpha(0.85f * alpha);
        foreach (var o in OutlineOffsets) Canvas.DrawText(text, pos + o, shadow);
        Canvas.DrawText(text, pos, color.WithAlpha(alpha));
    }

    private static readonly Vector2[] OutlineOffsets = [new(-1, 0), new(1, 0), new(0, -1), new(0, 1), new(-1, -1), new(1, 1), new(-1, 1), new(1, -1)];

    /// <summary>Badge with the target name above a map marker; several looks to choose from.</summary>
    private void DrawLabel(string text, Vector2 anchor, Color accent, float pop, int distance, float lift = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        var m = Settings.Markers;
        var alpha = Anim.Clamp01(pop);
        if (alpha <= 0.01f) return;

        var distText = m.ShowDistanceInLabel && distance > 0 ? distance.ToString() : null;
        var textSize = Canvas.MeasureText(text);
        var distSize = distText != null ? Canvas.MeasureText(distText) : Vector2.Zero;
        var bottom = anchor.Y - m.Size * 1.6f - 7 + (1 - alpha) * 6 - lift;
        if (lift > 2)
            Canvas.DrawLine(new Vector2(anchor.X, bottom + 2), new Vector2(anchor.X, anchor.Y - m.Size * 1.4f), 1f, accent.WithAlpha(0.5f * alpha));
        var bg = m.LabelBackground.Value.WithAlpha(alpha);
        var frame = m.FrameColor.Value.WithAlpha(alpha);
        var textColor = m.LabelTextColor.Value;
        var dim = new Color(150, 135, 105, 255);

        switch (Styles.Get<BadgeStyle>(m.Badge, Styles.BadgeNames))
        {
            case BadgeStyle.Plate:
            {
                var pad = new Vector2(7, 3);
                var w = textSize.X + (distText != null ? distSize.X + 8 : 0);
                var p1 = new Vector2(anchor.X - w / 2 - pad.X, bottom - textSize.Y - pad.Y * 2);
                var p2 = new Vector2(anchor.X + w / 2 + pad.X, bottom);
                DrawPanel(p1, p2, alpha);
                Canvas.DrawConvexPolyFilled([new Vector2(anchor.X - 4, bottom), new Vector2(anchor.X + 4, bottom), new Vector2(anchor.X, bottom + 4)], frame);
                Canvas.DrawBox(new Vector2(p1.X + 3, p2.Y - 2), new Vector2(p2.X - 3, p2.Y - 1), accent.WithAlpha(0.7f * alpha));
                Canvas.DrawText(text, p1 + pad, textColor.WithAlpha(alpha));
                if (distText != null) Canvas.DrawText(distText, new Vector2(p2.X - pad.X - distSize.X, p1.Y + pad.Y), dim.WithAlpha(alpha));
                break;
            }
            case BadgeStyle.Scroll:
            {
                // PoE item-name header: dark band fading to the sides, lines and gems in the target colour
                var w = textSize.X + (distText != null ? distSize.X + 10 : 0) + 36;
                var h = textSize.Y + 8;
                var p1 = new Vector2(anchor.X - w / 2, bottom - h);
                var p2 = new Vector2(anchor.X + w / 2, bottom);
                var mid = anchor.X;
                var edge = bg.WithAlpha(0.15f);
                Canvas.DrawRectFilledMultiColor(p1, new Vector2(mid, p2.Y), edge, bg, bg, edge);
                Canvas.DrawRectFilledMultiColor(new Vector2(mid, p1.Y), p2, bg, edge, edge, bg);
                var line = accent.WithAlpha(0.85f * alpha);
                var clear = accent.WithAlpha(0);
                foreach (var y in new[] { p1.Y, p2.Y - 1 })
                {
                    Canvas.DrawRectFilledMultiColor(new Vector2(p1.X + 6, y), new Vector2(mid, y + 1), clear, line, line, clear);
                    Canvas.DrawRectFilledMultiColor(new Vector2(mid, y), new Vector2(p2.X - 6, y + 1), line, clear, clear, line);
                }

                var cy = (p1.Y + p2.Y) / 2;
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(p1.X + 9, cy), 2.6f), accent.WithAlpha(alpha));
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(p2.X - 9, cy), 2.6f), accent.WithAlpha(alpha));
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(mid, p2.Y + 2), 2.2f), accent.WithAlpha(alpha));
                var textX = p1.X + 18;
                Canvas.DrawText(text, new Vector2(textX, p1.Y + 4), accent.Brighten(0.5f).WithAlpha(alpha));
                if (distText != null) Canvas.DrawText(distText, new Vector2(textX + textSize.X + 10, p1.Y + 4), dim.WithAlpha(alpha));
                break;
            }
            case BadgeStyle.Pill:
            {
                var h = textSize.Y + 6;
                var w = textSize.X + 26 + (distText != null ? distSize.X + 14 : 0);
                var p1 = new Vector2(anchor.X - w / 2, bottom - h);
                var p2 = new Vector2(anchor.X + w / 2, bottom);
                Canvas.DrawBox(p1, p2, accent.Darken(0.72f).WithAlpha(0.92f * alpha), h / 2);
                Canvas.DrawFrame(p1, p2, accent.WithAlpha(0.9f * alpha), h / 2, 1, 0);
                var dot = new Vector2(p1.X + h / 2 + 1, (p1.Y + p2.Y) / 2);
                Canvas.DrawCircleFilled(dot, 5.5f, accent.WithAlpha(0.25f * alpha), 14);
                Canvas.DrawCircleFilled(dot, 3f, accent.Brighten(0.3f).WithAlpha(alpha), 12);
                Canvas.DrawText(text, new Vector2(p1.X + h / 2 + 9, p1.Y + 3), textColor.WithAlpha(alpha));
                if (distText != null)
                {
                    var d1 = new Vector2(p2.X - distSize.X - 14, p1.Y + 2);
                    Canvas.DrawBox(d1, new Vector2(p2.X - 3, p2.Y - 2), accent.Darken(0.4f).WithAlpha(0.9f * alpha), (h - 4) / 2);
                    Canvas.DrawText(distText, new Vector2(d1.X + 6, p1.Y + 3), textColor.WithAlpha(alpha));
                }

                break;
            }
            case BadgeStyle.Tag:
            {
                // two-part tag: coloured block with the distance (or a gem), dark block with the name
                var h = textSize.Y + 6;
                var leftW = distText != null ? distSize.X + 12 : h;
                var w = leftW + textSize.X + 14;
                var p1 = new Vector2(anchor.X - w / 2, bottom - h);
                var p2 = new Vector2(anchor.X + w / 2, bottom);
                var split = p1.X + leftW;
                Canvas.DrawBox(p1, new Vector2(split, p2.Y), accent.Darken(0.15f).WithAlpha(alpha), 3f);
                Canvas.DrawBox(new Vector2(split - 3, p1.Y), p2, bg, 3f);
                Canvas.DrawFrame(p1, p2, frame, 3f, 1, 0);
                if (distText != null) Canvas.DrawText(distText, new Vector2(p1.X + 6, p1.Y + 3), new Color(20, 15, 10, 255).WithAlpha(alpha));
                else Canvas.DrawConvexPolyFilled(Diamond(new Vector2(p1.X + leftW / 2, (p1.Y + p2.Y) / 2), 3.5f), new Color(20, 15, 10, 255).WithAlpha(alpha));
                Canvas.DrawText(text, new Vector2(split + 7, p1.Y + 3), textColor.WithAlpha(alpha));
                Canvas.DrawConvexPolyFilled([new Vector2(anchor.X - 4, bottom), new Vector2(anchor.X + 4, bottom), new Vector2(anchor.X, bottom + 4)], frame);
                break;
            }
            case BadgeStyle.Minimal:
            {
                var full = distText != null ? $"{text}  {distText}" : text;
                var size = Canvas.MeasureText(full);
                DrawOutlinedText(full, new Vector2(anchor.X - size.X / 2, bottom - size.Y), accent.Brighten(0.45f), alpha);
                break;
            }
        }
    }
    private void DrawOffscreenArrows()
    {
        if (!Settings.Markers.OffscreenArrows || _offscreen.Count == 0) return;

        var inner = _rect;
        inner.Inflate(-40, -40);
        var center = new Vector2(inner.Center.X, inner.Center.Y);
        var pulse = 0.75f + 0.25f * Anim.Wave(1.6f);
        foreach (var (pos, color, distance) in _offscreen)
        {
            var delta = pos - center;
            if (delta.LengthSquared() < 1) continue;
            var dir = Vector2.Normalize(delta);
            var tx = dir.X > 0 ? (inner.Right - center.X) / dir.X : dir.X < 0 ? (inner.Left - center.X) / dir.X : float.MaxValue;
            var ty = dir.Y > 0 ? (inner.Bottom - center.Y) / dir.Y : dir.Y < 0 ? (inner.Top - center.Y) / dir.Y : float.MaxValue;
            // nudges towards the target like a beckoning hand
            var at = center + dir * (MathF.Min(tx, ty) - 3 + 3 * MathF.Sin(Anim.Now * 4f));
            var perp = new Vector2(-dir.Y, dir.X);

            Vector2[] Arrow(float grow) =>
            [
                at + dir * (11 + grow),
                at - dir * (6 + grow) + perp * (8 + grow),
                at - dir * 2,
                at - dir * (6 + grow) - perp * (8 + grow),
            ];

            // the arrow is concave, so draw it as two triangles
            var outline = Arrow(1.5f);
            var body = Arrow(0);
            foreach (var (poly, c) in new[] { (outline, Shadow.WithAlpha(0.8f * pulse)), (body, color.WithAlpha(pulse)) })
            {
                Canvas.DrawConvexPolyFilled([poly[0], poly[1], poly[2]], c);
                Canvas.DrawConvexPolyFilled([poly[0], poly[2], poly[3]], c);
            }

            if (distance > 0)
            {
                var text = distance.ToString();
                var size = Canvas.MeasureText(text);
                var textPos = at - dir * 26 - size / 2;
                DrawPanel(textPos - new Vector2(4, 1), textPos + size + new Vector2(4, 1), 1f);
                Canvas.DrawText(text, textPos, Settings.Markers.LabelTextColor.Value);
            }
        }
    }

    #endregion

    #region Legend

    private readonly record struct LegendEntry(RouteState Route, string Name, int Distance);

    private readonly Dictionary<string, LegendEntry> _closestRoutes = new();
    private readonly List<LegendEntry> _legendEntries = [];

    private void DrawLegend()
    {
        var s = Settings.Legend;
        if (!s.Enable || _routes.IsEmpty) return;

        _closestRoutes.Clear();
        foreach (var (key, route) in _routes)
        {
            if (route.Path is not { } path || !float.IsNaN(route.CompletedAt)) continue;
            if (!_closestRoutes.TryGetValue(key.PointId, out var previous) || previous.Distance > path.Count)
                _closestRoutes[key.PointId] = new LegendEntry(route, route.Name, path.Count);
        }

        _legendEntries.Clear();
        _legendEntries.AddRange(_closestRoutes.Values);
        _legendEntries.Sort(static (a, b) =>
        {
            var distance = a.Distance.CompareTo(b.Distance);
            return distance != 0 ? distance : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });
        var count = Math.Clamp(s.MaxRows.Value, 0, _legendEntries.Count);
        if (count > 0) DrawLegendPanel(_legendEntries, count, new Vector2(s.PositionX.Value, s.PositionY.Value), _dt);
        _legendEntries.Clear();
        _closestRoutes.Clear();
    }

    /// <summary>The legend box at <paramref name="origin"/>; also used by the menu preview. Returns its size.</summary>
    private Vector2 DrawLegendPanel(IReadOnlyList<LegendEntry> entries, int count, Vector2 origin, float dt)
    {
        var s = Settings.Legend;

        // distances roll smoothly instead of ticking every cell
        var animate = Settings.Animation.LegendAnimation.Value;
        var follow = 1 - MathF.Exp(-dt * 6f);
        var nameWidth = 0f;
        var distWidth = 0f;
        var maxShown = 0f;
        for (var i = 0; i < count; i++)
        {
            var (route, name, actual) = entries[i];
            route.ShownDistance = !animate || float.IsNaN(route.ShownDistance)
                ? actual
                : route.ShownDistance + (actual - route.ShownDistance) * follow;
            maxShown = MathF.Max(maxShown, route.ShownDistance);
            nameWidth = MathF.Max(nameWidth, Canvas.MeasureText(name).X);
            if (s.ShowDistance)
                distWidth = MathF.Max(distWidth, Canvas.MeasureText(((int)MathF.Round(route.ShownDistance)).ToString()).X + 14);
        }

        var style = Styles.Get<LegendStyle>(s.Type, Styles.LegendNames);
        var compact = style == LegendStyle.Compact;
        var progress = style == LegendStyle.Progress;
        // roomy rows: text, then (Progress) a bar, then air before the next entry
        var rowHeight = (compact ? 22f : progress ? 42f : 27f) * s.RowSpacing.Value;
        var pad = compact ? 8f : 12f;
        var title = T("Точки", "Points");
        var titleSize = Canvas.MeasureText(title);
        var titleHeight = compact ? 0 : titleSize.Y + 10;
        var width = MathF.Max(nameWidth + distWidth + 30, titleSize.X + 60) + pad * 2;
        var height = pad * 2 + titleHeight + count * rowHeight;
        var p2 = origin + new Vector2(width, height);

        // panel
        switch (style)
        {
            case LegendStyle.Compact:
                Canvas.DrawBox(origin, p2, Settings.Markers.LabelBackground.Value.WithAlpha(0.6f), 4f);
                break;
            case LegendStyle.Scroll:
            {
                DrawPanel(origin, p2, 1f);
                var inner = Settings.Markers.FrameColor.Value.Darken(0.35f).WithAlpha(0.8f);
                Canvas.DrawFrame(origin + new Vector2(3, 3), p2 - new Vector2(3, 3), inner, 1);
                foreach (var corner in new[] { origin, new Vector2(p2.X, origin.Y), p2, new Vector2(origin.X, p2.Y) })
                    Canvas.DrawConvexPolyFilled(Diamond(corner, 3f), PoeColors.Gold);
                break;
            }
            default:
                DrawPanel(origin, p2, 1f);
                break;
        }

        // title
        if (!compact)
        {
            var titlePos = origin + new Vector2((width - titleSize.X) / 2, pad - 2);
            Canvas.DrawText(title, titlePos, PoeColors.PaleGold);
            var gold = PoeColors.Gold.WithAlpha(0.55f + 0.25f * Anim.Wave(5f));
            var clear = PoeColors.Gold.WithAlpha(0);
            var mid = origin.X + width / 2;
            if (style == LegendStyle.Scroll)
            {
                // ornaments flanking the title
                var y = titlePos.Y + titleSize.Y / 2;
                Canvas.DrawRectFilledMultiColor(new Vector2(origin.X + pad + 4, y), new Vector2(titlePos.X - 8, y + 1), clear, gold, gold, clear);
                Canvas.DrawRectFilledMultiColor(new Vector2(titlePos.X + titleSize.X + 8, y), new Vector2(p2.X - pad - 4, y + 1), gold, clear, clear, gold);
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(titlePos.X - 5, y + 0.5f), 2.2f), PoeColors.Gold);
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(titlePos.X + titleSize.X + 5, y + 0.5f), 2.2f), PoeColors.Gold);
            }
            else
            {
                var dividerY = origin.Y + pad + titleSize.Y + 2;
                Canvas.DrawRectFilledMultiColor(new Vector2(origin.X + pad, dividerY), new Vector2(mid, dividerY + 1), clear, gold, gold, clear);
                Canvas.DrawRectFilledMultiColor(new Vector2(mid, dividerY), new Vector2(p2.X - pad, dividerY + 1), gold, clear, clear, gold);
                Canvas.DrawConvexPolyFilled(Diamond(new Vector2(mid, dividerY + 0.5f), 2.5f), PoeColors.Gold);
            }
        }

        for (var i = 0; i < count; i++)
        {
            var (route, name, _) = entries[i];
            var appear = Anim.EaseOutCubic((Anim.Now - route.CreatedAt) / 0.4f);
            var y = origin.Y + pad + titleHeight + i * rowHeight;
            var x = origin.X + pad + (1 - appear) * 10;
            var color = route.Color();
            var lineHeight = progress ? 22f : rowHeight;

            if (style == LegendStyle.Scroll && i % 2 == 1)
                Canvas.DrawBox(new Vector2(origin.X + 5, y), new Vector2(p2.X - 5, y + rowHeight), new Color(255, 230, 180, 8));

            if (animate && i == 0)
            {
                // the closest target gets a softly glowing row
                var glow = (0.08f + 0.07f * Anim.Wave(2.2f)) * appear;
                Canvas.DrawRectFilledMultiColor(new Vector2(origin.X + 3, y), new Vector2(p2.X - 3, y + rowHeight - 2),
                    color.WithAlpha(glow * 2), color.WithAlpha(0), color.WithAlpha(0), color.WithAlpha(glow * 2));
            }

            var icon = new Vector2(x + 6, y + lineHeight / 2 - 1);
            var iconAngle = animate && i == 0 ? MathF.Sin(Anim.Now * 2f) * 0.25f : 0f;
            var iconSize = compact ? 3f : 3.8f;
            Canvas.DrawConvexPolyFilled(Diamond(icon, iconSize + 1.2f, iconAngle), Shadow.WithAlpha(0.8f * appear));
            Canvas.DrawConvexPolyFilled(Diamond(icon, iconSize, iconAngle), color.WithAlpha(appear));
            var textY = y + (lineHeight - Canvas.MeasureText(name).Y) / 2 - 1;
            Canvas.DrawText(name, new Vector2(x + 18, textY), Settings.Markers.LabelTextColor.Value.WithAlpha(appear));

            if (s.ShowDistance)
            {
                var text = ((int)MathF.Round(route.ShownDistance)).ToString();
                var tw = Canvas.MeasureText(text).X;
                Canvas.DrawText(text, new Vector2(p2.X - pad - tw, textY), new Color(150, 135, 105, 255).WithAlpha(appear));
            }

            if (progress)
            {
                // the closer the target, the fuller the bar
                var closeness = maxShown <= 0 ? 1 : Math.Clamp(1 - route.ShownDistance / (maxShown * 1.15f), 0.06f, 1f);
                var b1 = new Vector2(x + 18, y + lineHeight + 3);
                var b2 = new Vector2(p2.X - pad, b1.Y + 5);
                Canvas.DrawBox(b1, b2, new Color(0, 0, 0, 140), 2f);
                var fillEnd = b1.X + (b2.X - b1.X) * closeness * appear;
                Canvas.DrawRectFilledMultiColor(b1, new Vector2(fillEnd, b2.Y),
                    color.Darken(0.3f).WithAlpha(0.9f), color.WithAlpha(0.95f), color.WithAlpha(0.95f), color.Darken(0.3f).WithAlpha(0.9f));
                Canvas.DrawBox(new Vector2(fillEnd - 1, b1.Y - 1), new Vector2(fillEnd + 1, b2.Y + 1), color.Brighten(0.5f).WithAlpha(appear));
            }
        }

        return p2 - origin;
    }

    #endregion
}
