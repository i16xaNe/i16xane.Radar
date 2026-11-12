using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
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
    private SharpDX.RectangleF _rect;
    private bool _animateNextTexture;
    private readonly ConcurrentDictionary<Vector2, float> _markerSeenAt = new();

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
        // objects already loaded will not be reported again
        foreach (var (_, point) in _entityPoints.ToList()) RegisterPoint(point, true);
    }

    public override void AreaChange(AreaInstance area)
    {
        if (_customDirty) SaveCustomPoints();
        _editor = null;
        StopPathFinding();
        _markerSeenAt.Clear();
        _hadRoute.Clear();
        _resetMarkerLayout = true;
        _vanishing.Clear();
        if (!GameController.Game.IsInGameState && !GameController.Game.IsEscapeState) return;

        try
        {
            var data = GameController.IngameState.Data;
            _heightData = data.RawTerrainHeightData;
            _areaDimensions = data.AreaDimensions;
            _processedTerrainData = Settings.Scan.ClearTriggerableBlockades ? data.GetClearedPathfindingData() : data.RawPathfindingData;

            Interlocked.Increment(ref _areaGeneration);
            _animateNextTexture = true;
            QueueOutlineTexture(immediate: true);
            ScanArea();
            StartPathFinding();
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xaNe.Radar: area scan failed: {ex}");
        }
    }

    private Vector2 GetPlayerGrid()
    {
        var pos = GameController.Game.IngameState.Data.LocalPlayer.PosNum;
        return new Vector2(pos.X * PoeMapExtension.WorldToGridConversion, pos.Y * PoeMapExtension.WorldToGridConversion);
    }

    private SubMap GetVisibleSubMap()
    {
        var map = GameController.Game.IngameState.IngameUi.Map;
        return map.VisibleSubMap == VisibleSubMap.Small ? map.SmallMiniMap : map.LargeMap.AsObject<SubMap>();
    }

    private float HeightAt(int x, int y)
    {
        var h = _heightData;
        if (h == null || y < 0 || y >= h.Length || x < 0 || x >= h[y].Length) return 0;
        return h[y][x];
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

    private MapProjection BuildProjection()
    {
        var player = GameController.Game.IngameState.Data.LocalPlayer;
        var render = player?.GetComponent<Render>();
        var positioned = player?.GetComponent<Positioned>();
        if (render == null || positioned == null) return null;

        var data = GameController.IngameState.Data;
        var subMap = GetVisibleSubMap();
        var playerGrid = GetPlayerGrid();
        var playerScreen = Graphics.GridToMap(playerGrid, new Vector2(positioned.GridX, positioned.GridY), VisibleSubMap.Any);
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
        Loc.En = Settings.Language == 1;
        SyncPointsLanguage();
        // before the early returns below: points edited from the menu are saved in towns and behind panels too
        FlushCustomPoints();
        var now = Anim.Now;
        _dt = float.IsNaN(_lastFrameAt) ? 0 : Math.Clamp(now - _lastFrameAt, 0, 0.1f);
        _lastFrameAt = now;

        TickOutlineBuild();
        UploadPendingTexture();
        if (GameController.Game.IngameState.Data.LocalPlayer == null) return;
        if (!Settings.Display.RenderInPeacefulZones && GameController.Area.CurrentArea.IsPeaceful) return;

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
        if (visibleMap != VisibleSubMap.None && BuildProjection() is { } projection)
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

        DrawWorldPaths(largeMapVisible);
        DrawLegend();
        HandleCustomPointHotkey(largeMapVisible);
        DrawPointEditor();
    }
}
