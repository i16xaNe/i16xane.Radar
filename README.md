# i16xane.Radar

Map overlay plugin for ExileApi (Path of Exile): map outline, points of interest and animated paths to them.

## Features

- Map outline in 6 styles (glow, clean line, double line, dashed, embossed, silhouette) - rebuilt in the background, colours change instantly.
- Paths on the map and in the world: 5 line styles, 5 animations, smoothing, corner rounding, fade near the player; stable while walking.
- Markers with pulse/bob/spin, proximity flash, vanish burst; overlapping markers and labels spread apart automatically.
- 5 label styles and 4 legend styles in a Path of Exile look.
- Points are all your own, stored in `custom_points.json` in the plugin config folder:
  - hotkey (F7) on the large map opens the point window: name, colour, binding and where the point shows;
  - bind to an object, tile or room ([1] marks ones that are unique in the zone) so the point is found in any layout,
    or keep plain coordinates for one instance, towns and hideout;
  - search the whole zone by name or bind to a mask such as `*waypoint*`; matches are previewed on the map;
  - show a point in one instance, one zone, every zone or zones by mask (`Map*`);
  - F7 over a marker reopens it to rename, recolour, rebind, disable or delete; the plugin menu lists every point by zone.
- Russian / English UI.

## Install

1. Copy this folder to `ExileApi/Plugins/Source/i16xane.Radar`.
2. Start the HUD - it compiles the plugin on launch.

Settings and the point list live in the plugin menu (F12).

`targets.json` is no longer used. Each UI language keeps its own point list and switching the language swaps it:

| Language | Point list (config folder) | Starts from |
|---|---|---|
| Русский | `custom_points.json` | `default_points.ru.json` (Russian names) |
| English | `custom_points.en.json` | `default_points.json` (the original English targets) |

A list is filled from its default set the first time that language is used. Renames, colours and hidden flags from
an old `target_overrides.json` go to the Russian list (hidden targets come over as disabled points). A menu button
resets the current language's list to its default set.

## Build

Set the `exapiPackage` environment variable to your ExileApi folder, then `dotnet build`.
