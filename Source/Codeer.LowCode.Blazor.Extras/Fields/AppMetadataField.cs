using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Script;
using System.IO.Compression;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// アプリの説明のファイルを作る (<see cref="AppDocument"/>)。サーバーに聞くのは、業務の説明のファイルと、一緒に入れるフォルダの中身だけ。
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

        const string DocumentName = "app-guide.md";

        /// <summary>
        /// ダウンロードするファイル。アプリの説明 (Markdown) だけか、一緒に入れるフォルダがあれば、その中身と合わせた zip。
        /// フォルダを読めなければ null (足りないまま渡さない)。
        /// </summary>
        /// <param name="baseUri">アプリのアドレス</param>
        internal async Task<(string Name, MemoryStream Content)?> CreateFileAsync(string baseUri)
        {
            if (string.IsNullOrEmpty(Design.ResourceFolder)) return (DocumentName, new MemoryStream(Encoding.UTF8.GetBytes(await CreateDocumentAsync(baseUri, []))));

            if (await ReadFolderAsync() is not { } files) return null;
            files.Insert(0, (DocumentName, Encoding.UTF8.GetBytes(await CreateDocumentAsync(baseUri, files.Select(e => e.Name).ToList()))));
            var content = new MemoryStream();
            using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var file in files)
                {
                    using var entry = zip.CreateEntry(file.Name).Open();
                    entry.Write(file.Content);
                }
            }
            content.Position = 0;
            return ("app-guide.zip", content);
        }

        async Task<string> CreateDocumentAsync(string baseUri, IReadOnlyList<string> files)
            => await new AppDocument(Services, baseUri).CreateAsync(await ReadBusinessGuideAsync(), Design.ModuleNames, files);

        //一緒に入れるフォルダの中身 (名前はフォルダからの相対パス)。無い・読めないなら null
        async Task<List<(string Name, byte[] Content)>?> ReadFolderAsync()
        {
            var folder = Design.ResourceFolder.Replace('\\', '/').Trim('/');
            try
            {
                if (await Services.AppInfoService.GetResourcePathsAsync(folder) is not { Count: > 0 } paths) return null;
                var files = new List<(string Name, byte[] Content)>();
                foreach (var path in paths)
                {
                    var name = path[folder.Length..].TrimStart('/');
                    //同じ名前なら、作った説明の方を入れる
                    if (string.Equals(name, DocumentName, StringComparison.OrdinalIgnoreCase)) continue;
                    using var stream = await Services.AppInfoService.GetResourceAsync(path);
                    if (stream == null) return null;
                    files.Add((name, stream.ToArray()));
                }
                return files;
            }
            catch (HttpRequestException)
            {
                return null;
            }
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
}
