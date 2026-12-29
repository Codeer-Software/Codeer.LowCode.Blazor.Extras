using Codeer.LowCode.Blazor.Extras.Designer;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Test.Setup
{
    //SpecDocs/RestApiAndMcp.md。docs は利用者のプロジェクトに書き出されないので、つなぐ例は両方に載せる。片方だけ直さないように突き合わせる
    public class RestApiAndMcpSpecDocTest
    {
        static string Spec => ExtrasSpecDocs.Load("RestApiAndMcp")!.ReplaceLineEndings("\n");

        static string ReadDoc(string name)
            => File.ReadAllText(Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "..", "docs", name))).ReplaceLineEndings("\n");

        static string FirstSample(string doc) => Regex.Match(doc, "## はじめてつなぐ.*?(```csharp\n.*?\n```)", RegexOptions.Singleline).Groups[1].Value;

        [TestCase("RestApi.md")]
        [TestCase("McpServer.md")]
        public void つなぐ例がdocsと同じ(string name)
        {
            var sample = FirstSample(ReadDoc(name));
            Assert.That(sample, Is.Not.Empty);
            Assert.That(Spec, Does.Contain(sample));
        }

        [Test]
        public void 口がdocsにある()
        {
            var docs = ReadDoc("RestApi.md");
            var paths = Regex.Matches(Spec, "`((?:GET|POST|PATCH|PUT|DELETE) [a-z][^`]*)`").Select(e => e.Groups[1].Value).ToList();
            Assert.That(paths, Has.Count.GreaterThan(10));
            foreach (var path in paths) Assert.That(docs, Does.Contain($"`{path}`"));
        }

        [Test]
        public void CLIの記述がフィールドの仕様と同じ()
        {
            static string[] Options(string doc) => Regex.Matches(Regex.Match(doc, "api-access-setup \"<projectDir>\".*").Value, "--[a-z][a-z-]*").Select(e => e.Value).ToArray();
            var field = File.ReadAllText(Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..",
                "Codeer.LowCode.Blazor.Extras.Designer", "FieldDocs", "ApiAccessFieldDesign.md")));
            Assert.That(Options(Spec), Is.Not.Empty.And.EqualTo(Options(field)));
        }
    }
}
