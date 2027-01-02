using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SherpaOnnx;

namespace VoiceDive.Platform.Windows;

/// <summary>Bind the exact x64 pair shipped by org.k2fsa.sherpa.onnx.runtime.win-x64 2.0.4.
/// Windows may provide an older onnxruntime.dll which cannot serve the C API used by this build.</summary>
internal static class SherpaRuntime
{
    private const string Ort = "onnxruntime.dll", Api = "sherpa-onnx-c-api.dll";
    private const string OrtHash = "7F66F939A881BAF4F46A2216496798EDF4A1429878B646D12674AA62F27D8A25";
    private const string ApiHash = "ED3560D8ABD22766F97C873C00E51701FA92BE2A2B9A20646E21A8CDE681FB6A";
    private static readonly object Sync = new();
    private static bool loaded;

    internal static string Locate(string root)
    {
        var directory = File.Exists(Path.Combine(root, Api)) || File.Exists(Path.Combine(root, Ort))
            ? root : Path.Combine(root, "runtimes", "win-x64", "native");
        if (!File.Exists(Path.Combine(directory, Ort)) || !File.Exists(Path.Combine(directory, Api)))
            throw new DllNotFoundException();
        return Path.TrimEndingDirectorySeparator(directory);
    }

    private static FileStream Verify(string path, string hash)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(stream)) != hash) throw new BadImageFormatException();
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    public static void EnsureLoaded()
    {
        lock (Sync)
        {
            if (loaded) return;
            string directory = Locate(AppContext.BaseDirectory);
            string ortPath = Path.Combine(directory, Ort), apiPath = Path.Combine(directory, Api);
            using var ortFile = Verify(ortPath, OrtHash);
            using var apiFile = Verify(apiPath, ApiHash);
            // Never bind the DLL to a different runtime already loaded by this process.
            using var self = Process.GetCurrentProcess();
            foreach (ProcessModule module in self.Modules)
            {
                if ((module.ModuleName.Equals(Ort, StringComparison.OrdinalIgnoreCase) ||
                     module.ModuleName.Equals(Api, StringComparison.OrdinalIgnoreCase)) &&
                    !string.Equals(Path.GetDirectoryName(module.FileName), directory, StringComparison.OrdinalIgnoreCase))
                    throw new BadImageFormatException();
            }

            var assembly = typeof(OnlineRecognizer).Assembly;
            const DllImportSearchPath search = DllImportSearchPath.UseDllDirectoryForDependencies |
                                               DllImportSearchPath.System32;
            nint ort = NativeLibrary.Load(ortPath, assembly, search);
            nint api = 0;
            try
            {
                api = NativeLibrary.Load(apiPath, assembly, search);
                NativeLibrary.SetDllImportResolver(assembly, (name, _, _) =>
                    name is "sherpa-onnx-c-api" or Api ? api : 0);
                // P/Invoke caches the resolved entry points for the lifetime of this assembly.
                // Keep both libraries mapped. Recognizers and streams are disposed separately.
                loaded = true;
            }
            catch
            {
                if (api != 0) NativeLibrary.Free(api);
                NativeLibrary.Free(ort);
                throw;
            }
        }
    }
}
