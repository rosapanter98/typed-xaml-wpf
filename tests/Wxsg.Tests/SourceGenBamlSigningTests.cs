using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Wxsg.Tests;

public sealed class SourceGenBamlSigningTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task BamlRewritePreservesSigningMode(bool delaySign, bool publicSign)
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("typed-xaml-baml-signing-");
        try
        {
            using var key = CreateKey();
            var assemblyPath = EmitFixture(directory.FullName, key, delaySign, publicSign);
            var original = AssemblyName.GetAssemblyName(assemblyPath);
            var output = await InjectBaml(assemblyPath, Path.Combine(directory.FullName, "fixture.snk"), delaySign, publicSign);

            Assert.True(output.ExitCode == 0, output.Text);
            Assert.Contains("assembly rewritten successfully", output.Text);
            Assert.False(File.Exists(assemblyPath + ".g.resources.pre"));

            var rewritten = AssemblyName.GetAssemblyName(assemblyPath);
            Assert.Equal(original.FullName, rewritten.FullName);
            Assert.Equal(original.GetPublicKey(), rewritten.GetPublicKey());
            var assemblyBytes = File.ReadAllBytes(assemblyPath);
            using var image = new PEReader(new MemoryStream(assemblyBytes));
            var header = image.PEHeaders.CorHeader!;
            Assert.Equal(!delaySign, header.Flags.HasFlag(CorFlags.StrongNameSigned));
            var signatureDirectory = header.StrongNameSignatureDirectory;
            Assert.Equal(key.KeySize / 8, signatureDirectory.Size);
            var signature = image.GetSectionData(signatureDirectory.RelativeVirtualAddress).GetContent(0, signatureDirectory.Size);
            if (delaySign || publicSign)
                Assert.All(signature, value => Assert.Equal(0, value));
            else
                VerifySignature(image.PEHeaders, assemblyBytes, signature.ToArray(), key);

            var assembly = Assembly.Load(assemblyBytes);
            using var resources = new ResourceReader(assembly.GetManifestResourceStream("signingprobe.g.resources")!);
            resources.GetResourceData("late.baml", out var typeName, out var data);
            Assert.Equal("ResourceTypeCode.Stream", typeName);
            Assert.Equal(new byte[] { 3, 0, 0, 0, 11, 22, 33 }, data);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("mismatch")]
    [InlineData("public-only")]
    [InlineData("missing")]
    public async Task SigningFailureKeepsOriginalAssemblyAndSymbols(string problem)
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("typed-xaml-baml-signing-");
        try
        {
            using var key = CreateKey();
            var assemblyPath = EmitFixture(directory.FullName, key, delaySign: false, publicSign: false);
            var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            var originalAssembly = File.ReadAllBytes(assemblyPath);
            var originalPdb = File.ReadAllBytes(pdbPath);
            var wrongKey = Path.Combine(directory.FullName, "other.snk");
            if (problem == "mismatch")
            {
                using var otherKey = CreateKey();
                File.WriteAllBytes(wrongKey, otherKey.ExportCspBlob(true));
            }
            else if (problem == "public-only")
                File.WriteAllBytes(wrongKey, key.ExportCspBlob(false));

            var output = await InjectBaml(assemblyPath, wrongKey, delaySign: false, publicSign: false);

            Assert.NotEqual(0, output.ExitCode);
            Assert.Contains("TX0312", output.Text);
            Assert.Equal(originalAssembly, File.ReadAllBytes(assemblyPath));
            Assert.Equal(originalPdb, File.ReadAllBytes(pdbPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MissingGeneratedBamlFailsWithoutPublishingAPartialAssembly()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("typed xaml missing baml ");
        try
        {
            using var key = CreateKey();
            var assemblyPath = EmitFixture(directory.FullName, key, delaySign: false, publicSign: false);
            var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            var assembly = File.ReadAllBytes(assemblyPath);
            var symbols = File.ReadAllBytes(pdbPath);
            var missing = Path.Combine(directory.FullName, "Missing view.baml");
            var result = await InjectBaml(assemblyPath, Path.Combine(directory.FullName, "fixture.snk"), false, false, missing);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("TX0305", result.Text);
            Assert.Contains(missing, result.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(assembly, File.ReadAllBytes(assemblyPath));
            Assert.Equal(symbols, File.ReadAllBytes(pdbPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static RSACryptoServiceProvider CreateKey() =>
        new(1024, new CspParameters { Flags = CspProviderFlags.CreateEphemeralKey });

    private static string EmitFixture(string directory, RSACryptoServiceProvider key, bool delaySign, bool publicSign)
    {
        var keyFile = Path.Combine(directory, "fixture.snk");
        var keyBytes = key.ExportCspBlob(!delaySign && !publicSign);
        File.WriteAllBytes(keyFile, keyBytes);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithCryptoKeyFile(keyFile).WithDelaySign(delaySign).WithPublicSign(publicSign)
            .WithStrongNameProvider(new DesktopStrongNameProvider());
        var compilation = CSharpCompilation.Create("SigningProbe",
            [CSharpSyntaxTree.ParseText("public sealed class SigningProbe {}", encoding: Encoding.UTF8)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], options);
        var assemblyPath = Path.Combine(directory, "SigningProbe.dll");
        using var assembly = File.Create(assemblyPath);
        using var pdb = File.Create(Path.ChangeExtension(assemblyPath, ".pdb"));
        var result = compilation.Emit(assembly, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return assemblyPath;
    }

    private static async Task<(int ExitCode, string Text)> InjectBaml(string assemblyPath, string keyPath, bool delaySign, bool publicSign, params string[] additionalBaml)
    {
        var directory = Path.GetDirectoryName(assemblyPath)!;
        var bamlPath = Path.Combine(directory, "late.baml");
        File.WriteAllBytes(bamlPath, [11, 22, 33]);
        var projectPath = Path.Combine(directory, "Inject.proj");
        var taskName = "XamlToCSharpGenerator.Build.Tasks.WxsgInjectBamlTask";
        var taskAssembly = Path.Combine(AppContext.BaseDirectory, "XamlToCSharpGenerator.Build.Tasks.dll");
        new XElement("Project",
            new XElement("UsingTask", new XAttribute("TaskName", taskName), new XAttribute("AssemblyFile", taskAssembly)),
            new XElement("Target", new XAttribute("Name", "Inject"),
                new XElement(taskName, new XAttribute("AssemblyPath", assemblyPath), new XAttribute("AssemblyName", "SigningProbe"),
                    new XAttribute("ProjectDirectory", directory), new XAttribute("BamlFiles", string.Join(";", new[] { bamlPath }.Concat(additionalBaml))),
                    new XAttribute("StrongNameKeyFile", keyPath), new XAttribute("DelaySign", delaySign),
                    new XAttribute("PublicSign", publicSign)))).Save(projectPath);

        return await BuildTaskTestHost.Run(projectPath, "Inject");
    }

    private static void VerifySignature(PEHeaders headers, byte[] image, byte[] signature, RSA key)
    {
        var signatureDirectory = headers.CorHeader!.StrongNameSignatureDirectory;
        Assert.True(headers.TryGetDirectoryOffset(signatureDirectory, out int signatureOffset));
        Assert.Equal(0, headers.PEHeader!.CertificateTableDirectory.Size);

        // The strong-name hash includes the PE and section headers without file padding,
        // then the raw sections without the signature. The checksum is treated as zero.
        const int checksumOffset = 64;
        const int coffHeaderSize = 20;
        const int sectionHeaderSize = 40;
        Array.Clear(image, headers.PEHeaderStartOffset + checksumOffset, sizeof(uint));
        int endOfHeaders = headers.CoffHeaderStartOffset + coffHeaderSize +
            headers.CoffHeader.SizeOfOptionalHeader + headers.SectionHeaders.Length * sectionHeaderSize;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(image, 0, endOfHeaders);
        foreach (var section in headers.SectionHeaders)
        {
            int start = section.PointerToRawData;
            int end = start + section.SizeOfRawData;
            if (signatureOffset >= start && signatureOffset < end)
            {
                hash.AppendData(image, start, signatureOffset - start);
                int following = signatureOffset + signature.Length;
                hash.AppendData(image, following, end - following);
            }
            else
                hash.AppendData(image, start, end - start);
        }

        Array.Reverse(signature);
        Assert.True(key.VerifyHash(hash.GetHashAndReset(), signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
    }
}
