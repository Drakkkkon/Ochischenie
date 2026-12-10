using System.Text.Json;

namespace MoeOchistka.Core;

/// <summary>Настройки программы: лежат в %LOCALAPPDATA%\Moe_ochistka\settings.json.</summary>
public sealed class Settings
{
    public bool Background { get; set; }
    public bool AutoClean { get; set; }
    public DateTime LastRunUtc { get; set; } = DateTime.MinValue;

    public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moe_ochistka", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length < 4096)
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception)
        {
        }

        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception)
        {
        }
    }
}
