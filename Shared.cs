using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Text.RegularExpressions;
using ExileCore.PoEMemory.MemoryObjects;
using GameOffsets.Native;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

internal readonly record struct Room(int MinX, int MaxX, int MinY, int MaxY)
{
    public Vector2i Centre => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);
}

internal readonly record struct MarkerKey(string PointId, Vector2 Location);

/// <summary>Where a custom point was found in the current zone.</summary>
public class PointLocations
{
    public CustomPoint Point { get; init; }
    public Vector2[] Locations { get; init; }
}

/// <summary>
/// A live route to one spot of a point. Path is swapped atomically by the pathfinding task.
/// </summary>
public class RouteState
{
    public volatile List<Vector2i> Path;

    /// <summary>Read live from the point, so a rename shows at once.</summary>
    public Func<string> NameSource { get; init; }

    public string Name => NameSource?.Invoke() ?? "";
    public Func<Color> Color { get; init; }
    public float CreatedAt { get; set; } = float.NaN;
    internal CancellationTokenSource Cancellation;
    internal Entity WatchedEntity;
    internal volatile float CompletedAt = float.NaN;

    // render-thread state for smoothing and animations
    public PathGeometry Geometry;
    public readonly PathDisplay MapDisplay = new();
    public readonly PathDisplay WorldDisplay = new();
    public float ShownDistance = float.NaN;
    public bool IsNear;
    public float NearAt = float.NegativeInfinity;
}

/// <summary>
/// Where the points of a drawn path were last frame, by their number counted from the target; the line glides from there.
/// Two dictionaries swapped every frame, so drawing a path does not allocate a new one each time.
/// </summary>
public sealed class PathDisplay
{
    public Dictionary<int, Vector2> Shown = new();
    public Dictionary<int, Vector2> Spare = new();
}

/// <summary>Per-path lookup tables, rebuilt only when the pathfinder hands over a new path.</summary>
public sealed class PathGeometry
{
    public List<Vector2i> Path;
    public float[] Suffix;  // walking distance from cell i to the target
    public float[] PrefixX; // running sums for O(1) window averages
    public float[] PrefixY;

    public static PathGeometry For(RouteState route, List<Vector2i> path)
    {
        if (route.Geometry is { } cached && ReferenceEquals(cached.Path, path)) return cached;

        var n = path.Count;
        var g = new PathGeometry { Path = path, Suffix = new float[n], PrefixX = new float[n + 1], PrefixY = new float[n + 1] };
        for (var i = 0; i < n; i++)
        {
            g.PrefixX[i + 1] = g.PrefixX[i] + path[i].X;
            g.PrefixY[i + 1] = g.PrefixY[i] + path[i].Y;
        }

        for (var i = n - 2; i >= 0; i--)
        {
            var dx = path[i + 1].X - path[i].X;
            var dy = path[i + 1].Y - path[i].Y;
            g.Suffix[i] = g.Suffix[i + 1] + MathF.Sqrt(dx * dx + dy * dy);
        }

        route.Geometry = g;
        return g;
    }
}

public static class Anim
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    public static float Now => (float)Clock.Elapsed.TotalSeconds;

    public static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
    public static float EaseOutCubic(float t) => 1 - MathF.Pow(1 - Clamp01(t), 3);

    public static float EaseOutBack(float t)
    {
        t = Clamp01(t);
        const float c1 = 1.70158f;
        const float c3 = c1 + 1;
        return 1 + c3 * MathF.Pow(t - 1, 3) + c1 * MathF.Pow(t - 1, 2);
    }

    /// <summary>0..1 triangle-free smooth wave with the given period in seconds.</summary>
    public static float Wave(float period, float phase = 0) => 0.5f + 0.5f * MathF.Sin((Now / period + phase) * MathF.Tau);

    public static Color WithAlpha(this Color c, float alphaMultiplier) =>
        new Color(c.R, c.G, c.B, (byte)Math.Clamp(c.A * alphaMultiplier, 0, 255));

    public static Color Darken(this Color c, float amount) =>
        new Color((byte)(c.R * (1 - amount)), (byte)(c.G * (1 - amount)), (byte)(c.B * (1 - amount)), c.A);

    public static Color Brighten(this Color c, float amount) =>
        new Color((byte)(c.R + (255 - c.R) * amount), (byte)(c.G + (255 - c.G) * amount), (byte)(c.B + (255 - c.B) * amount), c.A);
}

public enum OutlineStyle { Glow, Line, Double, Dashed, Embossed, Silhouette }

public enum PathLineStyle { Solid, Dashed, Dotted, Double, Glow }

public enum PathFlowStyle { None, Dots, Chevrons, Arrows, Pulse }

public enum BadgeStyle { Plate, Scroll, Pill, Tag, Minimal }

public enum LegendStyle { Classic, Scroll, Compact, Progress }

public static class Extensions
{
    public static Vector2i Truncate(this Vector2 v) => new Vector2i((int)v.X, (int)v.Y);

    /// <summary>A mask with * (anything) and ? (one character) as a regex over the whole string, ignoring case.</summary>
    public static Regex ToLikeRegex(this string pattern) =>
        new(@"\A" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
