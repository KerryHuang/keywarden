using System.Text.Json;

namespace Keywarden.Core;

/// <summary>不含秘密的偏好設定，以明文 JSON 保存。</summary>
public sealed record Settings(bool RememberComputer = false, int AutoLockMinutes = 15);

public sealed class SettingsStore(string path)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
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
        try { return Clamp(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    static Settings Clamp(Settings s) => s with { AutoLockMinutes = Math.Clamp(s.AutoLockMinutes, 1, 240) };
}
