using System.Text.Json;

namespace SoloMod.Core.Profiles;

/// <summary>Reads the fields of one JSON object. Every problem is added to a shared list with the full field path.</summary>
internal sealed class FieldReader(string fileName, string path, JsonElement element, List<ProfileMessage> errors)
{
    private readonly HashSet<string> _known = [];

    public ProfileMessage Message(string field, string text) =>
        new(fileName, path.Length == 0 ? field : $"{path}.{field}", text);

    public void AddError(string field, string text) => errors.Add(Message(field, text));

    /// <summary>Returns null when the field is missing or null, which is an error if it is required.</summary>
    public JsonElement? Read(string field, bool required = true)
    {
        _known.Add(field);
        if (element.TryGetProperty(field, out JsonElement value) && value.ValueKind != JsonValueKind.Null)
        {
            return value;
        }

        if (required)
        {
            AddError(field, "This field is required.");
        }

        return null;
    }

    public string? ReadText(string field, bool required = true)
    {
        if (Read(field, required) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString();
        }

        AddError(field, "This must be text in quotes and not empty.");
        return null;
    }

    /// <summary>Returns null after an error. The field is required unless there is a fallback.</summary>
    public int? ReadInteger(string field, int minimum, int maximum, int? fallback = null)
    {
        if (Read(field, required: fallback is null) is not { } value)
        {
            return fallback;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) &&
            number >= minimum && number <= maximum)
        {
            return number;
        }

        AddError(field, minimum == maximum
            ? $"This must be {minimum}."
            : $"This must be a whole number from {minimum} to {maximum}.");
        return null;
    }

    public IReadOnlyList<JsonElement>? ReadArray(string field)
    {
        if (Read(field) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            return [.. value.EnumerateArray()];
        }

        AddError(field, "This must be a list in square brackets.");
        return null;
    }

    /// <summary>Call this last. A field that nobody asked for is probably misspelled.</summary>
    public void RejectUnknownFields()
    {
        foreach (JsonProperty property in element.EnumerateObject().Where(p => !_known.Contains(p.Name)))
        {
            AddError(property.Name, "This field is not known. Check the spelling.");
        }
    }
}
