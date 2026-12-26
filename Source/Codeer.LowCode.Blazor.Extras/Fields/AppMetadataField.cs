using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Script;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// アプリの説明のファイルを作る (<see cref="AppDocument"/>)。サーバーに聞くのは業務の説明のファイルだけ。
    /// </summary>
    public class AppMetadataField(AppMetadataFieldDesign design) : FieldBase<AppMetadataFieldDesign>(design)
    {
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

        /// <summary>アプリの説明のファイルの内容 (Markdown)。</summary>
        /// <param name="baseUri">アプリのアドレス</param>
        internal async Task<string> CreateDocumentAsync(string baseUri) => await new AppDocument(Services, baseUri).CreateAsync(await ReadBusinessGuideAsync(), Design.ModuleNames);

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
}
