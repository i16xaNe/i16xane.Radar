using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.MemoryObjects;
using ExileCore.Shared.Helpers;
using GameOffsets.Native;
using Newtonsoft.Json;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>
/// Point-of-interest discovery (targets.json, same format as the original Radar) and pathfinding.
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

    private ConcurrentDictionary<string, List<TargetDescription>> _targetDescriptions = new();
    private Dictionary<string, TargetDescription> _targetDescriptionsInArea = new();
    private List<(System.Text.RegularExpressions.Regex Regex, TargetDescription Target)> _currentZoneTargetEntityPaths = [];
    private ConcurrentDictionary<string, List<Vector2i>> _allTargetLocations = new();
    private ConcurrentDictionary<string, TargetLocations> _clusteredTargetLocations = new();
    private ConcurrentDictionary<string, List<Room>> _rooms = new();
    private ConcurrentDictionary<Vector2, RouteState> _routes = new();
    private ConcurrentDictionary<Vector2, byte> _requestedRoutes = new();
    private ConcurrentDictionary<Vector2, Func<Color>> _locationColors = new();
    private ConcurrentDictionary<Vector2, CancellationTokenSource> _routeCts = new();

    private CancellationTokenSource _findPathsCts = new();
    private PathFinder _pathFinder;
    private int _paletteIndex;

    private void LoadTargets()
    {
        var fileText = File.ReadAllText(TargetsFile);
        var descriptions = JsonConvert.DeserializeObject<ConcurrentDictionary<string, List<TargetDescription>>>(fileText);
        foreach (var (areaKey, list) in descriptions)
        foreach (var description in list)
            description.AreaKey = areaKey;
        _targetDescriptions = descriptions;
    }

    private void ScanArea()
    {
        var data = GameController.IngameState.Data;
        _targetDescriptionsInArea = _targetDescriptions
            .Where(x => x.Key.ToLikeRegex().IsMatch(GameController.Area.CurrentArea.Area.Id))
            .SelectMany(x => x.Value)
            .DistinctBy(x => x.EqualityId)
            .ToDictionary(x => x.EqualityId);
        _currentZoneTargetEntityPaths = _targetDescriptionsInArea.Values
            .Where(x => x.TargetType == TargetType.Entity)
            .DistinctBy(x => x.Name)
            .Select(x => (x.Name.ToLikeRegex(), x))
            .ToList();
        _allTargetLocations = GetTileTargets();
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

        var clustered = new ConcurrentDictionary<string, TargetLocations>();
        foreach (var target in _targetDescriptionsInArea.Values)
        {
            if (ClusterTarget(target) is { } locations)
                clustered[target.EqualityId] = locations;
        }

        _clusteredTargetLocations = clustered;
    }

    private ConcurrentDictionary<string, List<Vector2i>> GetTileTargets()
    {
        var tiles = GameController.IngameState.Data.Tiles;
        var list = tiles.Select(x => (x.Name, x.Coordinate));
        if (Settings.Targets.IncludeTilePathsAsTargets)
            list = list.Concat(tiles.Select(x => (Name: x.Path, x.Coordinate)));

        return new ConcurrentDictionary<string, List<Vector2i>>(list
            .Where(x => !string.IsNullOrEmpty(x.Name))
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => x.Select(p => p.Coordinate).Distinct().ToList()));
    }

    public override void EntityAdded(Entity entity)
    {
        if (_currentZoneTargetEntityPaths.Count == 0) return;
        var positioned = entity.GetComponent<Positioned>();
        if (positioned == null) return;

        var path = entity.Path;
        if (_currentZoneTargetEntityPaths.FirstOrDefault(x => x.Regex.IsMatch(path)).Target is not { } targetDescription) return;

        var alreadyContains = false;
        var pos = positioned.GridPosNum.Truncate();
        _allTargetLocations.AddOrUpdate(path, _ => [pos],
            // ReSharper disable once AssignmentInConditionalExpression
            (_, l) => (alreadyContains = l.Contains(pos)) ? l : [..l, pos]);
        if (alreadyContains) return;

        var description = _targetDescriptionsInArea[targetDescription.EqualityId];
        var oldValue = _clusteredTargetLocations.GetValueOrDefault(targetDescription.EqualityId);
        var newValue = ClusterTarget(description);
        if (newValue == null) return;
        _clusteredTargetLocations[targetDescription.EqualityId] = newValue;
        foreach (var location in newValue.Locations.Except(oldValue?.Locations ?? []))
        {
            AddRoute(location, newValue, entity);
        }
    }

    private TargetLocations ClusterTarget(TargetDescription target)
    {
        var locations = (target.Alternatives ?? []).Prepend(target)
            .Select(alt => ClusterTarget(alt.Name, alt.Rooms, alt.ExpectedCount))
            .FirstOrDefault(x => x != null);
        return locations == null ? null : new TargetLocations { Locations = locations, Target = target };
    }

    private Vector2[] ClusterTarget(string targetName, string[] rooms, int expectedCount)
    {
        var tileList = GetLocationsFromTilePattern(targetName, rooms);
        if (tileList is not { Count: > 0 }) return null;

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
                GetAllNeighborTiles(v.Truncate()).Where(IsGridWalkable).Select(x => (Vector2i?)x).FirstOrDefault() is { } walkable)
                v = new Vector2(walkable.X, walkable.Y);

            result.Add(v);
        }

        return result.Distinct().ToArray();
    }

    private IReadOnlyCollection<Vector2i> GetLocationsFromTilePattern(string tilePattern, string[] rooms)
    {
        if (rooms is { Length: > 0 })
        {
            // a room list locates the target by the room centres
            var roomRegexes = rooms.Select(x => x.ToLikeRegex()).ToList();
            return _rooms
                .Where(x => roomRegexes.Any(r => r.IsMatch(x.Key)))
                .SelectMany(x => x.Value)
                .Select(r => new Vector2i((r.MinX + r.MaxX) / 2, (r.MinY + r.MaxY) / 2))
                .ToList();
        }

        var regex = tilePattern.ToLikeRegex();
        return _allTargetLocations.Where(x => regex.IsMatch(x.Key)).SelectMany(x => x.Value).ToList();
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

    private static Color? ParseAbgr(string hex) =>
        uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var abgr) ? Color.FromAbgr(abgr) : null;

    private static string ToAbgrHex(Color color) => color.ToAbgr().ToString("X8");

    private void RemoveRoute(Vector2 target)
    {
        if (_routeCts.TryRemove(target, out var cts)) cts.Cancel();
        _routes.TryRemove(target, out _);
        _requestedRoutes.TryRemove(target, out _);
    }

    private void StartPathFinding()
    {
        _paletteIndex = 0;
        _pathFinder = new PathFinder(_processedTerrainData, [1, 2, 3, 4, 5]);
        foreach (var target in _clusteredTargetLocations.Values)
        {
            foreach (var location in target.Locations)
            {
                AddRoute(location, target, null);
            }
        }
    }

    private void StopPathFinding()
    {
        _findPathsCts.Cancel();
        _findPathsCts = new CancellationTokenSource();
        _routes = new ConcurrentDictionary<Vector2, RouteState>();
        _requestedRoutes = new ConcurrentDictionary<Vector2, byte>();
        _locationColors = new ConcurrentDictionary<Vector2, Func<Color>>();
        _routeCts = new ConcurrentDictionary<Vector2, CancellationTokenSource>();
        _pathFinder = null;
    }

    private Color NextPaletteColor() => Palette[Interlocked.Increment(ref _paletteIndex) % Palette.Length];

    /// <summary>
    /// One colour per target location, shared by its marker, path and legend entry,
    /// and assigned as soon as the location is known (before a path is found).
    /// </summary>
    private Func<Color> ColorFor(Vector2 location, TargetDescription target) =>
        _locationColors.GetOrAdd(location, _ =>
        {
            // colour from targets.json, read live so edits of user entries show at once
            if (target.Color != null)
                return () => ParseAbgr(target.Color) ?? Settings.Targets.DefaultColor.Value;

            // a colour picked by the user (target editor) wins over the palette
            var paletteColor = NextPaletteColor();
            var key = target.EqualityId;
            return () => OverrideColor(key) ?? (Settings.Targets.UsePalette ? paletteColor : Settings.Targets.DefaultColor.Value);
        });

    private void AddRoute(Vector2 target, TargetLocations targetLocations, Entity entity)
    {
        var pf = _pathFinder;
        if (pf == null || IsHidden(targetLocations.Target) || !_requestedRoutes.TryAdd(target, 0)) return;

        var color = ColorFor(target, targetLocations.Target);
        var routes = _routes;
        // per-route token so a single route (e.g. a deleted custom point) can be stopped
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_findPathsCts.Token);
        _routeCts[target] = cts;
        var token = cts.Token;
        if (entity != null && targetLocations.Target.TargetType == TargetType.Entity)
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

        var state = new RouteState { Name = NameOf(targetLocations), Color = color };
        _ = Task.Run(() => FindPath(pf, target, path =>
        {
            if (path == null) return;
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

    private async Task FindPath(PathFinder pf, Vector2 point, Action<List<Vector2i>> callback, CancellationToken cancellationToken)
    {
        var playerPosition = GetPlayerGrid();
        var targetCell = new Vector2i((int)point.X, (int)point.Y);
        foreach (var partial in pf.RunFirstScan(playerPosition.Truncate(), targetCell))
        {
            await WaitUntilPluginEnabled(cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            if (partial.Count > 0) callback(partial);
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            await WaitUntilPluginEnabled(cancellationToken);
            // the path only changes when the player enters another cell
            var newPosition = GetPlayerGrid();
            if (playerPosition.Truncate() == newPosition.Truncate())
            {
                await Task.Delay(30, cancellationToken);
                continue;
            }

            playerPosition = newPosition;
            callback(pf.FindPath(playerPosition.Truncate(), targetCell));
        }
    }
}
