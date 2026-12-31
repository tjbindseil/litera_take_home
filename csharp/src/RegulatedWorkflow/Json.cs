using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RegulatedWorkflow;

public static class Json
{
    /// <summary>For output only. Untrusted input goes through <see cref="Validation"/>.</summary>
    public static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Output goes to a console or log, never into HTML, so keep it readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };
}

/// <summary>
/// Maps an enum to its JSON names. Parsing is exact, unlike JsonStringEnumConverter,
/// which also accepts numbers and other casings.
/// </summary>
public static class WireName<T> where T : struct, Enum
{
    private static readonly Dictionary<string, T> ByName = Enum.GetValues<T>().ToDictionary(
        v => typeof(T).GetField(v.ToString())!
            .GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name,
        StringComparer.Ordinal);

    private static readonly Dictionary<T, string> ByValue = ByName.ToDictionary(p => p.Value, p => p.Key);

    public static T? Parse(string? name) =>
        name is not null && ByName.TryGetValue(name, out var value) ? value : null;

    public static string Of(T value) => ByValue[value];
}
