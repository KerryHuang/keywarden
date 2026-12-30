using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keywarden.Core;

public enum Theme { System, Light, Dark }

/// <summary>不含秘密的偏好設定，以明文 JSON 保存。</summary>
public sealed record Settings(bool RememberComputer = false, int AutoLockMinutes = 15, Theme Theme = Theme.System, Language Language = Language.System,
    string[]? BackupFolders = null, DateTimeOffset? PasswordChangedAt = null)
{
    /// <summary>另存備份的資料夾；沒設定時是空的。</summary>
    public string[] BackupFolders { get; init; } = BackupFolders ?? [];
}

public sealed class SettingsStore(string path)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new NameOrDefault<Theme>(), new NameOrDefault<Language>() } };
    Settings? _current;

    /// <summary>檔案不存在或損壞時用預設值；預設值都是較安全的選項。</summary>
    public Settings Current => _current ??= Load();

    public void Save(Settings settings)
    {
        settings = Clamp(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(settings, Json));
        File.Move(path + ".tmp", path, true);
        _current = settings;
    }

    Settings Load()
    {
        try { return Clamp(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    static Settings Clamp(Settings s) => s with { AutoLockMinutes = Math.Clamp(s.AutoLockMinutes, 1, 240), BackupFolders = [.. s.BackupFolders?.Where(f => !string.IsNullOrWhiteSpace(f)) ?? []] };

    /// <summary>以名稱保存；不認得的值只有這一欄回到預設，不影響其他設定。</summary>
    sealed class NameOrDefault<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Enum.TryParse<TEnum>(reader.GetString(), out var value) && Enum.IsDefined(value)) return value;
            reader.Skip();
            return default;
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
