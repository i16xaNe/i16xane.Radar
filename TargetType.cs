using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace I16xaNeRadar;

[JsonConverter(typeof(StringEnumConverter))]
public enum TargetType
{
    Tile,
    Entity
}
