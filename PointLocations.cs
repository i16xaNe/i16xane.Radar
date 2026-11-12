using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Helpers;
using GameOffsets.Native;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// Finding custom points in the current layout (tiles, objects, rooms, coordinates) and pathfinding to them.
/// </summary>
public partial class I16xaNeRadar
{
    private static readonly Color[] Palette =
    [
        // muted tones in the spirit of PoE item rarities and UI accents
        new Color(210, 180, 110), // old gold
        new Color(190, 110, 55),  // unique bronze
        new Color(70, 160, 150),  // gem teal
        new Color(120, 135, 200), // magic blue
        new Color(175, 70, 60),   // blood red
        new Color(140, 165, 85),  // moss green
        new Color(160, 120, 180), // faded violet
        new Color(215, 205, 175), // parchment
        new Color(220, 150, 60),  // amber
    ];

    /// <summary>Tile names/paths and seen object paths of the zone with their grid cells.</summary>
    private ConcurrentDictionary<string, List<Vector2i>> _zoneCells = new();

    /// <summary>Point id -> where it was found in this zone.</summary>
    private ConcurrentDictionary<string, PointLocations> _pointLocations = new();

    private ConcurrentDictionary<string, List<Room>> _rooms = new();
    private List<(Regex Regex, CustomPoint Point)> _entityPoints = [];
    private ConcurrentDictionary<Vector2, RouteState> _routes = new();
    private ConcurrentDictionary<Vector2, byte> _requestedRoutes = new();
    private ConcurrentDictionary<Vector2, CancellationTokenSource> _routeCts = new();

    private CancellationTokenSource _findPathsCts = new();
    private PathFinder _pathFinder;

    private void ScanArea()
    {
        var data = GameController.IngameState.Data;
        _zoneCells = ReadZoneTiles();
        _rooms = new ConcurrentDictionary<string, List<Room>>(data.AreaGraphs
            .SelectMany(x => x.Rooms)
            .Select(r => new Room
            {
                Name = r.Name,
                MinX = r.MinCoord.X * PoeMapExtension.TileToGridConversion,
                MinY = r.MinCoord.Y * PoeMapExtension.TileToGridConversion,
                MaxX = r.MaxCoord.X * PoeMapExtension.TileToGridConversion,
                MaxY = r.MaxCoord.Y * PoeMapExtension.TileToGridConversion
            })
            .Where(x => !string.IsNullOrEmpty(x.Name))
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => x.ToList()));

