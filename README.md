# i16xane.Radar

Map overlay plugin for ExileApi (Path of Exile): map outline, points of interest and animated paths to them.
Плагин-радар для ExileApi: контур карты, точки интереса и анимированные пути до них.

## Features / Возможности

- Map outline in 6 styles (glow, clean line, double line, dashed, embossed, silhouette) — rebuilt in the background, colours change instantly.
- Paths on the map and in the world: 5 line styles, 5 animations, smoothing, corner rounding, fade near the player; stable while walking.
- Markers with pulse/bob/spin, proximity flash, vanish burst; overlapping markers and labels spread apart automatically.
- 5 label styles and 4 legend styles in a Path of Exile look.
- Custom points: hotkey (F7) on the large map, bound to an object, tile or room and saved to `targets.json` (Radar format) so they survive new layouts.
- Rename, recolour or hide standard targets (stored in `target_overrides.json`, `targets.json` stays untouched).
- Russian / English UI.

## Install / Установка

1. Copy this folder to `ExileApi/Plugins/Source/i16xane.Radar`.
2. Start the HUD — it compiles the plugin on launch.

Settings live in the plugin menu (F12). `targets.json` uses the same format as the original Radar plugin;
entries added in game are marked with `"UserAdded": true`.

## Build

Set the `exapiPackage` environment variable to your ExileApi folder, then `dotnet build`.
