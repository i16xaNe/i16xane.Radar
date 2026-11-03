using Newtonsoft.Json;

namespace I16xaNeRadar;

public record TargetDescription : TargetDescriptionAlternative
{
    public string DisplayName { get; set; }
    public TargetType TargetType { get; set; }
    public string Color { get; set; }
    public TargetDescriptionAlternative[] Alternatives { get; set; }

    /// <summary>Entry added from the game with I16xaNeRadar; only these are rewritten or removed by the plugin.</summary>
    public bool UserAdded { get; set; }

    /// <summary>The targets.json key (area pattern) this entry was read from.</summary>
    [JsonIgnore]
    public string AreaKey { get; set; }

    internal string EqualityId => $"{Name}#{string.Join(",", Rooms ?? [])}";
}

public record TargetDescriptionAlternative
{
    public string Name { get; set; } = "";
    public string[] Rooms { get; set; }
    public int ExpectedCount { get; set; } = 1;
}
