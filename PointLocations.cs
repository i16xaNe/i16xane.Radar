using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ExileCore;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Helpers;
using GameOffsets.Native;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>Finds point bindings in the current zone and keeps their routes up to date.</summary>
public partial class I16xaNeRadar
{
    private static readonly Color[] Palette =
    [
        new Color(210, 180, 110), new Color(190, 110, 55), new Color(70, 160, 150),
        new Color(120, 135, 200), new Color(175, 70, 60), new Color(140, 165, 85),
        new Color(160, 120, 180), new Color(215, 205, 175), new Color(220, 150, 60),
    ];

    private readonly object _areaLock = new();
    private Dictionary<string, Vector2i[]> _tiles = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Room[]> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<Vector2i, Entity>> _entityCells = new(StringComparer.OrdinalIgnoreCase);
    private volatile CustomPoint[] _entityPoints = [];
    private readonly ConcurrentDictionary<string, PointLocations> _pointLocations = new();
    private readonly ConcurrentDictionary<MarkerKey, RouteState> _routes = new();
    private PathFinder _pathFinder;

    private sealed record PlayerCell(Vector2i Cell);

    private volatile PlayerCell _pathPlayer;
    private float _nextEntityCheck;
    private static readonly SemaphoreSlim MapScans = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));

    private void ScanArea()
    {
        var data = GameController.IngameState.Data;
        var tiles = data.Tiles.Select(t => (t.Name, t.Coordinate));
        if (Settings.Scan.MatchTilePaths)
            tiles = tiles.Concat(data.Tiles.Select(t => (Name: t.Path, t.Coordinate)));

        _tiles = tiles
            .Where(t => !string.IsNullOrEmpty(t.Name))
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Coordinate).Distinct().ToArray(), StringComparer.OrdinalIgnoreCase);

        const int scale = PoeMapExtension.TileToGridConversion;
        _rooms = data.AreaGraphs.SelectMany(g => g.Rooms)
            .Where(r => !string.IsNullOrEmpty(r.Name))
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(r => new Room(
                r.MinCoord.X * scale, r.MaxCoord.X * scale, r.MinCoord.Y * scale, r.MaxCoord.Y * scale)).ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var points = CustomPointsInArea().Where(p => p.Enabled).ToArray();
        _entityPoints = points.Where(p => p.Bind == BindKind.Entity && p.IsBound).ToArray();
        if (_entityPoints.Length > 0) CollectEntityPositions(_entityPoints);
        foreach (var point in points) RefreshLocations(point);
    }

    private void ClearLocations()
    {
        _entityPoints = [];
        _entityCells.Clear();
        _tiles = new(StringComparer.OrdinalIgnoreCase);
        _rooms = new(StringComparer.OrdinalIgnoreCase);
        _pointLocations.Clear();

        foreach (var (_, route) in _routes) route.Cancellation?.Cancel();
        _routes.Clear();
        _pathPlayer = null;
        _pathFinder = null;
        _nextEntityCheck = 0;
    }

    private static bool MatchesBinding(string key, string name) =>
        IsMask(key) ? Mask(key).IsMatch(name) : string.Equals(key, name, StringComparison.OrdinalIgnoreCase);

    private bool RememberEntityPosition(Entity entity, string path)
    {
        if (entity.GetComponent<Positioned>() is not { } positioned) return false;
        var cell = positioned.GridPosNum.Truncate();
        if (!_entityCells.TryGetValue(path, out var positions))
            _entityCells[path] = positions = new Dictionary<Vector2i, Entity>();
        if (positions.TryGetValue(cell, out var previous) && Equals(previous, entity)) return false;
        positions[cell] = entity;
        return true;
    }

    private void CollectEntityPositions(CustomPoint[] points)
    {
        foreach (var entity in GameController.Entities.ToArray())
        {
            var path = entity.Path;
            if (string.IsNullOrEmpty(path) || !points.Any(p => MatchesBinding(p.Key, path))) continue;
            RememberEntityPosition(entity, path);
        }
    }

    public override void EntityAdded(Entity entity)
    {
        if (_entityPoints.Length == 0) return;
        var path = entity.Path;
        if (string.IsNullOrEmpty(path)) return;

        lock (_areaLock)
        {
            var matches = _entityPoints.Where(p => MatchesBinding(p.Key, path)).ToArray();
            if (matches.Length == 0 || !RememberEntityPosition(entity, path)) return;
            foreach (var point in matches) RefreshLocations(point);
        }
    }

    private static IEnumerable<T> FindBindings<T>(Dictionary<string, T> index, string key)
    {
        if (string.IsNullOrEmpty(key)) return [];
        if (!IsMask(key)) return index.TryGetValue(key, out var value) ? [value] : [];
        var regex = Mask(key);
        return index.Where(pair => regex.IsMatch(pair.Key)).Select(pair => pair.Value);
    }

    private IReadOnlyCollection<Vector2i> BindingCells(BindKind kind, string key)
    {
        if (kind == BindKind.Room)
            return FindBindings(_rooms, key).SelectMany(rooms => rooms).Select(r => r.Centre).Distinct().ToArray();
        if (kind == BindKind.Tile)
            return FindBindings(_tiles, key).SelectMany(cells => cells).Distinct().ToArray();

        lock (_areaLock)
            return FindBindings(_entityCells, key).SelectMany(cells => cells.Keys).Distinct().ToArray();
    }

    private void RefreshLocations(CustomPoint point)
    {
        var old = _pointLocations.GetValueOrDefault(point.Id)?.Locations ?? [];
        var entities = point.IsBound && point.Bind == BindKind.Entity
            ? FindBindings(_entityCells, point.Key).SelectMany(matches => matches).ToArray()
            : [];
        Vector2[] locations;
        if (!point.IsBound)
            locations = [SnapToWalkable(new Vector2(point.X, point.Y))];
        else
        {
            var cells = point.Bind == BindKind.Entity
                ? entities.Select(pair => pair.Key).Distinct().ToArray()
                : BindingCells(point.Bind, point.Key);
            locations = cells.Count == 0 ? [] : Cluster(cells, point.Count);
        }

        if (locations.Length > 0)
            _pointLocations[point.Id] = new PointLocations { Point = point, Locations = locations };
        else
            _pointLocations.TryRemove(point.Id, out _);

        foreach (var location in old.Except(locations)) RemoveRoute(new MarkerKey(point.Id, location));
        foreach (var location in locations)
        {
            var key = new MarkerKey(point.Id, location);
            var cell = location.Truncate();
            var entity = entities.Length == 1 ? entities[0].Value : entities.FirstOrDefault(p => p.Key == cell).Value;
            AddRoute(key, point, entity);
        }
    }

    private Vector2[] Cluster(IReadOnlyCollection<Vector2i> cells, int expectedCount)
    {
        var tiles = cells.OrderBy(tile => tile.Y).ThenBy(tile => tile.X).ToArray();
        var indexes = KMeans.Cluster(tiles.Select(tile => new Vector2d(tile.X, tile.Y)).ToArray(), expectedCount);
        var result = new HashSet<Vector2>();
        foreach (var group in tiles.Zip(indexes).GroupBy(x => x.Second))
        {
            var sum = Vector2.Zero;
            var weight = 0;
            foreach (var (tile, _) in group)
            {
                var count = IsGridWalkable(tile) ? 100 : 1;
                sum += new Vector2(tile.X, tile.Y) * count;
                weight += count;
            }

            var centre = sum / weight;
            var closest = group.Select(x => x.First).Where(IsGridWalkable)
                .Select(tile => (Vector2i?)tile)
                .MinBy(tile => Vector2.DistanceSquared(new Vector2(tile.Value.X, tile.Value.Y), centre));
            result.Add(closest is { } cell ? new Vector2(cell.X, cell.Y) : SnapToWalkable(centre));
        }

        return result.ToArray();
    }

    private bool IsGridWalkable(Vector2i tile)
    {
        var terrain = _processedTerrainData;
        return terrain != null && (uint)tile.Y < (uint)terrain.Length &&
               terrain[tile.Y] is { } row && (uint)tile.X < (uint)row.Length && row[tile.X] is 4 or 5;
    }

    /// <summary>Each in-bounds cell on the expanding square is visited once.</summary>
    private static IEnumerable<Vector2i> GetNeighborTiles(Vector2i start, Vector2i dims)
    {
        var maxRadius = Math.Max(Math.Max(start.X, dims.X - 1 - start.X), Math.Max(start.Y, dims.Y - 1 - start.Y));
        for (var radius = 1; radius <= maxRadius; radius++)
        {
            var left = start.X - radius;
            var right = start.X + radius;
            var top = start.Y - radius;
            var bottom = start.Y + radius;
            for (var x = Math.Max(0, left); x <= Math.Min(dims.X - 1, right); x++)
            {
                if (top >= 0) yield return new Vector2i(x, top);
                if (bottom < dims.Y) yield return new Vector2i(x, bottom);
            }

            for (var y = Math.Max(0, top + 1); y < Math.Min(dims.Y, bottom); y++)
            {
                if (left >= 0) yield return new Vector2i(left, y);
                if (right < dims.X) yield return new Vector2i(right, y);
            }
        }
    }

    private Vector2 SnapToWalkable(Vector2 grid)
    {
        var dims = _areaDimensions.Value;
        var cell = new Vector2i((int)Math.Clamp(grid.X, 0, dims.X - 1), (int)Math.Clamp(grid.Y, 0, dims.Y - 1));
        if (!IsGridWalkable(cell))
        {
            foreach (var nearby in GetNeighborTiles(cell, dims).Take(20000))
            {
                if (!IsGridWalkable(nearby)) continue;
                cell = nearby;
                break;
            }
        }

        return new Vector2(cell.X, cell.Y);
    }

    private void RemoveRoute(MarkerKey key)
    {
        if (_routes.TryRemove(key, out var route)) route.Cancellation?.Cancel();
        _markerSeenAt.TryRemove(key, out _);
        _markerOffsets.TryRemove(key, out _);
        _labelLifts.TryRemove(key, out _);
    }

    private void AddRoute(MarkerKey key, CustomPoint point, Entity entity)
    {
        if (_routes.TryGetValue(key, out var existing))
        {
            if (!float.IsNaN(existing.CompletedAt) && (entity == null || !IsEntityDone(entity)))
                RemoveRoute(key);
            else
            {
                existing.WatchedEntity = entity;
                return;
            }
        }

        var route = new RouteState { NameSource = () => point.Name, Color = () => point.Color, WatchedEntity = entity };
        _routes[key] = route;
        if (entity != null && IsEntityDone(entity))
        {
            route.CompletedAt = float.NegativeInfinity;
            return;
        }

        var finder = _pathFinder ??= new PathFinder(_processedTerrainData, _areaDimensions.Value);
        var field = finder.OpenField(key.Location.Truncate());
        var cancellation = new CancellationTokenSource();
        route.Cancellation = cancellation;
        _ = Task.Run(() => RunRoute(route, finder, field, cancellation));
    }

    private static bool IsEntityDone(Entity entity) => !entity.IsValid || entity.GetComponent<Chest>()?.IsOpened == true;

    /// <summary>Reads the player once per frame and checks tracked objects even when the map is closed.</summary>
    private void UpdateRoutes(Vector2i player, float now)
    {
        if (_pathPlayer is not { } previous || previous.Cell != player) _pathPlayer = new PlayerCell(player);
        if (now < _nextEntityCheck || _entityPoints.Length == 0) return;
        _nextEntityCheck = now + 0.1f;

        lock (_areaLock)
        {
            foreach (var (_, route) in _routes)
            {
                if (!float.IsNaN(route.CompletedAt) || route.WatchedEntity is not { } entity || !IsEntityDone(entity)) continue;
                route.Cancellation?.Cancel();
                lock (route)
                {
                    route.CompletedAt = now;
                    route.Path = null;
                }
            }
        }
    }

    private async Task RunRoute(RouteState route, PathFinder finder, PathFinder.Field field, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            PlayerCell start;
            while ((start = _pathPlayer) == null || !Settings.Enable)
                await Task.Delay(100, token);

            await field.Scan.WaitAsync(token);
            try
            {
                if (field.Steps == null)
                {
                    await MapScans.WaitAsync(token);
                    try
                    {
                        foreach (var partial in finder.Build(field, start.Cell, token)) Publish(partial);
                    }
                    finally
                    {
                        MapScans.Release();
                    }
                }
            }
            finally
            {
                field.Scan.Release();
            }

            if (field.Steps.Length == 0) return;
            var cell = _pathPlayer ?? start;
            if (cell != start || route.Path == null) Publish(finder.FindPath(field, cell.Cell));
            while (true)
            {
                await Task.Delay(30, token);
                var next = _pathPlayer;
                if (next == null || next == cell || !Settings.Enable) continue;
                cell = next;
                Publish(finder.FindPath(field, cell.Cell));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xaNe.Radar: route to {field.Target} failed: {ex}");
        }
        finally
        {
            finder.CloseField(field);
            lock (_areaLock)
            {
                route.Cancellation = null;
                cancellation.Dispose();
            }
        }

        void Publish(List<Vector2i> path)
        {
            lock (route)
            {
                if (token.IsCancellationRequested) return;
                if (path != null && float.IsNaN(route.CreatedAt)) route.CreatedAt = Anim.Now;
                route.Path = path;
            }
        }
    }
}
