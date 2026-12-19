using System;
using System.IO;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.ViewModels;

namespace PlatypusTools.Core.Tests
{
    [TestClass]
    public class MetadataExportTests
    {
        [TestMethod]
        public void Export_PreservesDisplayedValuesAndDuplicateNames()
        {
            var destination = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
            try
            {
                var tags = new[]
                {
                    new MetadataTag { Key = "Title", Value = "Café \"title\"\nline" },
                    new MetadataTag { Key = "Title", Value = "Second value" },
                    new MetadataTag { Key = "Empty", Value = "" }
                };
                MetadataEditorViewModel.WriteMetadataExport(destination, @"C:\Media\example.jpg", tags);

                var json = File.ReadAllText(destination);
                Assert.IsTrue(json.Contains("\n"));
                Assert.IsTrue(json.Contains("Café"));
                using var document = JsonDocument.Parse(json);
                Assert.AreEqual(@"C:\Media\example.jpg", document.RootElement.GetProperty("SourceFile").GetString());
                var metadata = document.RootElement.GetProperty("Metadata");
                Assert.AreEqual(3, metadata.GetArrayLength());
                Assert.AreEqual("Café \"title\"\nline", metadata[0].GetProperty("Value").GetString());
                Assert.AreEqual("Title", metadata[1].GetProperty("Key").GetString());
                Assert.AreEqual("Second value", metadata[1].GetProperty("Value").GetString());
                Assert.AreEqual("", metadata[2].GetProperty("Value").GetString());
            }
            finally
            {
                File.Delete(destination);
            }
        }

        [TestMethod]
        public void Export_ToSourceFile_DoesNotOverwriteIt()
        {
            var source = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
            try
            {
                File.WriteAllText(source, "original");
                Assert.ThrowsException<InvalidOperationException>(() =>
                    MetadataEditorViewModel.WriteMetadataExport(source, source, Array.Empty<MetadataTag>()));
                Assert.AreEqual("original", File.ReadAllText(source));
            }
            finally
            {
                File.Delete(source);
            }
        }
    }
}
