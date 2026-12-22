#nullable enable

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TypedXaml.Wpf.Build.Tasks;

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
        return ReadText(stream);
    }

    internal static string ReadText(Stream stream)
    {
        var start = new byte[200];
        int count = 0, read;
        while (count < start.Length && (read = stream.Read(start, count, start.Length - count)) != 0) count += read;
        stream.Position = 0;
        using var reader = new StreamReader(stream, DeclaredEncoding(start, count) ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // As in WPF, a file without a byte order mark can name a legacy encoding in its XML declaration.
    internal static Encoding? DeclaredEncoding(byte[] bytes, int count)
    {
        var match = Regex.Match(Encoding.ASCII.GetString(bytes, 0, Math.Min(count, 200)),
            "^<\\?xml\\s[^>]*?encoding\\s*=\\s*[\"']([A-Za-z0-9._-]+)[\"']", RegexOptions.CultureInvariant);
        if (!match.Success || match.Groups[1].Value.StartsWith("utf", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
#if NET8_0_OR_GREATER
            if (CodePagesEncodingProvider.Instance.GetEncoding(match.Groups[1].Value, EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback) is { } legacy) return legacy;
#endif
            return Encoding.GetEncoding(match.Groups[1].Value, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (ArgumentException) { return null; }
    }

    internal static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
#if NET8_0_OR_GREATER
        // Each snapshotted source is short-lived. Read it into the final array
        // without a second buffer. A concurrent resize still goes through the
        // caller's full-content hash check, including any extra bytes.
        var length = stream.Length;
        if (length is > 0 and <= int.MaxValue)
        {
            var buffer = new byte[(int)length];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read == buffer.Length && stream.ReadByte() == -1) return buffer;
            stream.Position = 0;
        }
#endif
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
