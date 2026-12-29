using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designer.Setup;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Test.Setup
{
    /// <summary>既定値を書かない設定 (OmitDefaultValues) のプロジェクトでは、セットアップもデザイナの保存と同じく既定値を書かない。</summary>
    public class SetupOmitDefaultValuesTest : SetupTestBase
    {
        void RunSetup(string setup)
        {
            _ = setup switch
            {
                "ApprovalFlow" => ApprovalFlowSetupService.Run(Load(), ProjectDir, new ApprovalSetupOptions { DataSourceName = "Main" }, DataSourceType.SQLite),
                "Mail" => MailSetupService.Run(Load(), ProjectDir, new MailSetupOptions { DataSourceName = "Main" }, DataSourceType.SQLite),
                "EditHistory" => EditHistorySetupService.Run(Load(), ProjectDir, new EditHistorySetupOptions { DataSourceName = "Main" }, DataSourceType.SQLite),
                "AuditLog" => AuditLogSetupService.Run(Load(), ProjectDir, new AuditLogSetupOptions { DataSourceName = "Main" }, DataSourceType.SQLite),
                "Tag" => TagSetupService.Run(Load(), ProjectDir, new TagSetupOptions { TargetModuleName = "Request" }, DataSourceType.SQLite),
                _ => ApiAccessSetupService.Run(Load(), ProjectDir, new ApiAccessSetupOptions(), DataSourceType.SQLite),
            };
        }

        void CreateFixture(string setup, bool omitDefaultValues)
        {
            //ApiAccess はユーザーのモジュールそのものに足すので、まだ足していないモジュールで始める
            var userModule = setup == "ApiAccess" ? "Member" : "AppUser";
            CreateFixture(userModule);
            WriteFile("app.clprj", JsonConverterEx.SerializeObject(new AppSettingsDesign { CurrentUserModuleDesignName = userModule, OmitDefaultValues = omitDefaultValues }));
        }

        string[] Files() => Directory.GetFiles(ProjectDir, "*.json", SearchOption.AllDirectories).Select(e => Path.GetRelativePath(ProjectDir, e)).Order().ToArray();
        string Read(string file) => File.ReadAllText(Path.Combine(ProjectDir, file));

        //レイアウトの名前は作るたびに変わる
        static string IgnoreGuids(string json) => Regex.Replace(json, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "guid");

        static object Parse(string file, string json)
            => file.EndsWith(".mod.json") ? JsonConverterEx.DeserializeObject<ModuleDesign>(json)!
                : file.EndsWith(".frm.json") ? JsonConverterEx.DeserializeObject<PageFrameDesign>(json)!
                : JsonConverterEx.DeserializeObject<EnumDesign>(json)!;

        [TestCase("ApprovalFlow")]
        [TestCase("Mail")]
        [TestCase("EditHistory")]
        [TestCase("AuditLog")]
        [TestCase("Tag")]
        [TestCase("ApiAccess")]
        public void 設定に合わせて既定値を書かず_読み込めば全部書いたものと同じ内容になる(string setup)
        {
            CreateFixture(setup, omitDefaultValues: false);
            var before = Files().ToDictionary(e => e, Read);
            RunSetup(setup);
            var full = Files().ToDictionary(e => e, Read);
            var written = full.Where(e => before.GetValueOrDefault(e.Key) != e.Value).Select(e => e.Key).ToList();
            Assert.That(written, Is.Not.Empty);
            foreach (var file in written) Assert.That(full[file], Is.EqualTo(JsonConverterEx.SerializeObject(Parse(file, full[file]))), file);

            TearDownProjectDir();
            SetUpProjectDir();
            CreateFixture(setup, omitDefaultValues: true);
            RunSetup(setup);
            Assert.That(Files(), Is.EqualTo(full.Keys));
            foreach (var file in written)
            {
                var design = Parse(file, Read(file));
                Assert.That(Read(file), Is.EqualTo(JsonConverterEx.SerializeObjectOmitDefaults(design)), file);
                Assert.That(IgnoreGuids(JsonConverterEx.SerializeObject(design)), Is.EqualTo(IgnoreGuids(full[file])), file);
                Assert.That(File.ReadAllBytes(Path.Combine(ProjectDir, file))[0], Is.EqualTo((byte)'{'), "BOM を付けない: " + file);
            }
        }
    }
}
