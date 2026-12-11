using System;
using System.IO;
using System.Security.Cryptography;

namespace XamlToCSharpGenerator.WPF.Framework;

// Used by the MSBuild metadata reader and by the compiler against its independently resolved field.
internal static class WpfResourceConstantFingerprint
{
    internal const int MaxEntries = 2048;

    internal static string? Compute(HashAlgorithm hash, string identity, string owner, string field, string value)
    {
        if (identity.Length > 1024 || owner.Length > 2048 || field.Length > 1024 || value.Length > 4096)
            return null;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        Write(identity);
        Write(owner);
        Write(field);
        Write(value);
        return Convert.ToBase64String(hash.ComputeHash(bytes.GetBuffer(), 0, (int)bytes.Length));

        void Write(string text)
        {
            writer.Write(text.Length);
            foreach (var unit in text) writer.Write((ushort)unit);
        }
    }
}
