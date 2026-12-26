using System.Xml.Linq;

namespace TypeScriptCS.Tests;

public sealed class LinqPadSampleTests
{
    private static readonly string[] ExpectedSamples =
    [
        "bundled-standard-library.linq",
        "compiler-timings.linq",
        "emit-javascript-and-types.linq",
        "parse-and-diagnostics.linq",
        "quick-start.linq",
        "tsconfig-inspector.linq",
    ];

    [Fact]
    public void P0SamplesUseStandardLinqPadProgramHeaders()
    {
        string sampleDirectory = Path.Combine(FindRepositoryRoot(), "src", "TypeScriptCS.Core", "linqpad-samples");
        string[] actualSamples = Directory.GetFiles(sampleDirectory, "*.linq")
            .Select(path => Path.GetFileName(path)!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ExpectedSamples, actualSamples);

        foreach (string sampleName in actualSamples)
        {
            string text = File.ReadAllText(Path.Combine(sampleDirectory, sampleName));
            int queryEnd = text.IndexOf("</Query>", StringComparison.Ordinal);
            Assert.True(queryEnd >= 0, $"{sampleName} has no closing </Query> header.");

            XDocument header = XDocument.Parse(text[..(queryEnd + "</Query>".Length)]);
            XElement query = Assert.IsType<XElement>(header.Root);
            Assert.Equal("Query", query.Name.LocalName);
            Assert.Equal("Program", query.Attribute("Kind")?.Value);

            XElement reference = Assert.Single(query.Elements("NuGetReference"));
            Assert.Equal("Sdcb.TypeScriptCS.Core", reference.Value.Trim());
            Assert.Equal("true", reference.Attribute("Prerelease")?.Value);
            XElement[] namespaces = query.Elements("Namespace").ToArray();
            Assert.NotEmpty(namespaces);
            Assert.All(namespaces, element => Assert.False(string.IsNullOrWhiteSpace(element.Value)));
            Assert.True(text.AsSpan(queryEnd).IndexOf("Main(", StringComparison.Ordinal) >= 0, $"{sampleName} has no Main method.");
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TypeScriptCS.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root from the test output directory.");
    }
}
