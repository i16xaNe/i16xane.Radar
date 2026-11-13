# i16xaNe.Radar

Map overlay plugin for ExileApi (Path of Exile): map outline, points of interest and animated paths to them.

## Features

- Map outline in 6 styles (glow, clean line, double line, dashed, embossed, silhouette) - rebuilt in the background, colours change instantly.
- Paths on the map and in the world: 5 line styles, 5 animations, smoothing, corner rounding, fade near the player; stable while walking.
- Markers with pulse/bob/spin, proximity flash, vanish burst; overlapping markers and labels spread apart automatically.
- 5 label styles and 4 legend styles in a Path of Exile look.
- Points are all your own:
  - hotkey (F7) on the large map opens the point window: name, colour, binding and where the point shows;
  - bind to an object, tile or room ([1] marks ones that are unique in the zone) so the point is found in any layout,
    or keep plain coordinates for one instance, towns and hideout;
  - search the whole zone by name or bind to a mask such as `*waypoint*`; matches are previewed on the map;
  - show a point in one instance, one zone, every zone or zones by mask (`Map*`);
  - F7 over a marker reopens it to rename, recolour, rebind, disable or delete; the plugin menu lists every point by zone.
- Russian / English UI, each language with its own point list.

## Install

Needs ExileApi 329.20 or newer: the plugin draws with Hexa.NET.ImGui, which the HUD ships since that version.

1. Copy this folder to `ExileApi/Plugins/Source/i16xaNe.Radar`.
2. Start the HUD - it compiles the plugin on launch.

## Menu

The plugin menu (F12) has a sidebar with the sections and the RU / EN switch at the bottom, the settings of a section as
rows (label left, control right) with the rest behind "All settings of the section", and a live preview on the right:
a small made-up level drawn by the same code as the overlay. Look - Menu colours picks the colours of the current
ExileApi theme or the built-in dark gold.

## Points

Each UI language keeps its own point list in the plugin config folder (`config/I16xaNeRadar`), and switching the
language swaps it:

| Language | Point list | Starts from |
|---|---|---|
| Русский | `custom_points.json` | `default_points.ru.json` (Russian names) |
| English | `custom_points.en.json` | `default_points.json` |

A list is filled from its default set the first time that language is used. Points - All settings of the section has
a button that resets the current language's list to its default set (the old list is kept next to it as
`.before-reset`).

## Source

| File | What is in it |
|---|---|
| `Radar.cs` | The plugin: zone change, map projection, the frame |
| `RadarSettings.cs` | Settings data |
| `CustomPoints.cs` | The point model, the point lists and their files |
| `PointLocations.cs` | Finding the points in a zone (tiles, objects, rooms) and the routes to them |
| `PathFinder.cs`, `KMeans.cs` | Shortest paths on the walkable grid; grouping tiles into marks |
| `PointEditor.cs` | The in-game point window and the hotkey |
| `Outline.cs` | The outline textures |
| `Drawing.cs`, `Canvas.cs` | Outline, paths, markers, labels and legend; drawn to the overlay or into the menu preview |
| `RadarSettingsUi.cs`, `PointsPage.cs`, `MenuPreview.cs`, `MenuTheme.cs` | The menu |
| `Localization.cs`, `Shared.cs` | Language, style names, small shared types |

## Build

Set the `exapiPackage` environment variable to your ExileApi folder (the one with `ExileCore.dll`), then `dotnet build`.
