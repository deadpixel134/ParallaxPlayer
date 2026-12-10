using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ParallaxPlayer;

internal sealed class LibraryProfileFile<T>(string path, Func<T> empty) where T : class
{
    readonly string file = Path.GetFullPath(path);
    readonly string mutexName = @"Local\ParallaxMedia-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    public T Read()
    {
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(input) ?? empty();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return empty(); }
        catch (JsonException e) { throw new IOException("The media library settings file cannot be read.", e); }
    }

    public T Update(Func<T, T> change)
    {
#if ANDROID
        lock(string.Intern(mutexName)) return Write();
        T Write()
#else
        using var mutex = new Mutex(false, mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("The media library settings are busy.");
        }
        catch (AbandonedMutexException) { }
        try
#endif
        {
            var next = change(Read());
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, next);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, file, overwrite: true);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return next;
        }
#if !ANDROID
        finally { mutex.ReleaseMutex(); }
#endif
    }
}
