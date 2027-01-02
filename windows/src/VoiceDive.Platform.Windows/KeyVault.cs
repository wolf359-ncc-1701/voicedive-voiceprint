using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VoiceDive.Platform.Windows;

public sealed class KeyVault
{
    private static readonly byte[] Purpose = "VoiceDive/OpenRouter/v1"u8.ToArray();
    private readonly string file;
    public KeyVault(string? directory = null) => file = Path.Combine(directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoiceDive"), "openrouter.dpapi");
    public bool Exists => File.Exists(file);
    public void Save(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) || key.Length > 4096)
            throw new ArgumentException("密钥为空或格式不正确。");
        var bytes = Encoding.UTF8.GetBytes(key.Trim());
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, encrypted); File.Move(temp, file, true); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public string? Load()
    {
        if (!Exists) return null;
        if (new FileInfo(file).Length > 64 * 1024) throw new CryptographicException("Invalid credential file.");
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Purpose, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public void Clear()
    {
        if (File.Exists(file)) File.Delete(file);
    }
}
