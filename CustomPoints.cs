using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using SharpDX;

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
    private float _saveRetryAt;
    private bool _defaultsImportPending;

    /// <summary>
    /// Every UI language has its own point list: 0 = Русский (custom_points.json, filled from
    /// default_points.ru.json), 1 = English (custom_points.en.json, filled from default_points.json).
    /// Switching the language swaps the list.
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

    private string CurrentAreaId => GameController.Area.CurrentArea?.Area?.Id ?? "";
    private uint CurrentAreaHash => GameController.IngameState.Data.CurrentAreaHash;

    private static Regex Mask(string pattern)
    {
        if (MaskCache.TryGetValue(pattern, out var regex)) return regex;
        if (MaskCache.Count >= 512) MaskCache.Clear();
        return MaskCache.GetOrAdd(pattern, p => p.ToLikeRegex());
    }

    private static bool IsMask(string pattern) => pattern != null && pattern.IndexOfAny(['*', '?']) >= 0;

    #region Storage

    /// <summary>Loads the point list of the current UI language once it differs from the loaded one.</summary>
    private void SyncPointsLanguage()
    {
        var language = Settings.Language == 1 ? 1 : 0;
        if (language == _pointsLanguage) return;
        if (_customDirty && (Anim.Now < _saveRetryAt || !SaveCustomPoints())) return;
        LoadCustomPoints();
        _editor = null;
        _confirmDeleteId = null;
        _confirmReset = false;
        if (_areaDimensions != null && GameController.Game.IsInGameState) RescanArea();
    }

    private void LoadCustomPoints()
    {
        _pointsLanguage = Settings.Language == 1 ? 1 : 0;
        _defaultsImportPending = false;
        List<CustomPoint> points = [];
        var canImport = true;
        try
        {
            if (File.Exists(CustomPointsFile))
                points = JsonConvert.DeserializeObject<List<CustomPoint>>(File.ReadAllText(CustomPointsFile)) ?? [];
        }
        catch (Exception ex)
        {
            canImport = false;
            DebugWindow.LogError($"i16xaNe.Radar: failed to load custom points: {ex.Message}");
            try { File.Copy(CustomPointsFile, CustomPointsFile + ".broken", true); } catch { /* best effort */ }
        }

        var expiredBefore = DateTime.UtcNow.AddDays(-7);
        points.RemoveAll(p => p == null || p.Instance != null && p.CreatedUtc < expiredBefore);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in points)
        {
            if (string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
            {
                p.Id = Guid.NewGuid().ToString("N");
                ids.Add(p.Id);
            }

            p.Name ??= "";
            p.Area ??= "";
            p.Count = Math.Max(1, p.Count);
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
            {
                if (!p.IsBound) p.Enabled = false;
                if (!float.IsFinite(p.X)) p.X = 0;
                if (!float.IsFinite(p.Y)) p.Y = 0;
            }
        }

        _defaultsImportPending = canImport && ImportDefaultPoints(points);
        AssignMissingColors(points);
        lock (_customLock) _customPoints = points;
        if (_defaultsImportPending) SaveCustomPoints();
    }

    /// <summary>
    /// The first time a language is used, its list is filled from the shipped set. A marker file next to the list
    /// remembers that, so points the player deletes later do not come back.
    /// </summary>
    private bool ImportDefaultPoints(List<CustomPoint> points)
    {
        if (File.Exists(DefaultsImportedMarker) || !File.Exists(DefaultPointsFile)) return false;
        try
        {
            var existing = points.Select(BindingIdentity).ToHashSet();
            foreach (var point in ReadDefaultPoints())
            {
                if (!existing.Add(BindingIdentity(point))) continue;
                points.Add(point);
            }

            return true;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xaNe.Radar: failed to import default points: {ex.Message}");
            return false;
        }
    }

    /// <summary>The shipped set for the current language, with fresh ids.</summary>
    private List<CustomPoint> ReadDefaultPoints()
    {
        var points = JsonConvert.DeserializeObject<List<CustomPoint>>(File.ReadAllText(DefaultPointsFile)) ?? [];
        points.RemoveAll(p => p == null || !float.IsFinite(p.X) || !float.IsFinite(p.Y));
        foreach (var point in points)
        {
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
            lock (_customLock)
            {
                WritePoints(CustomPointsFile + ".before-reset", _customPoints);
                WritePoints(CustomPointsFile, points);
                _customPoints = points;
                _customDirty = false;
            }

            if (!File.Exists(DefaultsImportedMarker))
            {
                _defaultsImportPending = true;
                SaveCustomPoints();
            }

            _editor = null;
            _confirmDeleteId = null;
            if (_areaDimensions != null && GameController.Game.IsInGameState) RescanArea();
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xaNe.Radar: failed to reset points: {ex.Message}");
        }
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

    private static void WritePoints(string file, List<CustomPoint> points)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(points, PointJson));
        File.Move(temp, file, true);
    }

    private bool SaveCustomPoints()
    {
        try
        {
            lock (_customLock)
            {
                WritePoints(CustomPointsFile, _customPoints);
                if (_defaultsImportPending)
                {
                    File.WriteAllText(DefaultsImportedMarker, $"{DateTime.UtcNow:O}\n");
                    _defaultsImportPending = false;
                }

                _customDirty = false;
                _saveRetryAt = 0;
            }

            return true;
        }
        catch (Exception ex)
        {
            _customDirty = true;
            _saveRetryAt = Anim.Now + 2f;
            DebugWindow.LogError($"i16xaNe.Radar: failed to save custom points: {ex.Message}");
            return false;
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
        var now = Anim.Now;
        if (_customDirty && now >= _saveRetryAt && now - _customDirtyAt >= 1.5f) SaveCustomPoints();
    }

    public override void OnClose()
    {
        lock (_areaLock)
        {
            _closed = true;
            ClearLocations();
            InvalidateOutline();
        }

        if (_customDirty) SaveCustomPoints();
        DisposeOutlineTextures();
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

    private void UnregisterPoint(CustomPoint point)
    {
        lock (_areaLock)
        {
            if (Array.IndexOf(_entityPoints, point) >= 0)
                _entityPoints = _entityPoints.Where(p => p != point).ToArray();
            if (!_pointLocations.TryRemove(point.Id, out var target)) return;
            foreach (var location in target.Locations) RemoveRoute(new MarkerKey(point.Id, location));
        }
    }

    /// <summary>Re-applies a point after it was edited: shows, moves or removes it in the current zone.</summary>
    private void RefreshPoint(CustomPoint point)
    {
        lock (_areaLock)
        {
            UnregisterPoint(point);
            if (_areaDimensions == null || !point.Enabled || !GameController.Game.IsInGameState || !AppliesToCurrentArea(point)) return;
            if (point.Bind == BindKind.Entity && point.IsBound)
            {
                _entityPoints = [.._entityPoints, point];
                CollectEntityPositions([point]);
            }

            RefreshLocations(point);
        }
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

    #endregion
}
