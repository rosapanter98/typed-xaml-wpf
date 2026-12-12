using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace XamlToCSharpGenerator.Build.Tasks;

internal static class NativeInputFile
{
    internal const string SnapshotNamespace = "urn:typed-xaml:native-input-snapshot";
    internal const string SnapshotHashAttribute = "NativeInputSHA256";
    internal const string MissingSnapshot = "missing";

    internal static FileStream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static Stream OpenRead(string path, string expectedHash)
    {
        if (expectedHash.Length == 0) return OpenRead(path);

        if (expectedHash == MissingSnapshot)
            throw new NativeInputChangedException(path,
                "This input was missing when Native preparation computed its signature. Restore the input and rebuild.");

        byte[] bytes;
        try
        {
            bytes = ReadAllBytes(path);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NativeInputChangedException(path,
                "This input disappeared before Native preparation could read it. Restore the input and rebuild.", error);
        }
#if NET8_0_OR_GREATER
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
#else
        using var algorithm = SHA256.Create();
        var hash = BitConverter.ToString(algorithm.ComputeHash(bytes)).Replace("-", string.Empty);
#endif
        if (!string.Equals(hash, expectedHash, StringComparison.Ordinal))
            throw new NativeInputChangedException(path);
        return new MemoryStream(bytes, writable: false);
    }

    internal static string ReadAllText(string path, string expectedHash = "")
    {
        using var stream = OpenRead(path, expectedHash);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}

internal sealed class NativeInputChangedException(string inputPath,
    string message = "This input changed before Native preparation could read it. Rebuild to use the updated input.",
    Exception? cause = null) : IOException(message, cause)
{
    internal string InputPath { get; } = inputPath;
}
