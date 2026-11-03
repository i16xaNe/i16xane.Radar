using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore;
using ImGuiNET;
using Newtonsoft.Json;
using SharpDX;
using Vector2 = System.Numerics.Vector2;

namespace I16xaNeRadar;

/// <summary>User changes to a target from targets.json. targets.json itself is never modified.</summary>
public class TargetOverride
{
    public string Key { get; set; }

    /// <summary>Name from targets.json, kept to show hidden targets in the menu.</summary>
    public string OriginalName { get; set; }

    public string Name { get; set; }
    public uint? Rgba { get; set; }
    public bool Hidden { get; set; }

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(Name) && Rgba == null && !Hidden;
}

/// <summary>
/// Renaming, recolouring and hiding the standard targets. Changes are keyed by the target description,
/// so they apply to that target in every zone, and live in target_overrides.json next to the settings.
/// </summary>
public partial class I16xaNeRadar
{
    private readonly object _overrideLock = new();
    private Dictionary<string, TargetOverride> _overrides = new();
    private string _editingTargetKey;

    private string OverridesFile => Path.Combine(ConfigDirectory ?? DirectoryFullName, "target_overrides.json");

    private static string TargetKey(TargetLocations target) =>
        target.Target.Name.StartsWith(CustomPrefix) ? target.Target.Name : target.Target.EqualityId;

    private static bool IsCustom(string key) => key.StartsWith(CustomPrefix);

    private void LoadOverrides()
    {
        try
        {
            if (!File.Exists(OverridesFile)) return;
            var list = JsonConvert.DeserializeObject<List<TargetOverride>>(File.ReadAllText(OverridesFile)) ?? [];
            lock (_overrideLock) _overrides = list.Where(x => x.Key != null).ToDictionary(x => x.Key);
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to load target overrides: {ex.Message}");
        }
    }

