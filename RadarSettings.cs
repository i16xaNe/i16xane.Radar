using ExileCore.Shared.Interfaces;
using ExileCore.Shared.Nodes;
using Newtonsoft.Json;
using SharpDX;

namespace I16xaNeRadar;

// Plain data: captions, tooltips and layout live in RadarSettingsUi.cs.
// Style choices are stored as indices into the name arrays in Styles.
// Defaults are the author's tuned config.

/// <summary>Accent colours from the Path of Exile UI: dark leather and old gold.</summary>
public static class PoeColors
{
    public static readonly Color Gold = new Color(200, 170, 110, 255);
    public static readonly Color PaleGold = new Color(225, 205, 160, 255);
    public static readonly Color Leather = new Color(18, 14, 10, 200);
}

public class OutlineSettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(true);
    public int Type { get; set; }
    public ColorNode EdgeColor { get; set; } = new ColorNode(new Color(255, 255, 255, 100));
    public ColorNode GlowColor { get; set; } = new ColorNode(new Color(255, 255, 255, 100));
    public RangeNode<float> GlowRadius { get; set; } = new RangeNode<float>(0.25f, 0f, 8f);
    public RangeNode<float> GlowIntensity { get; set; } = new RangeNode<float>(0.05f, 0f, 1f);
    public ColorNode FillColor { get; set; } = new ColorNode(new Color(255, 255, 255, 10));
    public RangeNode<float> InnerShade { get; set; } = new RangeNode<float>(0.72f, 0f, 1f);
    public RangeNode<int> EdgeThickness { get; set; } = new RangeNode<int>(1, 1, 3);
    public ToggleNode HeightAdjust { get; set; } = new ToggleNode(true);
    public RangeNode<int> MaximumTextureDimension { get; set; } = new RangeNode<int>(4096, 512, 4096);
}

public class AnimationSettings
{
    public ToggleNode FadeInMap { get; set; } = new ToggleNode(true);
    public RangeNode<float> FadeInDuration { get; set; } = new RangeNode<float>(0.5f, 0.1f, 3f);
    public ToggleNode ScanRing { get; set; } = new ToggleNode(true);
    public ToggleNode BreathingOutline { get; set; } = new ToggleNode(false);
    public ToggleNode MapOpenFade { get; set; } = new ToggleNode(true);
    public ToggleNode PulsingMarkers { get; set; } = new ToggleNode(true);
    public ToggleNode MarkerBob { get; set; } = new ToggleNode(true);
    public ToggleNode MarkerSpin { get; set; } = new ToggleNode(false);
    public ToggleNode ProximityFlash { get; set; } = new ToggleNode(true);
    public RangeNode<int> ProximityDistance { get; set; } = new RangeNode<int>(25, 5, 100);
    public ToggleNode VanishBurst { get; set; } = new ToggleNode(true);
    public RangeNode<float> FlowSpeed { get; set; } = new RangeNode<float>(19.2f, 0.5f, 40f);
    public ToggleNode PathDrawIn { get; set; } = new ToggleNode(true);
    public RangeNode<float> PathInertia { get; set; } = new RangeNode<float>(0.7f, 0f, 1f);
    public ToggleNode PathBreathing { get; set; } = new ToggleNode(true);
    public ToggleNode LegendAnimation { get; set; } = new ToggleNode(true);
}

public class MapPathSettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(true);
    public int Line { get; set; } = 3;
    public int Flow { get; set; } = 2;
    public RangeNode<float> Thickness { get; set; } = new RangeNode<float>(5f, 1f, 12f);
    public RangeNode<float> Opacity { get; set; } = new RangeNode<float>(0.75f, 0.1f, 1f);
    public ToggleNode DarkUnderlay { get; set; } = new ToggleNode(true);
    public RangeNode<float> FlowSpacing { get; set; } = new RangeNode<float>(75f, 3f, 150f);
    public RangeNode<int> Smoothing { get; set; } = new RangeNode<int>(12, 1, 20);
    public RangeNode<int> Rounding { get; set; } = new RangeNode<int>(2, 0, 4);
    public RangeNode<float> NearFade { get; set; } = new RangeNode<float>(75f, 0f, 150f);
}

public class WorldPathSettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(true);
    public ToggleNode OnlyWithClosedMap { get; set; } = new ToggleNode(true);
    public int Line { get; set; } = 3;
    public int Flow { get; set; } = 2;
    public RangeNode<float> Thickness { get; set; } = new RangeNode<float>(10f, 1f, 20f);
    public RangeNode<int> MaxLength { get; set; } = new RangeNode<int>(250, 20, 2000);
    public RangeNode<float> FlowSpacing { get; set; } = new RangeNode<float>(25f, 3f, 150f);
    public RangeNode<int> Smoothing { get; set; } = new RangeNode<int>(12, 1, 20);
    public RangeNode<int> Rounding { get; set; } = new RangeNode<int>(2, 0, 4);
    public RangeNode<float> NearFade { get; set; } = new RangeNode<float>(60f, 0f, 150f);
}

