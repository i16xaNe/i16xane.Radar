# i16xane.Radar

Map overlay plugin for ExileApi (Path of Exile): map outline, points of interest and animated paths to them.

## Features

- Map outline in 6 styles (glow, clean line, double line, dashed, embossed, silhouette) — rebuilt in the background, colours change instantly.
- Paths on the map and in the world: 5 line styles, 5 animations, smoothing, corner rounding, fade near the player; stable while walking.
- Markers with pulse/bob/spin, proximity flash, vanish burst; overlapping markers and labels spread apart automatically.
- 5 label styles and 4 legend styles in a Path of Exile look.
- Points are all your own, stored in `custom_points.json` in the plugin config folder:
  - hotkey (F7) on the large map opens the point window: name, colour, binding and where the point shows;
  - bind to an object, tile or room (★ marks ones that are unique in the zone) so the point is found in any layout,
    or keep plain coordinates for one instance, towns and hideout;
  - search the whole zone by name or bind to a mask such as `*waypoint*`; matches are previewed on the map;
  - show a point in one instance, one zone, every zone or zones by mask (`Map*`);
  - F7 over a marker reopens it to rename, recolour, rebind, disable or delete; the plugin menu lists every point by zone.
- Russian / English UI.

## Install

1. Copy this folder to `ExileApi/Plugins/Source/i16xane.Radar`.
2. Start the HUD — it compiles the plugin on launch.

Settings and the point list live in the plugin menu (F12).

`targets.json` is no longer used. A default point set is copied into your points once, on the first start,
and picked by the plugin language: `default_points.ru.json` (Russian names) for Русский, `default_points.json`
(the original English targets) for English. Renames, colours and hidden flags from an old `target_overrides.json`
are applied on that import (hidden targets come over as disabled points). After that the sets are only read again
from the menu button that replaces all points with the set of the current language.

## Build

Set the `exapiPackage` environment variable to your ExileApi folder, then `dotnet build`.
