using System;
using System.Collections.Concurrent;
using System.Linq;
using ExileCore;
using ExileCore.PoEMemory.Components;
using ExileCore.PoEMemory.Elements;
using ExileCore.Shared.Enums;
using ExileCore.Shared.Helpers;
using GameOffsets.Native;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

public partial class I16xaNeRadar : BaseSettingsPlugin<I16xaNeRadarSettings>
{
    public const float GridToWorldMultiplier = PoeMapExtension.TileToWorldConversion / (float)PoeMapExtension.TileToGridConversion;

    private float[][] _heightData;
    private int[][] _processedTerrainData;
    private Vector2i? _areaDimensions;
    private volatile bool _closed;
    private float _nextAreaScanAt;
    private SharpDX.RectangleF _rect;
    private readonly ConcurrentDictionary<MarkerKey, float> _markerSeenAt = new();

    // frame timing and render-thread animation state
    private float _lastFrameAt = float.NaN;
    private float _dt;
    private VisibleSubMap _lastVisibleMap = VisibleSubMap.None;
    private float _mapShownAt = float.NegativeInfinity;
    private float _mapFade = 1f;

    public override bool Initialise()
    {
        Name = "i16xaNe.Radar";
        return true;
    }

    public override void OnLoad()
    {
        LoadCustomPoints();
        Input.RegisterKey(Settings.CustomPoints.Hotkey.Value);
    }

    /// <summary>Rescan the zone (after changing search settings).</summary>
    private void RescanArea()
    {
        AreaChange(GameController.Area.CurrentArea);
    }

    public override void AreaChange(AreaInstance area)
    {
        if (_customDirty) SaveCustomPoints();
        lock (_areaLock)
        {
            if (_closed) return;
            _editor = null;
            ClearLocations();
            InvalidateOutline();
            _heightData = null;
            _processedTerrainData = null;
            _areaDimensions = null;
            _markerSeenAt.Clear();
            _markerOffsets.Clear();
            _labelLifts.Clear();
            _lastVisibleMap = VisibleSubMap.None;
            _nextAreaScanAt = 0;
            if (GameController.Game.IsInGameState || GameController.Game.IsEscapeState) TryScanArea(Anim.Now);
        }
    }

    private void TryScanArea(float now)
    {
        lock (_areaLock)
        {
            if (_closed || _areaDimensions != null || now < _nextAreaScanAt) return;
            _nextAreaScanAt = now + 0.5f;
            try
            {
                var data = GameController.IngameState.Data;
                var terrain = Settings.Scan.ClearTriggerableBlockades ? data.GetClearedPathfindingData() : data.RawPathfindingData;
                if (terrain is not { Length: > 0 } || data.AreaDimensions is not { X: > 0, Y: > 0 } dimensions) return;
                _heightData = data.RawTerrainHeightData;
                _processedTerrainData = terrain;
                _areaDimensions = dimensions;
                ScanArea();
                QueueOutlineTexture(immediate: true);
            }
            catch (Exception ex)
            {
                ClearLocations();
                _heightData = null;
                _processedTerrainData = null;
                _areaDimensions = null;
                DebugWindow.LogError($"i16xaNe.Radar: area scan failed: {ex}");
            }
        }
    }

    private Vector2 GetPlayerGrid()
    {
        return ToPlayerGrid(GameController.Game.IngameState.Data.LocalPlayer.PosNum);
    }

    private static Vector2 ToPlayerGrid(System.Numerics.Vector3 pos)
    {
        return new Vector2(pos.X * PoeMapExtension.WorldToGridConversion, pos.Y * PoeMapExtension.WorldToGridConversion);
    }

    private float HeightAt(int x, int y)
    {
        var h = _heightData;
        return h != null && (uint)y < (uint)h.Length && h[y] is { } row && (uint)x < (uint)row.Length ? row[x] : 0;
    }

    /// <summary>
    /// Grid -> map screen transform, sampled once per frame. The game's map projection is linear,
    /// so three basis vectors are enough to project thousands of path points cheaply.
    /// </summary>
    private sealed class MapProjection
    {
        public Vector2 PlayerGrid;
        public Vector2 Origin;
        public Vector2 Ex, Ey, Ez;
        public float PlayerZ;
        public Func<int, int, float> Height;

        /// <summary>Inverse of <see cref="ToScreen"/> on the terrain surface (a few fixed-point steps for the height).</summary>
        public Vector2 FromScreen(Vector2 screen)
        {
            var det = Ex.X * Ey.Y - Ey.X * Ex.Y;
            if (MathF.Abs(det) < 1e-6f) return PlayerGrid;
            var grid = PlayerGrid;
            var height = PlayerZ;
            for (var i = 0; i < 4; i++)
            {
                var v = screen - Origin - Ez * (height - PlayerZ);
                grid = PlayerGrid + new Vector2((v.X * Ey.Y - Ey.X * v.Y) / det, (Ex.X * v.Y - v.X * Ex.Y) / det);
                height = Height((int)grid.X, (int)grid.Y);
            }

            return grid;
        }

