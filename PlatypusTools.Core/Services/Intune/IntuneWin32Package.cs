using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace PlatypusTools.Core.Services.Intune;

internal sealed class IntuneWin32Package : IDisposable
{
    private const long MaximumMetadataBytes = 1024 * 1024;
    private const long MaximumEncryptedBytes = 4L * 1024 * 1024 * 50_000;
    private readonly FileStream _stream;
    private readonly ZipArchive _archive;
    private readonly ZipArchiveEntry _payload;

    private IntuneWin32Package(FileStream stream, ZipArchive archive, ZipArchiveEntry payload,
        string hash, string fileName, string setupFile, long originalSize, JsonObject encryption)
    {
        _stream = stream;
        _archive = archive;
        _payload = payload;
        Sha256 = hash;
        FileName = fileName;
        SetupFile = setupFile;
        OriginalSize = originalSize;
        Encryption = encryption;
    }

    public string Sha256 { get; }
    public string FileName { get; }
    public string SetupFile { get; }
    public long OriginalSize { get; }
    public long EncryptedSize => _payload.Length;
    public JsonObject Encryption { get; }
    public Stream OpenPayload() => _payload.Open();

    public static async Task<IntuneWin32Package> OpenAsync(string path, CancellationToken ct)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        ZipArchive? archive = null;
        try
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            stream.Position = 0;
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var metadata = archive.Entries.Where(entry =>
                ("/" + entry.FullName.Replace('\\', '/')).EndsWith("/Metadata/Detection.xml", StringComparison.OrdinalIgnoreCase)).ToList();
            if (metadata.Count != 1 || metadata[0].Length is <= 0 or > MaximumMetadataBytes)
                throw new InvalidDataException("The package must contain exactly one bounded Detection.xml.");

            using var xmlStream = metadata[0].Open();
            using var reader = XmlReader.Create(xmlStream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumMetadataBytes
            });
            var document = XDocument.Load(reader);
            var app = Single(document, "ApplicationInfo");
            var fileName = Value(app, "FileName");
            if (fileName.IndexOfAny(['/', '\\', ':']) >= 0 || fileName is "." or "..")
                throw new InvalidDataException("The package payload name is invalid.");
            var setup = Value(app, "SetupFile");
            if (Path.IsPathRooted(setup) || setup.Contains(':')
                || setup.Split(['/', '\\']).Any(part => part is "" or "." or ".."))
                throw new InvalidDataException("The setup-file path in the package is invalid.");
            if (!long.TryParse(Value(app, "UnencryptedContentSize"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var originalSize) || originalSize <= 0)
                throw new InvalidDataException("The package content size is invalid.");

            var payloads = archive.Entries.Where(entry =>
                ("/" + entry.FullName.Replace('\\', '/')).EndsWith("/Contents/" + fileName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (payloads.Count != 1 || payloads[0].Length is <= 0 or > MaximumEncryptedBytes)
                throw new InvalidDataException("The package must contain one encrypted payload within the supported size limit.");

            var sourceEncryption = Single(document, "EncryptionInfo");
            var digestAlgorithm = Value(sourceEncryption, "FileDigestAlgorithm");
            if (!digestAlgorithm.Equals("SHA256", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Only SHA256 package digests are supported.");
            var profile = Value(sourceEncryption, "ProfileIdentifier");
            if (!profile.Equals("ProfileVersion1", StringComparison.Ordinal))
                throw new InvalidDataException("Only ProfileVersion1 package encryption is supported.");
            var encryption = new JsonObject
            {
                ["encryptionKey"] = Base64(sourceEncryption, "EncryptionKey", 32),
                ["macKey"] = Base64(sourceEncryption, "MacKey", 32),
                ["initializationVector"] = Base64(sourceEncryption, "InitializationVector", 16),
                ["mac"] = Base64(sourceEncryption, "Mac", 32),
                ["profileIdentifier"] = profile,
                ["fileDigest"] = Base64(sourceEncryption, "FileDigest", 32),
                ["fileDigestAlgorithm"] = digestAlgorithm
            };
            return new IntuneWin32Package(stream, archive, payloads[0], hash, fileName, setup, originalSize, encryption);
        }
        catch
        {
            archive?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    private static XElement Single(XDocument document, string name)
    {
        var elements = document.Descendants().Where(element => element.Name.LocalName == name).ToList();
        return elements.Count == 1 ? elements[0]
            : throw new InvalidDataException($"The package must contain exactly one {name} element.");
    }

    private static string Value(XElement parent, string name)
    {
        var elements = parent.Elements().Where(element => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (elements.Count != 1 || string.IsNullOrWhiteSpace(elements[0].Value))
            throw new InvalidDataException($"Package metadata is missing {name}.");
        return elements[0].Value.Trim();
    }

    private static string Base64(XElement parent, string name, int expectedLength)
    {
        try
        {
            var bytes = Convert.FromBase64String(Value(parent, name));
            if (bytes.Length != expectedLength)
                throw new InvalidDataException($"Package metadata has an invalid {name} length.");
            return Convert.ToBase64String(bytes);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"Package metadata has invalid {name} encoding.", ex);
        }
    }

    public void Dispose()
    {
        _archive.Dispose();
        _stream.Dispose();
    }
}
