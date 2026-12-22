using System.Security.Cryptography;
using System.Text.Json;
using MDPlayer.Driver.MUCOM;
using MDPlayer.MucoNative;

// Optional reference-tree test. The MSX files come from MUC2MUB /P,
// with their original relative paths and the .MUB extension.
internal static class MubParity
{
    internal static int Run(string samples, string references)
    {
        int count = 0, failed = 0;
        string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        foreach (string file in Directory.EnumerateFiles(samples, "*", SearchOption.AllDirectories)
                     .Where(f => Path.GetExtension(f).Equals(".muc", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            string name = Path.GetRelativePath(samples, file);
            count++;
            try
            {
                byte[] source = File.ReadAllBytes(file);
                byte[] expected = File.ReadAllBytes(Path.Combine(references, Path.ChangeExtension(name, ".MUB")));
                string dir = Path.GetDirectoryName(file);
                var banks = Directory.EnumerateFiles(dir).ToLookup(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
                Stream Asset(string path)
                {
                    string item = banks[Path.GetFileName(path.Replace('\\', '/'))].FirstOrDefault();
                    return item == null ? null : File.OpenRead(item);
                }
                byte[] core = MucomDotNET.CompileMuc(source, file, out string error);
                if (core == null) throw new InvalidOperationException(error);
                byte[] native = NativeMucCompiler.Compile(source, Asset, file);
                bool coreMatch = expected.AsSpan().SequenceEqual(core);
                bool nativeMatch = expected.AsSpan().SequenceEqual(native);
                if (!coreMatch || !nativeMatch) failed++;
                Console.WriteLine(JsonSerializer.Serialize(new {
                    name, coreMatch, nativeMatch, size = core.Length, referenceSize = expected.Length,
                    sha256 = Hash(core), nativeSha256 = Hash(native), expectedSha256 = Hash(expected)
                }));
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine(JsonSerializer.Serialize(new { name, error = e.Message }));
            }
        }
        Console.Error.WriteLine($"MSX MUB parity: {count} sources, {failed} failures");
        return count > 0 && failed == 0 ? 0 : 1;
    }
}
