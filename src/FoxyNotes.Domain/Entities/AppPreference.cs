namespace FoxyNotes.Domain.Entities;

public sealed class AppPreference
{
    private AppPreference()
    {
    }

    public string Key { get; private set; } = string.Empty;
    public string Value { get; private set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; private set; }

    public static AppPreference Create(string key, string value, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new AppPreference
        {
            Key = key.Trim(),
            Value = value,
            UpdatedAt = now
        };
    }

    public void UpdateValue(string value, DateTimeOffset now)
    {
        Value = value;
        UpdatedAt = now;
    }
}
