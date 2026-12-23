using System.IO;
using System.Text.Json;

namespace ScreenRec;

/// <summary>Kept per user in %LocalAppData%\ScreenRecorder.</summary>
sealed class Settings
{
    public string Folder { get; set; } = DefaultFolder();
    public string Mic { get; set; } = "";
    public bool ShowNotes { get; set; } = true;
    public double NotesFont { get; set; } = 24;
    public double NotesOpacity { get; set; } = 0.9;
    public double ScrollSpeed { get; set; } = 30;
    public int[]? NotesRect { get; set; }

    static readonly string Dir = Environment.GetEnvironmentVariable("SCREENREC_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenRecorder");
    static string DefaultFolder()
    {
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos); // empty if the folder was removed
        if (videos == "") videos = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(videos, "Screen Recordings");
    }

    static string FilePath => Path.Combine(Dir, "settings.json");
    static string NotesPath => Path.Combine(Dir, "notes.txt");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); } catch { return new(); }
    }
    public void Save() => Write(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    public static string? LoadNotes() { try { return File.ReadAllText(NotesPath); } catch { return null; } }
    public static void SaveNotes(string text) => Write(NotesPath, text);

    static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
