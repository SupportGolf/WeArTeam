using System.IO;
using System.Text.Json;

namespace PubgShare;

internal sealed class AppSettings
{
    public string Nickname { get; set; } = "Player";
    public string PlayerId { get; set; } = Guid.NewGuid().ToString("N");

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeArTeam", "settings.json");

    private static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PubgShare", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.PlayerId))
                        loaded.PlayerId = Guid.NewGuid().ToString("N");
                    loaded.Nickname = Sanitize(loaded.Nickname);
                    loaded.Save();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if the settings file is unreadable.
        }

        var created = new AppSettings();
        created.Save();
        return created;
    }

    public void Save()
    {
        Nickname = Sanitize(Nickname);
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string Sanitize(string? nickname)
    {
        var trimmed = (nickname ?? string.Empty).Replace("|", string.Empty).Trim();
        if (trimmed.Length == 0)
            return "Player";
        return trimmed.Length <= 16 ? trimmed : trimmed[..16];
    }
}
