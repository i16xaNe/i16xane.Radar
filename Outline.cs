using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ExileCore;
using GameOffsets.Native;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Configuration = SixLabors.ImageSharp.Configuration;

namespace I16xaNeRadar;

/// <summary>
/// Builds the map contour as three white alpha-mask textures (edge, glow, fill).
/// Colours and intensities are applied as a tint when drawing, so changing them is free;
/// geometry changes are debounced and rebuilt on a worker thread, reusing cached stages.
/// </summary>
public partial class I16xaNeRadar
{
    private const string EdgeTexture = "i16xane_radar_edge";
    private const string GlowTexture = "i16xane_radar_glow";
    private const string FillTexture = "i16xane_radar_fill";
    private const float RebuildDelay = 0.35f;

    private (string Name, Image<Rgba32> Image)[] _pendingTextures;
    private bool _rebuildRequested;
    private float _rebuildRequestedAt;
    private bool _building;
    private float _textureShownAt = float.NegativeInfinity;
    private float _areaScannedAt = float.NegativeInfinity;
    private bool _outlineReady;
    private OutlineCache _outlineCache = new();
    private static readonly Configuration MaskConfiguration = CreateMaskConfiguration();

    private readonly record struct OutlineParams(OutlineStyle Style, int EdgeThickness, float GlowRadius, float InnerShade, bool HeightAdjust, int MaxDimension);

    private sealed class OutlineCache
    {
        public int[][] Terrain;
        public bool HeightAdjust;
        public int W, H;
        public byte[] Dist; // 4-neighbour distance from walkable cell to the nearest wall, capped
        public float[] LineHalf; // half-res wall line, the source of both blurs
        public float[] WalkHalf; // half-res walkable area
        public float[] InnerHalf; // wide blur of the wall line, used for the fill gradient
        public float GlowRadius = float.NaN;
        public float[] GlowHalf;
    }

    /// <summary>Ask for a rebuild; slider drags only cause one rebuild after the value settles.</summary>
    private void QueueOutlineTexture(bool immediate = false)
    {
        lock (_areaLock)
        {
            _rebuildRequestedAt = immediate ? float.NegativeInfinity : Anim.Now;
            if (immediate) _areaScannedAt = Anim.Now;
            _rebuildRequested = true;
        }
    }

    private void InvalidateOutline()
    {
        DisposeTextures(_pendingTextures);
        _pendingTextures = null;
        _outlineReady = false;
        _rebuildRequested = false;
        _textureShownAt = _areaScannedAt = float.NegativeInfinity;
        _outlineCache = new OutlineCache();
    }

    private void DisposeOutlineTextures()
    {
        if (Graphics == null) return;
        foreach (var name in new[] { EdgeTexture, GlowTexture, FillTexture })
        {
            if (Graphics.HasImage(name)) Graphics.DisposeTexture(name);
            if (Graphics.HasImage(name + PreviewSuffix)) Graphics.DisposeTexture(name + PreviewSuffix);
        }
    }