        public Vector2 ToScreen(Vector2 grid, bool terrainHeight = true)
        {
            var dz = -PlayerZ;
            if (terrainHeight) dz += Height((int)grid.X, (int)grid.Y);
            var d = grid - PlayerGrid;
            return Origin + Ex * d.X + Ey * d.Y + Ez * dz;
        }
    }

    private MapProjection BuildProjection(Vector2 playerGrid, SubMap subMap, VisibleSubMap visibleMap)
    {
        var player = GameController.Game.IngameState.Data.LocalPlayer;
        var render = player?.GetComponent<Render>();
        var positioned = player?.GetComponent<Positioned>();
        if (render == null || positioned == null) return null;

        var data = GameController.IngameState.Data;
        var playerScreen = Graphics.GridToMap(playerGrid, new Vector2(positioned.GridX, positioned.GridY), visibleMap);
        var scale = Settings.Display.CustomScale.Value;
        var zero = data.TranslateGridDeltaToMapDelta(subMap, Vector2.Zero, 0);
        const float zProbe = 100f;
        return new MapProjection
        {
            PlayerGrid = playerGrid,
            Origin = playerScreen + new Vector2(Settings.Display.MapCenterOffsetX.Value, Settings.Display.MapCenterOffsetY.Value) + zero * scale,
            Ex = (data.TranslateGridDeltaToMapDelta(subMap, Vector2.UnitX, 0) - zero) * scale,
            Ey = (data.TranslateGridDeltaToMapDelta(subMap, Vector2.UnitY, 0) - zero) * scale,
            Ez = (data.TranslateGridDeltaToMapDelta(subMap, Vector2.Zero, zProbe) - zero) / zProbe * scale,
            PlayerZ = render.UnclampedHeight,
            Height = HeightAt,
        };
    }

    public override void Render()
    {
        if (_closed) return;
        // before the early returns below: points edited from the menu are saved in towns and behind panels too
        SyncPointsLanguage();
        Loc.En = PointsEnglish;
        FlushCustomPoints();
        var now = Anim.Now;
        _dt = float.IsNaN(_lastFrameAt) ? 0 : Math.Clamp(now - _lastFrameAt, 0, 0.1f);
        _lastFrameAt = now;

        if (GameController.Game.IngameState?.Data?.LocalPlayer is not { } player)
        {
            _pathPlayer = null;
            return;
        }

        if (_areaDimensions == null && (GameController.Game.IsInGameState || GameController.Game.IsEscapeState)) TryScanArea(now);
        if (_areaDimensions == null) return;
        TickOutlineBuild();
        UploadPendingTexture();

        var playerGrid = ToPlayerGrid(player.PosNum);
        UpdateRoutes(playerGrid.Truncate(), now);
        if (!Settings.Display.RenderInPeacefulZones && GameController.Area.CurrentArea?.IsPeaceful == true) return;

        var ingameUi = GameController.Game.IngameState.IngameUi;
        if (!Settings.Display.IgnoreFullscreenPanels && ingameUi.FullscreenPanels.Any(x => x.IsVisible)) return;
        if (!Settings.Display.IgnoreLargePanels && ingameUi.LargePanels.Any(x => x.IsVisible)) return;

        _rect = GameController.Window.GetWindowRectangle() with { Location = SharpDX.Vector2.Zero };
        if (ingameUi.OpenRightPanel.IsVisible) _rect.Right = ingameUi.OpenRightPanel.GetClientRectCache.Left;
        if (ingameUi.OpenLeftPanel.IsVisible) _rect.Left = ingameUi.OpenLeftPanel.GetClientRectCache.Right;

        var visibleMap = ingameUi.Map.VisibleSubMap;
        var largeMapVisible = visibleMap == VisibleSubMap.Large;
        if (visibleMap != _lastVisibleMap)
        {
            if (visibleMap != VisibleSubMap.None) _mapShownAt = now;
            _lastVisibleMap = visibleMap;
        }

        _mapFade = Settings.Animation.MapOpenFade ? Anim.EaseOutCubic((now - _mapShownAt) / 0.3f) : 1f;
        _lastProjection = null;
        _markerScreen.Clear();
        if (visibleMap != VisibleSubMap.None &&
            BuildProjection(playerGrid, largeMapVisible ? ingameUi.Map.LargeMap.AsObject<SubMap>() : ingameUi.Map.SmallMiniMap, visibleMap) is { } projection)
        {
            _lastProjection = projection;
            _offscreen.Clear();
            using (largeMapVisible ? Graphics.BeginRectClip(_rect) : Graphics.MapSurfaceClip(VisibleSubMap.Any))
            {
                DrawOutline(projection);
                DrawScanRing(projection);
                DrawMapPaths(projection);
                DrawMarkers(projection, largeMapVisible);
                DrawEditorPreview(projection);
            }

            if (largeMapVisible) DrawOffscreenArrows();
        }

        DrawWorldPaths(largeMapVisible, playerGrid);
        DrawLegend();
        HandleCustomPointHotkey(largeMapVisible);
        DrawPointEditor();
    }
}
