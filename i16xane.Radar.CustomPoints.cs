using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore;
using GameOffsets.Native;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>What a point is attached to, so it is found again in a new layout of the zone.</summary>
[JsonConverter(typeof(StringEnumConverter))]
public enum BindKind
{
    /// <summary>Fixed map coordinates; only meaningful in the same layout (one instance, towns, hideout).</summary>
    Coordinates,

    /// <summary>A terrain tile by name or .tdt path.</summary>
    Tile,

    /// <summary>An object by metadata path (chest, shrine, NPC, transition...).</summary>
    Entity,

    /// <summary>The centre of a named room of the area graph.</summary>
    Room,
}

public class CustomPoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>Area id, or a mask with * and ? ("*" = every zone, "Map*" = every map).</summary>
    public string Area { get; set; } = "";

    /// <summary>Area hash of the one instance this point belongs to; null = every instance of the area.</summary>
    public uint? Instance { get; set; }

    public BindKind Bind { get; set; }

    /// <summary>Tile / object / room name for bound points; * and ? work as wildcards.</summary>
    public string Key { get; set; }

    /// <summary>How many marks to place when the binding is found in several places.</summary>
    public int Count { get; set; } = 1;

    /// <summary>Grid position: the point itself for coordinates, the spot it was placed at for bound points.</summary>
    public float X { get; set; }

    public float Y { get; set; }

    /// <summary>0 = not set yet; a palette colour is assigned on load.</summary>
    public uint Rgba { get; set; }

    public bool Enabled { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public Color Color
    {
        get => Color.FromRgba(Rgba);
        set => Rgba = (uint)value.ToRgba();
    }

    [JsonIgnore]
    public bool IsBound => Bind != BindKind.Coordinates && !string.IsNullOrEmpty(Key);
}

