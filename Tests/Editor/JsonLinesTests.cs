using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace UnityCLIExtensions.Tests
{
    /// <summary>The package's JSON-lines logs are trimmed to their newest whole lines once they pass the cap.</summary>
    public class JsonLinesTests
    {
        private string _file;

        [SetUp]
        public void SetUp() => _file = Path.Combine(Path.GetTempPath(), $"cliext-jsonlines-{Guid.NewGuid():N}.jsonl");

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_file)) File.Delete(_file);
            if (File.Exists(_file + ".trim")) File.Delete(_file + ".trim");
        }

        private static string Line(int i) => $"{{\"time\":\"2026-11-29T00:00:00Z\",\"n\":{i},\"pad\":\"{new string('x', 80)}\"}}";

        [Test]
        public void ALargeLog_KeepsItsNewestWholeLines()
        {
            File.WriteAllText(_file, string.Join("\n", Enumerable.Range(0, 1000).Select(Line)) + "\n");
            long before = new FileInfo(_file).Length;

            Assert.IsTrue(JsonLines.TrimIfLarge(_file, maxBytes: 50_000, keepBytes: 20_000));

            string[] lines = File.ReadAllLines(_file);
            Assert.LessOrEqual(new FileInfo(_file).Length, 20_000);
            Assert.Less(new FileInfo(_file).Length, before);
            Assert.IsTrue(lines.All(l => l.StartsWith("{") && l.EndsWith("}")), "Every kept line is whole.");
            Assert.AreEqual(Line(999), lines.Last(), "The newest line is kept.");
            int first = int.Parse(lines[0].Split(new[] { "\"n\":" }, StringSplitOptions.None)[1].Split(',')[0]);
            Assert.AreEqual(999 - lines.Length + 1, first, "The kept lines are the newest, in order, with none missing.");
            Assert.IsFalse(File.Exists(_file + ".trim"));
        }

        [Test]
        public void ASmallOrMissingLog_IsLeftAlone()
        {
            Assert.IsFalse(JsonLines.TrimIfLarge(_file), "No file.");
            File.WriteAllText(_file, Line(1) + "\n");
            string text = File.ReadAllText(_file);
            Assert.IsFalse(JsonLines.TrimIfLarge(_file));
            Assert.AreEqual(text, File.ReadAllText(_file));
        }
    }
}
