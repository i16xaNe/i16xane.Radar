using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GameOffsets.Native;

namespace I16xaNeRadar;

/// <summary>
/// Shortest paths on the walkable grid. The first request for a target floods the map from it (Dijkstra, 8 directions)
/// and keeps one byte per cell: the step that leads towards the target. Every later path to that target, from wherever
/// the player stands, is then just a walk along those steps.
/// </summary>
public sealed class PathFinder
{
    // the eight steps, clockwise; odd ones are diagonal
    private static readonly int[] StepX = [0, 1, 1, 1, 0, -1, -1, -1];
    private static readonly int[] StepY = [1, 1, 0, -1, -1, -1, 0, 1];
    private const float DiagonalCost = 1.41421354f;

    private readonly bool[] _walkable;
    private readonly int _width;
    private readonly int _height;

    /// <summary>Target -> for every cell, 1 + the index of the step towards the target; 0 = no way from there.</summary>
    private readonly ConcurrentDictionary<Vector2i, byte[]> _fields = new();

    public PathFinder(int[][] grid, int[] pathableValues)
    {
        _height = grid.Length;
        _width = _height == 0 ? 0 : grid[0].Length;
        _walkable = new bool[_width * _height];
        var pathable = new bool[pathableValues.Length == 0 ? 0 : Math.Max(0, pathableValues.Max()) + 1];
        foreach (var value in pathableValues)
            if (value >= 0) pathable[value] = true;

        for (var y = 0; y < _height; y++)
        {
            var row = grid[y];
            var count = Math.Min(_width, row.Length);
            for (var x = 0; x < count; x++)
            {
                var value = row[x];
                _walkable[y * _width + x] = (uint)value < (uint)pathable.Length && pathable[value];
            }
        }
    }

    private bool Inside(Vector2i cell) => cell.X >= 0 && cell.X < _width && cell.Y >= 0 && cell.Y < _height;

    /// <summary>
    /// Floods the map from <paramref name="target"/>. Yields the path from <paramref name="start"/> as soon as the flood
    /// reaches it, then the same path every 100 ms so the caller can stop the scan; an empty list means "not found yet".
    /// Yields nothing when the map is already flooded for this target: <see cref="FindPath"/> answers at once then.
    /// </summary>
    public IEnumerable<List<Vector2i>> RunFirstScan(Vector2i start, Vector2i target)
    {
        if (_fields.ContainsKey(target) || !Inside(target)) yield break;

        // own arrays per scan: two scans of one target never share state, the finished one just publishes its result
        var cells = _width * _height;
        var distance = new float[cells];
        Array.Fill(distance, float.PositiveInfinity);
        var steps = new byte[cells];
        var queue = new PriorityQueue<int, float>();
        var targetIndex = target.Y * _width + target.X;
        var startIndex = Inside(start) ? start.Y * _width + start.X : -1;
        distance[targetIndex] = 0;
        queue.Enqueue(targetIndex, 0);

        var path = new List<Vector2i>();
        var found = false;
        var clock = Stopwatch.StartNew();
        while (queue.TryDequeue(out var cell, out var cellDistance))
        {
            // a cell is queued again whenever a shorter way to it turns up; the longer entries are skipped here
            if (cellDistance > distance[cell]) continue;

            if (!found && cell == startIndex)
            {
                // everything on the way from here to the target is already final
                found = true;
                path = Walk(steps, start, target, true);
                yield return path;
            }

            var x = cell % _width;
            var y = cell / _width;
            for (var k = 0; k < 8; k++)
            {
                var nx = x + StepX[k];
                var ny = y + StepY[k];
                if (nx < 0 || nx >= _width || ny < 0 || ny >= _height) continue;
                var next = ny * _width + nx;
                if (!_walkable[next]) continue;
                var nextDistance = cellDistance + ((k & 1) == 0 ? 1f : DiagonalCost);
                if (nextDistance >= distance[next]) continue;
                distance[next] = nextDistance;
                steps[next] = (byte)(1 + ((k + 4) & 7)); // the step back to this cell
                queue.Enqueue(next, nextDistance);
            }

            if (clock.ElapsedMilliseconds > 100)
            {
                yield return path;
                clock.Restart();
            }
        }

        _fields[target] = steps;
    }

    /// <summary>The cells from <paramref name="start"/> (not included) to the target, or null when there is no way or the map is not flooded yet.</summary>
    public List<Vector2i> FindPath(Vector2i start, Vector2i target) =>
        _fields.TryGetValue(target, out var steps) && Inside(start) ? Walk(steps, start, target, false) : null;

    private List<Vector2i> Walk(byte[] steps, Vector2i start, Vector2i target, bool includeStart)
    {
        var path = new List<Vector2i>();
        if (includeStart) path.Add(start);
        var x = start.X;
        var y = start.Y;
        // the bound only guards against a broken field: a real path never visits a cell twice
        for (var guard = steps.Length; guard > 0 && (x != target.X || y != target.Y); guard--)
        {
            var step = steps[y * _width + x];
            if (step == 0) return null;
            x += StepX[step - 1];
            y += StepY[step - 1];
            path.Add(new Vector2i(x, y));
        }

        return path;
    }
}