/// <summary>
/// Every point on the radar is a custom point, stored in custom_points.json next to the settings.
/// A hotkey drops one under the cursor on the large map, the editor window binds it to an object,
/// tile or room, and the plugin menu lists them all.
/// </summary>
public partial class I16xaNeRadar
{
    private static readonly JsonSerializerSettings PointJson = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.Indented,
    };

    private static readonly ConcurrentDictionary<string, Regex> MaskCache = new();

    private readonly object _customLock = new();
    private List<CustomPoint> _customPoints = [];
    private bool _customDirty;
    private float _customDirtyAt;

    /// <summary>
    /// Every UI language has its own point list: 0 = Русский (custom_points.json, seeded from
    /// default_points.ru.json), 1 = English (custom_points.en.json, seeded from default_points.json,
    /// the original targets.json). Switching the language swaps the list.
    /// </summary>
    private int _pointsLanguage = -1;

    private bool PointsEnglish => _pointsLanguage == 1;
    private string ConfigDir => ConfigDirectory ?? DirectoryFullName;
    private string CustomPointsFile => Path.Combine(ConfigDir, PointsEnglish ? "custom_points.en.json" : "custom_points.json");

    private string DefaultPointsFile
    {
        get
        {
            var english = Path.Combine(DirectoryFullName, "default_points.json");
            var russian = Path.Combine(DirectoryFullName, "default_points.ru.json");
            return !PointsEnglish && File.Exists(russian) ? russian : english;
        }
    }

    private string DefaultsImportedMarker => Path.Combine(ConfigDir, PointsEnglish ? "default_points.en.imported" : "default_points.imported");
    private string LegacyOverridesFile => Path.Combine(ConfigDir, "target_overrides.json");

    private string CurrentAreaId => GameController.Area.CurrentArea?.Area?.Id ?? "";
    private uint CurrentAreaHash => GameController.IngameState.Data.CurrentAreaHash;

    private static Regex Mask(string pattern) => MaskCache.GetOrAdd(pattern ?? "", p => p.ToLikeRegex());

    private static bool IsMask(string pattern) => pattern != null && pattern.IndexOfAny(['*', '?']) >= 0;

    #region Storage

    /// <summary>Loads the point list of the current UI language once it differs from the loaded one.</summary>
    private void SyncPointsLanguage()
    {
        if (Settings.Language == _pointsLanguage) return;
        if (_customDirty) SaveCustomPoints(); // still the old language's file
        LoadCustomPoints();
        _editor = null;
        if (_areaDimensions != null && GameController.Game.IsInGameState) RescanArea();
    }

    private void LoadCustomPoints()
    {
        _pointsLanguage = Settings.Language == 1 ? 1 : 0;
        List<CustomPoint> points = [];
        try
        {
            if (File.Exists(CustomPointsFile))
                points = JsonConvert.DeserializeObject<List<CustomPoint>>(File.ReadAllText(CustomPointsFile)) ?? [];
        }
        catch (Exception ex)
        {
            // keep the broken file for the user instead of overwriting it with an empty list
            DebugWindow.LogError($"i16xane.Radar: failed to load custom points: {ex.Message}");
            try { File.Copy(CustomPointsFile, CustomPointsFile + ".broken", true); } catch { /* best effort */ }
        }

        // instance-only points are useless once that instance is gone; keep the file small
        points.RemoveAll(p => p.Instance != null && DateTime.UtcNow - p.CreatedUtc > TimeSpan.FromDays(7));
        foreach (var p in points)
        {
            p.Name ??= "";
            p.Area ??= "";
            p.Count = Math.Max(1, p.Count);
        }

        var imported = ImportDefaultPoints(points);
        AssignMissingColors(points);
        lock (_customLock) _customPoints = points;
        if (imported) SaveCustomPoints();
    }

    /// <summary>
    /// One-time move of the points that used to live in targets.json (shipped as default_points.json),
    /// together with the renames, colours and hidden flags from the old target_overrides.json.
    /// </summary>
    private bool ImportDefaultPoints(List<CustomPoint> points)
    {
        if (File.Exists(DefaultsImportedMarker) || !File.Exists(DefaultPointsFile)) return false;
        try
        {
            var defaults = ReadDefaultPoints();
            var overrides = new Dictionary<string, LegacyOverride>();
            // the old overrides hold the Russian renames, so they belong to the Russian list
            if (!PointsEnglish && File.Exists(LegacyOverridesFile))
                overrides = (JsonConvert.DeserializeObject<List<LegacyOverride>>(File.ReadAllText(LegacyOverridesFile)) ?? [])
                    .Where(x => x.Key != null)
                    .GroupBy(x => x.Key)
                    .ToDictionary(x => x.Key, x => x.Last());

            var existing = points.Select(BindingIdentity).ToHashSet();
            var added = 0;
            foreach (var point in defaults)
            {
                if (!existing.Add(BindingIdentity(point))) continue;

                // old overrides were keyed by "<name>#<rooms>" and applied in every zone
                var legacyKey = point.Bind == BindKind.Room ? $"#{point.Key}" : $"{point.Key}#";
                if (overrides.TryGetValue(legacyKey, out var o))
                {
                    if (!string.IsNullOrWhiteSpace(o.Name)) point.Name = o.Name;
                    if (o.Rgba is { } rgba) point.Rgba = rgba;
                    if (o.Hidden) point.Enabled = false;
                }

                points.Add(point);
                added++;
            }

            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(DefaultsImportedMarker, $"{DateTime.Now:O}: {added} points imported\n");
            if (!PointsEnglish && File.Exists(LegacyOverridesFile)) File.Move(LegacyOverridesFile, LegacyOverridesFile + ".imported", true);
            DebugWindow.LogMsg($"i16xane.Radar: added {added} points from {Path.GetFileName(DefaultPointsFile)}");
            return true;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to import default points: {ex.Message}");
            return false;
        }
    }

    /// <summary>The shipped set for the current language, with fresh ids.</summary>
    private List<CustomPoint> ReadDefaultPoints()
    {
        var points = JsonConvert.DeserializeObject<List<CustomPoint>>(File.ReadAllText(DefaultPointsFile)) ?? [];
        foreach (var point in points)
        {
            point.Id = Guid.NewGuid().ToString("N");
            point.CreatedUtc = DateTime.UtcNow;
            point.Count = Math.Max(1, point.Count);
            point.Name ??= point.Key ?? "";
            point.Area ??= "";
        }

        return points;
    }

    /// <summary>Replaces every point with the shipped set for the current language (menu button).</summary>
    private void ResetToDefaultPoints()
    {
        try
        {
            var points = ReadDefaultPoints();
            AssignMissingColors(points);
            List<CustomPoint> old;
            lock (_customLock)
            {
                old = _customPoints;
                _customPoints = points;
            }

            // keep the replaced list next to the file, in case the reset was a mistake
            if (File.Exists(CustomPointsFile)) File.Copy(CustomPointsFile, CustomPointsFile + ".before-reset", true);
            _editor = null;
            foreach (var point in old) UnregisterPoint(point);
            foreach (var point in points) RefreshPoint(point);
            SaveCustomPoints();
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to reset points: {ex.Message}");
        }
    }

    private sealed class LegacyOverride
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public uint? Rgba { get; set; }
        public bool Hidden { get; set; }
    }

    private static string BindingIdentity(CustomPoint p) =>
        p.IsBound ? $"{p.Area}|{p.Bind}|{p.Key}".ToLowerInvariant() : $"{p.Area}|{p.Instance}|{p.X:0}|{p.Y:0}";

    /// <summary>Distinct palette colours inside each zone for points that have none.</summary>
    private static void AssignMissingColors(List<CustomPoint> points)
    {
        foreach (var group in points.GroupBy(p => p.Area))
        {
            var index = 0;
            foreach (var point in group.Where(p => p.Rgba == 0))
                point.Color = Palette[index++ % Palette.Length];
        }
    }

    private void SaveCustomPoints()
    {
        _customDirty = false;
        try
        {
            Directory.CreateDirectory(ConfigDir);
            string json;
            lock (_customLock) json = JsonConvert.SerializeObject(_customPoints, PointJson);
            var temp = CustomPointsFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, CustomPointsFile, true);
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to save custom points: {ex.Message}");
        }
    }

    /// <summary>Debounced save for edits made while typing.</summary>
    private void SaveCustomPointsSoon()
    {
        _customDirty = true;
        _customDirtyAt = Anim.Now;
    }

    private void FlushCustomPoints()
    {
        if (_customDirty && Anim.Now - _customDirtyAt > 1.5f) SaveCustomPoints();
    }

    public override void OnClose()
    {
        if (_customDirty) SaveCustomPoints();
        base.OnClose();
    }

    #endregion

    #region Points in the current zone

    private static bool AppliesTo(CustomPoint p, string areaId, uint hash) =>
        (p.Instance == null || p.Instance == hash) &&
        (IsMask(p.Area) ? Mask(p.Area).IsMatch(areaId) : string.Equals(p.Area, areaId, StringComparison.OrdinalIgnoreCase));

    private bool AppliesToCurrentArea(CustomPoint p) => AppliesTo(p, CurrentAreaId, CurrentAreaHash);

    private List<CustomPoint> CustomPointsInArea()
    {
        var area = CurrentAreaId;
        var hash = CurrentAreaHash;
        lock (_customLock) return _customPoints.Where(p => AppliesTo(p, area, hash)).ToList();
    }

    private CustomPoint FindPoint(string id)
    {
        lock (_customLock) return _customPoints.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>Finds where a point is in the zone and (optionally) starts its routes.</summary>
    private void RegisterPoint(CustomPoint point, bool startRoutes)
    {
        UnregisterPoint(point);
        if (_areaDimensions == null || !point.Enabled) return;

        if (point.Bind == BindKind.Entity && point.IsBound)
        {
            _entityPoints = [.._entityPoints, (Mask(point.Key), point)];
            if (startRoutes) CollectEntityPositions(point);
        }

        var locations = ResolveLocations(point);
        if (locations is not { Length: > 0 }) return;

        var target = new TargetLocations { Point = point, Locations = locations };
        _clusteredTargetLocations[point.Id] = target;
        foreach (var location in locations)
        {
            _markerSeenAt.TryRemove(location, out _);
            _vanishing.Remove(location);
            if (startRoutes) AddRoute(location, target, null);
        }
    }

    private void UnregisterPoint(CustomPoint point)
    {
        _entityPoints = _entityPoints.Where(x => x.Point != point).ToList();
        if (!_clusteredTargetLocations.TryRemove(point.Id, out var target)) return;
        foreach (var location in target.Locations)
        {
            // another point may share the spot
            if (_clusteredTargetLocations.Values.Any(t => t.Locations.Contains(location))) continue;
            RemoveRoute(location);
            _hadRoute.Remove(location);
        }
    }

    /// <summary>Re-applies a point after it was edited: shows, moves or removes it in the current zone.</summary>
    private void RefreshPoint(CustomPoint point)
    {
        if (GameController.Game.IsInGameState && AppliesToCurrentArea(point)) RegisterPoint(point, true);
        else UnregisterPoint(point);
    }

    private void AddPoint(CustomPoint point)
    {
        lock (_customLock) _customPoints.Add(point);
        RefreshPoint(point);
        SaveCustomPoints();
    }

    private void DeletePoint(CustomPoint point)
    {
        lock (_customLock) _customPoints.Remove(point);
        UnregisterPoint(point);
        if (_editor?.Point == point) _editor = null;
        SaveCustomPoints();
    }

    private void SetPointEnabled(CustomPoint point, bool enabled)
    {
        point.Enabled = enabled;
        RefreshPoint(point);
        SaveCustomPoints();
    }

    private string NewPointName(string area)
    {
        int count;
        lock (_customLock) count = _customPoints.Count(p => p.Area == area && !p.IsBound);
        return $"{T("Точка", "Point")} {count + 1}";
    }

    private Vector2 SnapToWalkable(Vector2 grid)
    {
        var dims = _areaDimensions.Value;
        var cell = new Vector2i(Math.Clamp((int)grid.X, 0, dims.X - 1), Math.Clamp((int)grid.Y, 0, dims.Y - 1));
        if (!IsGridWalkable(cell) && GetAllNeighborTiles(cell).Take(20000).Where(IsGridWalkable).Select(x => (Vector2i?)x).FirstOrDefault() is { } walkable)
            cell = walkable;
        return new Vector2(cell.X, cell.Y);
    }

    #endregion
}
