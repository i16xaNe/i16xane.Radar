using System;
using System.Runtime.CompilerServices;

namespace I16xaNeRadar;

/// <summary>UI language; set from the settings at the start of every frame and menu draw.</summary>
public static class Loc
{
    public static bool En;
    public static string T(string ru, string en) => En ? en : ru;
}

/// <summary>Names of the styles for the menu; the index of a name is the value of its enum.</summary>
public static class Styles
{
    private static readonly string[] OutlineRu = ["Свечение", "Чистая линия", "Двойная линия", "Пунктир", "Рельеф", "Силуэт"];
    private static readonly string[] OutlineEn = ["Glow", "Clean line", "Double line", "Dashed", "Embossed", "Silhouette"];
    private static readonly string[] LineRu = ["Сплошная", "Пунктир", "Точки", "Двойная", "Светящаяся"];
    private static readonly string[] LineEn = ["Solid", "Dashed", "Dotted", "Double", "Glowing"];
    private static readonly string[] FlowRu = ["Нет", "Бегущие точки", "Шевроны", "Стрелки", "Импульс"];
    private static readonly string[] FlowEn = ["None", "Running dots", "Chevrons", "Arrows", "Pulse"];
    private static readonly string[] BadgeRu = ["Плашка", "Свиток", "Пилюля", "Ярлык", "Минимал"];
    private static readonly string[] BadgeEn = ["Plate", "Scroll", "Pill", "Tag", "Minimal"];
    private static readonly string[] LegendRu = ["Классика", "Свиток", "Компакт", "Прогресс"];
    private static readonly string[] LegendEn = ["Classic", "Scroll", "Compact", "Progress"];

    public static string[] OutlineNames => Loc.En ? OutlineEn : OutlineRu;
    public static string[] LineNames => Loc.En ? LineEn : LineRu;
    public static string[] FlowNames => Loc.En ? FlowEn : FlowRu;
    public static string[] BadgeNames => Loc.En ? BadgeEn : BadgeRu;
    public static string[] LegendNames => Loc.En ? LegendEn : LegendRu;

    /// <summary>
    /// Stored index to enum, tolerating out-of-range values from old or hand-edited configs.
    /// Called for every label and path each frame, so it must not allocate.
    /// </summary>
    public static T Get<T>(int index, string[] names) where T : struct, Enum
    {
        var value = Math.Clamp(index, 0, names.Length - 1);
        return Unsafe.As<int, T>(ref value);
    }
}
