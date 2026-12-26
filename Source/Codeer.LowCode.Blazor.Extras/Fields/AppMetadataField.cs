using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Script;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Page = Codeer.LowCode.Blazor.Script.Internal.ScriptServices.NavigationService;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// アプリの説明を、ブラウザが持っている設計と現在のユーザーの権限から作る (呼ばれたときに作る。サーバーに聞くのは業務の説明のファイルだけ)。
    /// モジュールの説明はレコード API (GET /modules/{名前}) と同じ形で、JsonTransferField がそのまま受ける JSON の見本 (jsonTemplate) が付く。
    /// </summary>
    public class AppMetadataField(AppMetadataFieldDesign design) : FieldBase<AppMetadataFieldDesign>(design)
    {
        static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        static readonly JsonSerializerOptions _indented = new(_options) { WriteIndented = true };

        internal string ButtonCssClass => "btn " + Design.Variant.ToCssClass();

        //値を持たないフィールド
        [ScriptHide]
        public override bool IsModified => false;
        [ScriptHide]
        public override FieldDataBase? GetData() => null;
        [ScriptHide]
        public override FieldSubmitData GetSubmitData() => new();
        [ScriptHide]
        public override Task SetDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;
        [ScriptHide]
        public override Task InitializeDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;

        /// <summary>AI が最初に読む文章 (Markdown)。</summary>
        internal async Task<string> GetGuideAsync() => AppGuide.Create(await ReadBusinessGuideAsync(), await ListAsync());

        /// <summary>モジュールの一覧 (JSON の配列。項目は除く)。</summary>
        internal async Task<string> GetModulesAsync() => JsonSerializer.Serialize(await ListAsync(), _options);

        /// <summary>モジュールの説明と、データの JSON の見本 (JSON のオブジェクト)。名前を省くと、今開いているページのモジュール。</summary>
        internal async Task<AppMetadataResult> DescribeAsync(string? moduleName)
        {
            var name = string.IsNullOrWhiteSpace(moduleName) ? CurrentModuleName() : moduleName.Trim();
            if (name == null) return AppMetadataResult.Fail(Properties.Resources.AppMetadata_NoCurrentModule);
            return await DescribeAsync(CreateBuilder(), name) is { } described
                ? AppMetadataResult.Success(described.Json.ToJsonString(_options))
                : AppMetadataResult.Fail(string.Format(Properties.Resources.AppMetadata_ModuleNotFound, name));
        }

        /// <summary>人が AI のチャットに貼る文章 (Markdown)。最初に読む文章に、今開いているページのモジュールと、その行・埋め込みのモジュールの説明を付けたもの。</summary>
        internal async Task<string> GetTextAsync()
        {
            var text = new StringBuilder(await GetGuideAsync());
            var builder = CreateBuilder();
            if (CurrentModuleName() is { } current && await DescribeAsync(builder, current) is { } page)
            {
                Append(Properties.Resources.AppMetadata_ThisPage, page);
                foreach (var name in (page.Module.Fields ?? []).Select(e => e.List is { Fields: null } list ? list.Module : e.Module).OfType<string>().Distinct().Where(e => e != current))
                    if (await DescribeAsync(builder, name) is { } child) Append(Properties.Resources.AppMetadata_RowModule, child);
            }
            return text.ToString();

            void Append(string heading, (ModuleMetadata Module, JsonObject Json) described)
                => text.Append("\n## ").Append(string.Format(heading, described.Module.Title ?? described.Module.Name, described.Module.Name)).Append("\n\n```json\n").Append(described.Json.ToJsonString(_indented).ReplaceLineEndings("\n")).Append("\n```\n");
        }

        async Task<(ModuleMetadata Module, JsonObject Json)?> DescribeAsync(AppMetadataBuilder builder, string name)
        {
            if (await builder.DescribeAsync(name) is not { } module) return null;
            var json = JsonSerializer.SerializeToNode(module, _options)!.AsObject();
            if (await JsonTemplate.CreateAsync(Services.AppInfoService.GetDesignData(), builder, module) is { } template) json["jsonTemplate"] = template;
            return (module, json);
        }

        async Task<List<ModuleMetadata>> ListAsync()
        {
            var builder = CreateBuilder();
            var names = Design.ModuleNames.Count != 0 ? Design.ModuleNames.Distinct().ToList() : Services.AppInfoService.GetDesignData().Modules.GetModuleNames();
            var list = new List<ModuleMetadata>();
            for (var i = 0; i < names.Count; i++)
            {
                //設計は初めて使うときに読み解かれるので、大きいアプリでは最初の 1 回に時間が掛かる。途中で画面の描画に譲る
                if (i % 20 == 19) await Task.Delay(1);
                if (await builder.DescribeAsync(names[i], withFields: false) is { } module) list.Add(module);
            }
            return list;
        }

        AppMetadataBuilder CreateBuilder()
        {
            var design = Services.AppInfoService.GetDesignData();
            return new AppMetadataBuilder(design, design.PageFrames, new ClientMetadataAccess(Services), includesScreens: true);
        }

        //フィールドを置いたモジュールではなく、ページのモジュール (ヘッダーやサイドバーに置いたときも同じ)
        string? CurrentModuleName()
        {
            var page = new Page { Services = Services };
            return ModulePages.FindModuleName(Services.AppInfoService.GetDesignData().PageFrames, page.PageFrameUrlSegment, page.ModuleUrlSegment);
        }

        async Task<string?> ReadBusinessGuideAsync()
        {
            if (string.IsNullOrEmpty(Design.GuideResource)) return null;
            try
            {
                using var stream = await Services.AppInfoService.GetResourceAsync(Design.GuideResource);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var text = await reader.ReadToEndAsync();
                    //無いファイルに、空の内容を返すサーバーがある
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
            catch (HttpRequestException) { }
            return string.Format(Properties.Resources.AppMetadata_GuideResourceUnreadable, Design.GuideResource);
        }
    }

    /// <summary>ページの中の JavaScript に返すもの。Text = 内容 / Error = 断った理由 (どちらか)。</summary>
    internal sealed record AppMetadataResult(string? Text, string? Error)
    {
        public static AppMetadataResult Success(string text) => new(text, null);
        public static AppMetadataResult Fail(string error) => new(null, error);
    }
}
