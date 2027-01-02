using System.IO;
using System.Text.Json;
using VoiceDive.Core;

namespace VoiceDive.App;

internal sealed record Preferences
{
    public string Fast { get; init; } = Brain.DefaultFastModels[0];
    public string Slow { get; init; } = Brain.DefaultSlowModel;
    public bool Online { get; init; }
    public bool Microphone { get; init; }
    public string AsrModelId { get; init; } = "";
    public bool VoiceprintEnabled { get; init; }
    public float VoiceprintThreshold { get; init; } = .55f;
    public bool Spoken { get; init; }
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoiceDive");
    public static Preferences Load(string directory)
    {
        try
        {
            var prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Path.Combine(directory, "settings.json")));
            if (prefs != null && ValidModel(prefs.Fast) && ValidModel(prefs.Slow))
                return prefs with
                {
                    AsrModelId = prefs.AsrModelId ?? "",
                    VoiceprintThreshold = float.IsFinite(prefs.VoiceprintThreshold)
                        ? Math.Clamp(prefs.VoiceprintThreshold, .30f, .80f) : .55f
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }
    public static bool ValidModel(string? value) => value is { Length: > 2 and <= 128 }
        && value.Count(x => x == '/') == 1 && !value.StartsWith('/') && !value.EndsWith('/')
        && value.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '.' or '-' or ':' or '/');
    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "settings.json");
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, file, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