public class MarkerSettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(true);
    public RangeNode<float> Size { get; set; } = new RangeNode<float>(15f, 2f, 30f);
    public ToggleNode OffscreenArrows { get; set; } = new ToggleNode(true);
    public ToggleNode ShowLabels { get; set; } = new ToggleNode(true);
    public int Badge { get; set; } = 2;
    public ToggleNode ShowDistanceInLabel { get; set; } = new ToggleNode(false);
    public ToggleNode AvoidOverlap { get; set; } = new ToggleNode(true);
    public ColorNode LabelTextColor { get; set; } = new ColorNode(new Color(255, 255, 255, 255));
    public ColorNode LabelBackground { get; set; } = new ColorNode(PoeColors.Leather);
    public ColorNode FrameColor { get; set; } = new ColorNode(new Color(120, 95, 55, 200));
}

public class LegendSettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(true);
    public int Type { get; set; } = 3;
    public RangeNode<int> PositionX { get; set; } = new RangeNode<int>(100, 0, 4000);
    public RangeNode<int> PositionY { get; set; } = new RangeNode<int>(100, 0, 4000);
    public ToggleNode ShowDistance { get; set; } = new ToggleNode(false);
    public RangeNode<int> MaxRows { get; set; } = new RangeNode<int>(10, 1, 40);
    public RangeNode<float> RowSpacing { get; set; } = new RangeNode<float>(1f, 0.8f, 2f);
}

/// <summary>How a zone is read: what points can be bound to and where paths may go.</summary>
public class ScanSettings
{
    /// <summary>Paths go through doors and levers that can be opened.</summary>
    public ToggleNode ClearTriggerableBlockades { get; set; } = new ToggleNode(true);

    /// <summary>Points can be bound to tile .tdt paths, not only to tile names.</summary>
    [JsonProperty("IncludeTilePathsAsTargets")]
    public ToggleNode MatchTilePaths { get; set; } = new ToggleNode(true);
}

public class CustomPointSettings
{
    /// <summary>Hotkey adding and editing points; existing points are shown either way.</summary>
    public ToggleNode Enable { get; set; } = new ToggleNode(true);

    public HotkeyNodeV2 Hotkey { get; set; } = new HotkeyNodeV2(System.Windows.Forms.Keys.F7);
    public ColorNode DefaultColor { get; set; } = new ColorNode(new Color(220, 150, 60, 255));
    public ToggleNode InstanceOnlyByDefault { get; set; } = new ToggleNode(true);
    public ToggleNode OpenEditorOnAdd { get; set; } = new ToggleNode(true);

    /// <summary>How far from the spot (grid cells) objects and tiles are offered as bindings.</summary>
    public RangeNode<int> SearchRadius { get; set; } = new RangeNode<int>(30, 10, 150);
}

/// <summary>Where the radar draws and how it is aligned with the game map.</summary>
public class DisplaySettings
{
    public ToggleNode RenderInPeacefulZones { get; set; } = new ToggleNode(false);
    public ToggleNode IgnoreFullscreenPanels { get; set; } = new ToggleNode(false);
    public ToggleNode IgnoreLargePanels { get; set; } = new ToggleNode(false);
    public RangeNode<float> CustomScale { get; set; } = new RangeNode<float>(1, 0.1f, 10);
    public RangeNode<int> MapCenterOffsetX { get; set; } = new RangeNode<int>(0, -1000, 1000);
    public RangeNode<int> MapCenterOffsetY { get; set; } = new RangeNode<int>(0, -1000, 1000);
}

public class I16xaNeRadarSettings : ISettings
{
    /// <summary>Required by ExileCore; toggled from the HUD plugin list, not shown in our menu.</summary>
    public ToggleNode Enable { get; set; } = new ToggleNode(true);

    /// <summary>0 = Русский, 1 = English.</summary>
    public int Language { get; set; }

    /// <summary>Menu colours: true = from the current ExileApi theme, false = the built-in dark gold look.</summary>
    public ToggleNode MenuFromTheme { get; set; } = new ToggleNode(true);

    public OutlineSettings Outline { get; set; } = new OutlineSettings();
    public MarkerSettings Markers { get; set; } = new MarkerSettings();
    public MapPathSettings MapPaths { get; set; } = new MapPathSettings();
    public WorldPathSettings WorldPaths { get; set; } = new WorldPathSettings();
    public LegendSettings Legend { get; set; } = new LegendSettings();
    public AnimationSettings Animation { get; set; } = new AnimationSettings();
    public CustomPointSettings CustomPoints { get; set; } = new CustomPointSettings();

    // the two groups below keep the names they were first saved under, so existing settings are not lost
    [JsonProperty("Targets")]
    public ScanSettings Scan { get; set; } = new ScanSettings();

    [JsonProperty("Debug")]
    public DisplaySettings Display { get; set; } = new DisplaySettings();
}
