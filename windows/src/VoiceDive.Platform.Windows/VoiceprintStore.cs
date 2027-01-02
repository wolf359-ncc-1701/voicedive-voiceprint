using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VoiceDive.Platform.Windows;

/// <summary>Fixed-format, current-user DPAPI template. No recordings, file paths, names or scores.</summary>
internal sealed class VoiceprintStore(string directory)
{
    private static readonly byte[] Purpose = "VoiceDive/CAM++/zh-cn-16k-common/v2/192/f32le"u8.ToArray();
    private readonly string file = Path.Combine(directory, "voiceprint.dat");
    private const int ByteCount = VoiceFeatures.Dimension * sizeof(float);
    public bool Exists => File.Exists(file);

    public float[]? Load()
    {
        try
        {
            if (!Exists || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return null;
            using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is <= 0 or > 16384) return null;
            byte[] cipher = new byte[checked((int)input.Length)];
            input.ReadExactly(cipher);
            var plain = ProtectedData.Unprotect(cipher, Purpose, DataProtectionScope.CurrentUser);
            try
            {
                if (plain.Length != ByteCount) return null;
                var embedding = MemoryMarshal.Cast<byte, float>(plain.AsSpan());
                VoiceFeatures.Normalize(embedding);
                return embedding.ToArray();
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        { return null; }
    }

    public void Save(ReadOnlySpan<float> vector, CancellationToken token)
    {
        if (vector.Length != VoiceFeatures.Dimension) throw new InvalidDataException();
        byte[] plain = MemoryMarshal.AsBytes(vector).ToArray();
        byte[] cipher;
        try
        {
            VoiceFeatures.Normalize(MemoryMarshal.Cast<byte, float>(plain.AsSpan()));
            cipher = ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }

        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(cipher);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, file, overwrite: true);
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    public void Delete()
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
    }
}
