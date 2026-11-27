using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using GameOffsets.Native;

namespace I16xaNeRadar;

/// <summary>Reverse Dijkstra on the walkable grid. Each active target shares a field of steps towards it.</summary>
internal sealed class PathFinder
{
    private static readonly int[] StepX = [0, 1, 1, 1, 0, -1, -1, -1];
    private static readonly int[] StepY = [1, 1, 0, -1, -1, -1, 0, 1];
    private const float DiagonalCost = 1.41421354f;

    private readonly bool[] _walkable;
    private readonly int _width;
    private readonly int _height;
    private readonly Dictionary<Vector2i, Field> _fields = new();

    internal sealed class Field(Vector2i target)
    {
        internal readonly Vector2i Target = target;
        internal readonly SemaphoreSlim Scan = new(1, 1);
        internal byte[] Steps;
        internal int Users;
    }

    public PathFinder(int[][] grid, Vector2i dims)
    {
        _width = dims.X;
        _height = dims.Y;
        _walkable = new bool[checked(_width * _height)];
        for (var y = 0; y < Math.Min(_height, grid.Length); y++)
        {
            if (grid[y] is not { } row) continue;
            var count = Math.Min(_width, row.Length);
            for (var x = 0; x < count; x++)
                _walkable[y * _width + x] = row[x] is >= 1 and <= 5;
        }
    }

    public Field OpenField(Vector2i target)
    {
        lock (_fields)
        {
            if (!_fields.TryGetValue(target, out var field)) _fields[target] = field = new Field(target);
            field.Users++;
            return field;
        }
    }

    public void CloseField(Field field)
    {
        lock (_fields)
        {
            if (--field.Users != 0) return;
            _fields.Remove(field.Target);
            field.Scan.Dispose();
        }
    }

    private bool Inside(Vector2i cell) => (uint)cell.X < (uint)_width && (uint)cell.Y < (uint)_height;
    private int Index(Vector2i cell) => cell.Y * _width + cell.X;

    /// <summary>Builds the field while holding its scan semaphore, yielding the first path as soon as it is known.</summary>
    public IEnumerable<List<Vector2i>> Build(Field field, Vector2i start, CancellationToken token)
    {
        var target = field.Target;
        if (!Inside(target) || !_walkable[Index(target)])
        {
            field.Steps = [];
            yield break;
        }

        var cells = _walkable.Length;
        var distance = ArrayPool<float>.Shared.Rent(cells);
        try
        {
            Array.Fill(distance, float.PositiveInfinity, 0, cells);
            var steps = new byte[cells];
            var queue = new PriorityQueue<int, float>();
            var targetIndex = Index(target);
            var startIndex = Inside(start) ? Index(start) : -1;
            var iterations = 0;
            distance[targetIndex] = 0;
            queue.Enqueue(targetIndex, 0);

            while (queue.TryDequeue(out var cell, out var cellDistance))
            {
                if ((iterations++ & 1023) == 0) token.ThrowIfCancellationRequested();
                if (cellDistance > distance[cell]) continue;

                if (cell == startIndex)
                    yield return Walk(steps, start, target);

                var x = cell % _width;
                var y = cell / _width;
                for (var k = 0; k < StepX.Length; k++)
                {
                    var nx = x + StepX[k];
                    var ny = y + StepY[k];
                    if ((uint)nx >= (uint)_width || (uint)ny >= (uint)_height) continue;
                    var next = ny * _width + nx;
                    if (!_walkable[next]) continue;

                    var diagonal = (k & 1) != 0;
                    if (diagonal && !_walkable[y * _width + nx] && !_walkable[ny * _width + x]) continue;
                    var nextDistance = cellDistance + (diagonal ? DiagonalCost : 1f);
                    if (nextDistance >= distance[next]) continue;
                    distance[next] = nextDistance;
                    steps[next] = (byte)(1 + ((k + 4) & 7));
                    queue.Enqueue(next, nextDistance);
                }
            }

            token.ThrowIfCancellationRequested();
            field.Steps = steps;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(distance);
        }
    }

    /// <summary>The path excludes the starting cell. Null means the target cannot be reached from there.</summary>
    public List<Vector2i> FindPath(Field field, Vector2i start) =>
        field.Steps is { Length: > 0 } steps && Inside(start) ? Walk(steps, start, field.Target) : null;

    private List<Vector2i> Walk(byte[] steps, Vector2i start, Vector2i target)
    {
        if (start != target && steps[Index(start)] == 0) return null;
        var path = new List<Vector2i>();
        var cell = start;
        while (cell != target)
        {
            var step = steps[Index(cell)] - 1;
            cell = new Vector2i(cell.X + StepX[step], cell.Y + StepY[step]);
            path.Add(cell);
        }

        return path;
    }
}