    private void SaveOverrides()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OverridesFile)!);
            string json;
            lock (_overrideLock)
            {
                foreach (var empty in _overrides.Values.Where(x => x.IsEmpty).Select(x => x.Key).ToList())
                    _overrides.Remove(empty);
                json = JsonConvert.SerializeObject(_overrides.Values.ToList(), Formatting.Indented);
            }

            File.WriteAllText(OverridesFile, json);
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"i16xane.Radar: failed to save target overrides: {ex.Message}");
        }
    }

    private TargetOverride GetOverride(string key)
    {
        lock (_overrideLock) return _overrides.GetValueOrDefault(key);
    }

    private TargetOverride GetOrCreateOverride(TargetLocations target)
    {
        var key = TargetKey(target);
        lock (_overrideLock)
        {
            if (!_overrides.TryGetValue(key, out var o))
                _overrides[key] = o = new TargetOverride { Key = key, OriginalName = target.DisplayName };
            return o;
        }
    }

    private bool IsHidden(TargetDescription target) =>
        !target.Name.StartsWith(CustomPrefix) && GetOverride(target.EqualityId)?.Hidden == true;

    private string NameOf(TargetLocations target)
    {
        if (IsCustom(TargetKey(target))) return target.DisplayName;
        var name = GetOverride(target.Target.EqualityId)?.Name;
        return string.IsNullOrWhiteSpace(name) ? target.DisplayName : name;
    }

    private Color? OverrideColor(string key) => GetOverride(key)?.Rgba is { } rgba ? Color.FromRgba(rgba) : null;

    private void RenameTarget(TargetLocations target, string name)
    {
        if (target.Target.UserAdded)
        {
            // own entries are edited in targets.json itself
            target.Target.DisplayName = name;
            MarkTargetsDirty();
        }
        else
        {
            GetOrCreateOverride(target).Name = name;
        }

        foreach (var location in target.Locations)
            if (_routes.TryGetValue(location, out var route))
                route.Name = NameOf(target);
        if (!target.Target.UserAdded) SaveCustomPointsSoon();
    }

    private void SetTargetHidden(TargetLocations target, bool hidden)
    {
        GetOrCreateOverride(target).Hidden = hidden;
        foreach (var location in target.Locations)
        {
            if (hidden)
            {
                RemoveRoute(location);
                _hadRoute.Remove(location);
            }
            else
            {
                _markerSeenAt.TryRemove(location, out _);
                AddRoute(location, target, null);
            }
        }

        SaveOverrides();
    }

    private void ResetTarget(TargetLocations target)
    {
        var wasHidden = IsHidden(target.Target);
        lock (_overrideLock) _overrides.Remove(TargetKey(target));
        if (wasHidden) SetTargetHidden(target, false);
        foreach (var location in target.Locations)
            if (_routes.TryGetValue(location, out var route))
                route.Name = target.DisplayName;
        SaveOverrides();
    }

    /// <summary>Restores a hidden target that may not be in the current zone.</summary>
    private void UnhideByKey(string key)
    {
        if (_clusteredTargetLocations.TryGetValue(key, out var target))
        {
            SetTargetHidden(target, false);
            return;
        }

        if (GetOverride(key) is { } o) o.Hidden = false;
        SaveOverrides();
    }

    private Color CurrentColor(TargetLocations target) =>
        target.Locations.Length > 0 ? ColorFor(target.Locations[0], target.Target)() : Settings.Targets.DefaultColor.Value;

    private void DrawTargetColorChoice(string id, TargetLocations target)
    {
        var color = CurrentColor(target);
        if (!ColorRow("t" + id, ref color)) return;
        if (target.Target.UserAdded)
        {
            target.Target.Color = ToAbgrHex(color);
            MarkTargetsDirty();
            return;
        }

        GetOrCreateOverride(target).Rgba = (uint)color.ToRgba();
        SaveCustomPointsSoon();
    }

    private static string DescribeBinding(TargetDescription t) =>
        t.Rooms is { Length: > 0 } ? $"{T("комната", "room")} {ShortName(t.Rooms[0])}"
        : t.TargetType == TargetType.Entity ? $"{T("объект", "object")} {ShortName(t.Name)}"
        : $"{T("тайл", "tile")} {ShortName(t.Name)}";
    /// <summary>In-game window for a standard target (opened with the hotkey over its marker).</summary>
    private void DrawTargetEditor()
    {
        var key = _editingTargetKey;
        if (key == null) return;
        if (!_clusteredTargetLocations.TryGetValue(key, out var target))
        {
            _editingTargetKey = null;
            return;
        }

        var own = target.Target.UserAdded;
        ImGui.SetNextWindowPos(_editorPos, ImGuiCond.Appearing);
        var open = true;
        if (ImGui.Begin(T("Цель", "Target") + "###I16xaNeRadarTargetEditor", ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.TextDisabled(own
                ? $"{T("Ваша точка в targets.json", "Your point in targets.json")}: {DescribeBinding(target.Target)}, {T("зона", "zone")} «{target.Target.AreaKey}»"
                : $"{T("Стандартная цель", "Standard target")}: {target.DisplayName}");

            var name = NameOf(target);
            ImGui.SetNextItemWidth(220);
            if (ImGui.InputText(T("Название", "Name"), ref name, 64)) RenameTarget(target, name);

            ImGui.TextUnformatted(T("Цвет", "Colour"));
            DrawTargetColorChoice("editor", target);

            ImGui.Separator();
            if (ImGui.Button(T("Готово", "Done")) || ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter))
                open = false;
            ImGui.SameLine();
            if (own)
            {
                if (ImGui.Button(T("Удалить из targets.json", "Delete from targets.json")))
                {
                    RemoveUserTarget(target.Target);
                    open = false;
                }
            }
            else
            {
                if (ImGui.Button(T("Скрыть цель", "Hide target")))
                {
                    SetTargetHidden(target, true);
                    open = false;
                }

                if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Убирает маркер, путь и строку в легенде.\nВернуть можно в меню плагина: «Скрытые цели».", "Removes the marker, path and legend row.\nRestore it in the plugin menu: Hidden targets."));
                ImGui.SameLine();
                if (ImGui.Button(T("Сбросить", "Reset"))) ResetTarget(target);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(T("Вернуть исходные название и цвет", "Restore the original name and colour"));
                ImGui.TextDisabled(T("Изменения действуют для этой цели во всех зонах", "Changes apply to this target in every zone"));
            }
        }

        ImGui.End();
        if (!open)
        {
            _editingTargetKey = null;
            if (own) SaveUserTargets();
            else SaveOverrides();
        }
    }
}