        _pointLocations = new ConcurrentDictionary<string, PointLocations>();
        _entityPoints = [];
        foreach (var point in CustomPointsInArea())
            RegisterPoint(point, false);
    }

    private ConcurrentDictionary<string, List<Vector2i>> ReadZoneTiles()
    {
        var tiles = GameController.IngameState.Data.Tiles;
        var list = tiles.Select(x => (x.Name, x.Coordinate));
        if (Settings.Scan.MatchTilePaths)
            list = list.Concat(tiles.Select(x => (Name: x.Path, x.Coordinate)));

        return new ConcurrentDictionary<string, List<Vector2i>>(list
            .Where(x => !string.IsNullOrEmpty(x.Name))
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => x.Select(p => p.Coordinate).Distinct().ToList()));
    }

    /// <summary>Remembers an object position; returns false if it was already known.</summary>
    private bool RememberEntityPosition(string path, Vector2i pos)
    {
        var added = false;
        _zoneCells.AddOrUpdate(path, _ =>
        {
            added = true;
            return [pos];
        }, (_, l) =>
        {
            if (l.Contains(pos)) return l;
            added = true;
            return [..l, pos];
        });
        return added;
    }

    /// <summary>Objects already loaded when an object-bound point is added or edited.</summary>
    private void CollectEntityPositions(CustomPoint point)
    {
        var regex = Mask(point.Key);
        foreach (var entity in GameController.Entities.ToList())
        {
            if (entity.GetComponent<Positioned>() is not { } positioned || string.IsNullOrEmpty(entity.Path)) continue;
            if (regex.IsMatch(entity.Path)) RememberEntityPosition(entity.Path, positioned.GridPosNum.Truncate());
        }
    }

    public override void EntityAdded(Entity entity)
    {
        // called for every object the game loads: the cheap checks go first
        var entityPoints = _entityPoints;
        if (entityPoints.Count == 0) return;
        var path = entity.Path;
        if (string.IsNullOrEmpty(path)) return;
        List<CustomPoint> matches = null;
        foreach (var (regex, point) in entityPoints)
            if (regex.IsMatch(path)) (matches ??= []).Add(point);
        if (matches == null) return;

        var positioned = entity.GetComponent<Positioned>();
        if (positioned == null || !RememberEntityPosition(path, positioned.GridPosNum.Truncate())) return;

        foreach (var point in matches)
        {
            var old = _pointLocations.GetValueOrDefault(point.Id);
            if (ResolveLocations(point) is not { Length: > 0 } locations) continue;
            var target = new PointLocations { Point = point, Locations = locations };
            _pointLocations[point.Id] = target;
            foreach (var stale in (old?.Locations ?? []).Except(locations))
            {
                RemoveRoute(stale);
                _hadRoute.TryRemove(stale, out _);
            }

            foreach (var location in locations.Except(old?.Locations ?? []))
                AddRoute(location, target, entity);
        }
    }

    /// <summary>Where the point is in the current layout, or null if its binding is not here.</summary>
    private Vector2[] ResolveLocations(CustomPoint point)
    {
        if (!point.IsBound) return [SnapToWalkable(new Vector2(point.X, point.Y))];
        var cells = BindingCells(point.Bind, point.Key);
        return cells.Count == 0 ? null : Cluster(cells, Math.Max(1, point.Count));
    }

    /// <summary>All grid cells matching a binding in the current zone.</summary>
    private IReadOnlyCollection<Vector2i> BindingCells(BindKind kind, string key)
    {
        if (string.IsNullOrEmpty(key)) return [];
        var regex = Mask(key);
        if (kind == BindKind.Room)
        {
            // a room locates the point by the room centres
            return _rooms
                .Where(x => regex.IsMatch(x.Key))
                .SelectMany(x => x.Value)
                .Select(r => new Vector2i((r.MinX + r.MaxX) / 2, (r.MinY + r.MaxY) / 2))
                .ToList();
        }

        return _zoneCells.Where(x => regex.IsMatch(x.Key)).SelectMany(x => x.Value).Distinct().ToList();
    }

    private Vector2[] Cluster(IReadOnlyCollection<Vector2i> cells, int expectedCount)
    {
        var tileList = cells.ToList();
        var clusterIndexes = KMeans.Cluster(tileList.Select(x => new Vector2d(x.X, x.Y)).ToArray(), expectedCount);
        var result = new List<Vector2>();
        foreach (var group in tileList.Zip(clusterIndexes).GroupBy(x => x.Second))
        {
            // weighted centroid that prefers walkable tiles, then snap to the closest walkable one
            var v = new Vector2();
            var count = 0;
            foreach (var (tile, _) in group)
            {
                var mult = IsGridWalkable(tile) ? 100 : 1;
                v += new Vector2(tile.X, tile.Y) * mult;
                count += mult;
            }

            v /= count;
            var centroid = v;
            var replacement = group.Select(x => x.First)
                .Where(IsGridWalkable)
                .OrderBy(x => (new Vector2(x.X, x.Y) - centroid).LengthSquared())
                .Select(x => (Vector2i?)x)
                .FirstOrDefault();
            if (replacement is { } r)
                v = new Vector2(r.X, r.Y);

            if (!IsGridWalkable(v.Truncate()) &&
                GetAllNeighborTiles(v.Truncate()).Take(20000).Where(IsGridWalkable).Select(x => (Vector2i?)x).FirstOrDefault() is { } walkable)
                v = new Vector2(walkable.X, walkable.Y);

            result.Add(v);
        }

        return result.Distinct().ToArray();
    }

    private bool IsGridWalkable(Vector2i tile)
    {
        var data = _processedTerrainData;
        if (data == null || tile.Y < 0 || tile.Y >= data.Length || tile.X < 0 || tile.X >= data[tile.Y].Length) return false;
        return data[tile.Y][tile.X] is 5 or 4;
    }

    private IEnumerable<Vector2i> GetAllNeighborTiles(Vector2i start)
    {
        var maxX = _areaDimensions.Value.X - 1;
        var maxY = _areaDimensions.Value.Y - 1;
        for (var range = 1; ; range++)
        {
            var xStart = Math.Max(0, start.X - range);
            var yStart = Math.Max(0, start.Y - range);
            var xEnd = Math.Min(maxX, start.X + range);
            var yEnd = Math.Min(maxY, start.Y + range);
            for (var x = xStart; x <= xEnd; x++)
            {
                yield return new Vector2i(x, yStart);
                yield return new Vector2i(x, yEnd);
            }

            for (var y = yStart + 1; y <= yEnd - 1; y++)
            {
                yield return new Vector2i(xStart, y);
                yield return new Vector2i(xEnd, y);
            }

            if (xStart == 0 && yStart == 0 && xEnd == maxX && yEnd == maxY) yield break;
        }
    }

    private void RemoveRoute(Vector2 target)
    {
        if (_routeCts.TryRemove(target, out var cts)) cts.Cancel();
        _routes.TryRemove(target, out _);
        _requestedRoutes.TryRemove(target, out _);
    }

    private void StartPathFinding()
    {
        _pathFinder = new PathFinder(_processedTerrainData, [1, 2, 3, 4, 5]);
        foreach (var target in _pointLocations.Values)
        foreach (var location in target.Locations)
            AddRoute(location, target, null);
    }

    private void StopPathFinding()
    {
        _findPathsCts.Cancel();
        _findPathsCts = new CancellationTokenSource();
        _routes = new ConcurrentDictionary<Vector2, RouteState>();
        _requestedRoutes = new ConcurrentDictionary<Vector2, byte>();
        _routeCts = new ConcurrentDictionary<Vector2, CancellationTokenSource>();
        _pathFinder = null;
    }

    private void AddRoute(Vector2 target, PointLocations pointLocations, Entity entity)
    {
        var pf = _pathFinder;
        var point = pointLocations.Point;
        if (pf == null || !point.Enabled || !_requestedRoutes.TryAdd(target, 0)) return;

        var routes = _routes;
        // per-route token so a single route (e.g. a deleted point) can be stopped
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_findPathsCts.Token);
        _routeCts[target] = cts;
        var token = cts.Token;
        if (entity != null && point.Bind == BindKind.Entity)
        {
            _ = Task.Run(async () =>
            {
                // drop the route once the chest/entity is gone
                while (entity.IsValid && entity.GetComponent<Chest>()?.IsOpened != true)
                    await Task.Delay(100, token);
                await cts.CancelAsync();
                routes.TryRemove(target, out _);
            }, token);
        }

        var state = new RouteState { NameSource = () => point.Name, Color = () => point.Color };
        _ = Task.Run(() => FindPath(pf, target, path =>
        {
            // a route stopped meanwhile (point deleted or moved) must not come back
            if (path == null || token.IsCancellationRequested) return;
            state.Path = path;
            if (float.IsNaN(state.CreatedAt))
            {
                state.CreatedAt = Anim.Now;
                routes.TryAdd(target, state);
            }
        }, token), token);
    }

    private async Task WaitUntilPluginEnabled(CancellationToken cancellationToken)
    {
        while (!Settings.Enable)
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    }

    /// <summary>
    /// Flooding the map for a point is the heavy part (time and memory grow with the zone), so only a few run at once;
    /// the other points of a big zone wait their turn instead of all starting together.
    /// </summary>
    private static readonly SemaphoreSlim MapScans = new(Math.Max(2, Environment.ProcessorCount / 2));

    /// <summary>The player's cell, or null while there is no player (loading screen).</summary>
    private Vector2i? PlayerCell()
    {
        var player = GameController.Game.IngameState?.Data?.LocalPlayer;
        if (player == null) return null;
        var pos = player.PosNum;
        return new Vector2i((int)(pos.X * PoeMapExtension.WorldToGridConversion), (int)(pos.Y * PoeMapExtension.WorldToGridConversion));
    }

    /// <summary>Runs for as long as the route lives: the first path as soon as it is found, then a new one whenever the player enters another cell.</summary>
    private async Task FindPath(PathFinder pf, Vector2 point, Action<List<Vector2i>> callback, CancellationToken cancellationToken)
    {
        var targetCell = point.Truncate();
        Vector2i? playerCell;
        while ((playerCell = PlayerCell()) == null)
            await Task.Delay(100, cancellationToken);

        var reported = false;
        await MapScans.WaitAsync(cancellationToken);
        try
        {
            foreach (var partial in pf.RunFirstScan(playerCell.Value, targetCell))
            {
                await WaitUntilPluginEnabled(cancellationToken);
                if (cancellationToken.IsCancellationRequested) return;
                if (partial.Count == 0) continue;
                callback(partial);
                reported = true;
            }
        }
        finally
        {
            MapScans.Release();
        }

        // the map was already flooded for this spot (a point switched back on, two points on one spot): no path came from the scan
        if (!reported) callback(pf.FindPath(playerCell.Value, targetCell));

        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitUntilPluginEnabled(cancellationToken);
            // the path only changes when the player enters another cell
            var cell = PlayerCell();
            if (cell == null || cell.Value == playerCell.Value)
            {
                await Task.Delay(30, cancellationToken);
                continue;
            }

            playerCell = cell;
            callback(pf.FindPath(cell.Value, targetCell));
        }
    }
}