    /// <summary>Called on the render thread.</summary>
    private void TickOutlineBuild()
    {
        lock (_areaLock)
        {
            if (!_rebuildRequested || _building || !Settings.Outline.Enable || Anim.Now - _rebuildRequestedAt < RebuildDelay) return;
            if (_processedTerrainData is not { } terrain || _areaDimensions is not { } dims) return;

            _building = true;
            _rebuildRequested = false;
            var o = Settings.Outline;
            var p = new OutlineParams(Styles.Get<OutlineStyle>(o.Type, Styles.OutlineNames), o.EdgeThickness.Value,
                o.GlowRadius.Value, o.InnerShade.Value, o.HeightAdjust.Value, o.MaximumTextureDimension.Value);
            var cache = _outlineCache;
            var heights = _heightData;
            _ = Task.Run(() =>
            {
                try
                {
                    var images = BuildOutlineTextures(cache, terrain, heights, dims, p);
                    lock (_areaLock)
                    {
                        if (cache != _outlineCache) DisposeTextures(images);
                        else
                        {
                            DisposeTextures(_pendingTextures);
                            _pendingTextures = images;
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugWindow.LogError($"i16xaNe.Radar: failed to build map texture: {ex}");
                }
                finally
                {
                    lock (_areaLock) _building = false;
                }
            });
        }
    }

    /// <summary>Called on the render thread.</summary>
    private void UploadPendingTexture()
    {
        lock (_areaLock)
        {
            if (_pendingTextures is not { } images) return;
            _pendingTextures = null;
            try
            {
                UploadTextures(images);
                if (!_outlineReady) _textureShownAt = Anim.Now;
                _outlineReady = true;
            }
            catch (Exception ex)
            {
                _outlineReady = false;
                DebugWindow.LogError($"i16xaNe.Radar: failed to upload map texture: {ex}");
            }
        }
    }

    private void UploadTextures((string Name, Image<Rgba32> Image)[] images)
    {
        try
        {
            foreach (var (name, image) in images) Graphics.AddOrUpdateImage(name, image);
        }
        finally
        {
            DisposeTextures(images);
        }
    }

    private static void DisposeTextures((string, Image<Rgba32>)[] images)
    {
        if (images == null) return;
        foreach (var (_, image) in images) image?.Dispose();
    }

    /// <summary>The three mask textures of a level. <paramref name="suffix"/> is appended to their names: the menu preview builds its own set.</summary>
    private static (string, Image<Rgba32>)[] BuildOutlineTextures(OutlineCache cache, int[][] terrain, float[][] heights, Vector2i dims, OutlineParams p,
        string suffix = "")
    {
        var w = dims.X;
        var h = dims.Y;
        if (!ReferenceEquals(cache.Terrain, terrain) || cache.HeightAdjust != p.HeightAdjust || cache.W != w || cache.H != h)
        {
            var mask = BuildMask(terrain, heights, w, h, p.HeightAdjust);
            cache.Dist = BuildWallDistance(mask, w, h, 12);
            // the stages below depend only on the level, so a change of style, thickness or glow reuses them
            cache.LineHalf = Downsample(cache.Dist, w, h, out var hw, out var hh);
            cache.WalkHalf = Downsample(mask, w, h, out _, out _);
            cache.InnerHalf = Blur(cache.LineHalf, hw, hh, 3f, 2f);
            cache.GlowRadius = float.NaN;
            cache.Terrain = terrain;
            cache.HeightAdjust = p.HeightAdjust;
            cache.W = w;
            cache.H = h;
        }

        var hwF = (w + 1) / 2;
        var hhF = (h + 1) / 2;
        if (cache.GlowRadius != p.GlowRadius)
        {
            cache.GlowHalf = p.GlowRadius > 0.05f
                ? Blur(cache.LineHalf, hwF, hhF, MathF.Max(0.5f, p.GlowRadius / 2), 2f)
                : new float[hwF * hhF];
            cache.GlowRadius = p.GlowRadius;
        }

        var edge = BuildEdge(cache.Dist, w, h, p.Style, p.EdgeThickness);
        var edgeSoft = Blur(edge, w, h, 0.6f, 1f);

        var walkHalf = cache.WalkHalf;
        var inner = cache.InnerHalf;
        var fill = new float[walkHalf.Length];
        Parallel.For(0, hhF, y =>
        {
            for (var x = 0; x < hwF; x++)
            {
                var i = y * hwF + x;
                // denser near walls, see-through in the middle of wide areas
                fill[i] = walkHalf[i] * (1 - p.InnerShade + p.InnerShade * (0.25f + 0.75f * inner[i]));
            }
        });

        var images = new (string, Image<Rgba32>)[3];
        try
        {
            images[0] = (EdgeTexture + suffix, MakeMaskImage(edgeSoft, w, h, p.MaxDimension));
            images[1] = (GlowTexture + suffix, MakeMaskImage(cache.GlowHalf, hwF, hhF, p.MaxDimension));
            images[2] = (FillTexture + suffix, MakeMaskImage(fill, hwF, hhF, p.MaxDimension));
            return images;
        }
        catch
        {
            DisposeTextures(images);
            throw;
        }
    }

    private static byte[] BuildMask(int[][] terrain, float[][] heights, int w, int h, bool heightAdjust)
    {
        // 0 = unknown (hole left by height projection), 1 = walkable, 2 = blocked
        var raw = new byte[checked(w * h)];
        if (!heightAdjust || heights == null)
        {
            Parallel.For(0, h, y =>
            {
                var row = y < terrain.Length ? terrain[y] : null;
                var present = Math.Min(w, row?.Length ?? 0);
                for (var x = 0; x < present; x++) raw[y * w + x] = row[x] == 0 ? (byte)2 : (byte)1;
                Array.Fill(raw, (byte)2, y * w + present, w - present);
            });
            return raw;
        }

        // Projected rows can land on the same cell. Prefer walkable cells consistently.
        for (var y = 0; y < Math.Min(h, terrain.Length); y++)
        {
            if (terrain[y] is not { } row) continue;
            var heightRow = y < heights.Length ? heights[y] : null;
            for (var x = 0; x < Math.Min(w, row.Length); x++)
            {
                var heightX = x & ~1;
                var z = heightRow != null && heightX < heightRow.Length ? heightRow[heightX] : 0;
                var off = float.IsFinite(z) ? (int)(z / GridToWorldMultiplier / 2) : 0;
                var tx = x - off;
                var ty = y - off;
                if ((uint)tx >= (uint)w || (uint)ty >= (uint)h) continue;
                var index = ty * w + tx;
                if (row[x] != 0) raw[index] = 1;
                else if (raw[index] == 0) raw[index] = 2;
            }
        }

        var mask = new byte[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (raw[i] != 0)
                {
                    mask[i] = raw[i];
                    continue;
                }

                int walk = 0, block = 0;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || xx >= w || yy < 0 || yy >= h) continue;
                    var v = raw[yy * w + xx];
                    if (v == 1) walk++;
                    else if (v == 2) block++;
                }

                mask[i] = walk > block ? (byte)1 : (byte)2;
            }
        });
        return mask;
    }

    /// <summary>Multi-source BFS from the walls; 0 = wall, 1 = walkable cell touching a wall, ... up to cap.</summary>
    private static byte[] BuildWallDistance(byte[] mask, int w, int h, byte cap)
    {
        var dist = new byte[mask.Length];
        var queue = new Queue<int>();
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 2) continue;
            dist[i] = byte.MaxValue;
            int x = i % w, y = i / w;
            if (x > 0 && mask[i - 1] == 2 || x < w - 1 && mask[i + 1] == 2 || y > 0 && mask[i - w] == 2 || y < h - 1 && mask[i + w] == 2)
            {
                dist[i] = 1;
                queue.Enqueue(i);
            }
        }

        while (queue.TryDequeue(out var i))
        {
            var next = (byte)(dist[i] + 1);
            if (next > cap) continue;
            int x = i % w, y = i / w;
            void Visit(int j)
            {
                if (dist[j] != byte.MaxValue) return;
                dist[j] = next;
                queue.Enqueue(j);
            }

            if (x > 0) Visit(i - 1);
            if (x < w - 1) Visit(i + 1);
            if (y > 0) Visit(i - w);
            if (y < h - 1) Visit(i + w);
        }

        return dist;
    }

    private static float[] BuildEdge(byte[] dist, int w, int h, OutlineStyle style, int thickness)
    {
        var edge = new float[dist.Length];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var d = dist[i];
                if (d == 0 || d == byte.MaxValue) continue;
                var onWall = d <= thickness;
                edge[i] = style switch
                {
                    // second, thinner line a few cells inside the walkable area
                    OutlineStyle.Double => onWall ? 1f : d == thickness + 3 ? 0.65f : 0f,
                    // irregular dashes: random on/off per 3x3 block so no direction turns solid
                    OutlineStyle.Dashed => onWall && (Hash(x / 3, y / 3) & 1) == 0 ? 1f : 0f,
                    _ => onWall ? 1f : 0f,
                };
            }
        });
        return edge;
    }

    private static uint Hash(int x, int y)
    {
        var h = (uint)(x * 73856093) ^ (uint)(y * 19349663);
        h ^= h >> 13;
        h *= 0x5bd1e995;
        return h ^ (h >> 15);
    }

    private static float[] Downsample(byte[] src, int w, int h, out int hw, out int hh)
    {
        var dw = hw = (w + 1) / 2;
        var dh = hh = (h + 1) / 2;
        var dst = new float[dw * dh];
        Parallel.For(0, dh, y =>
        {
            for (var x = 0; x < dw; x++)
            {
                float sum = 0;
                var count = 0;
                for (var sy = y * 2; sy < Math.Min(h, y * 2 + 2); sy++)
                for (var sx = x * 2; sx < Math.Min(w, x * 2 + 2); sx++)
                {
                    if (src[sy * w + sx] == 1) sum++;
                    count++;
                }

                dst[y * dw + x] = sum / count;
            }
        });
        return dst;
    }

    private static Image<Rgba32> MakeMaskImage(float[] alpha, int w, int h, int maxDimension)
    {
        var image = new Image<Rgba32>(MaskConfiguration, w, h);
        try
        {
            image.ProcessPixelRows(accessor =>
            {
                for (var y = 0; y < h; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (var x = 0; x < w; x++)
                        row[x] = new Rgba32(255, 255, 255, (byte)(Anim.Clamp01(alpha[y * w + x]) * 255));
                }
            });
            if (Math.Max(w, h) <= maxDimension) return image;

            var scale = maxDimension / (float)Math.Max(w, h);
            image.Mutate(MaskConfiguration, c => c.Resize(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale))));
            var contiguous = image.Clone(MaskConfiguration);
            image.Dispose();
            return contiguous;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static Configuration CreateMaskConfiguration()
    {
        var configuration = Configuration.Default.Clone();
        configuration.PreferContiguousImageBuffers = true;
        return configuration;
    }

    /// <summary>
    /// Separable gaussian blur, normalised so that a 1-cell-wide line of value 1 peaks at ~1,
    /// then multiplied by <paramref name="gain"/>.
    /// </summary>
    private static float[] Blur(float[] src, int w, int h, float sigma, float gain)
    {
        var radius = Math.Max(1, (int)MathF.Ceiling(sigma * 3));
        var kernel = new float[radius * 2 + 1];
        var sum = 0f;
        for (var i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = MathF.Exp(-i * i / (2 * sigma * sigma));
            sum += kernel[i + radius];
        }

        for (var i = 0; i < kernel.Length; i++) kernel[i] /= sum;
        var norm = gain / kernel[radius];

        var tmp = new float[src.Length];
        Parallel.For(0, h, y =>
        {
            var o = y * w;
            for (var x = 0; x < w; x++)
            {
                var acc = 0f;
                for (var k = -radius; k <= radius; k++)
                {
                    var xx = x + k;
                    if (xx < 0 || xx >= w) continue;
                    acc += src[o + xx] * kernel[k + radius];
                }

                tmp[o + x] = acc;
            }
        });

        // vertical pass row by row to stay cache friendly
        var dst = new float[src.Length];
        Parallel.For(0, h, y =>
        {
            var o = y * w;
            for (var k = -radius; k <= radius; k++)
            {
                var yy = y + k;
                if (yy < 0 || yy >= h) continue;
                var weight = kernel[k + radius];
                var ro = yy * w;
                for (var x = 0; x < w; x++)
                {
                    dst[o + x] += tmp[ro + x] * weight;
                }
            }

            for (var x = 0; x < w; x++)
            {
                dst[o + x] = MathF.Min(1, dst[o + x] * norm);
            }
        });
        return dst;
    }
}
