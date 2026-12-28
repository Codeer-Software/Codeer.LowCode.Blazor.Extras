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
    /// アプリのメタデータのファイルを作る (<see cref="AppDocument"/>)。サーバーに聞くのは、業務の説明のファイルと、一緒に入れるフォルダの中身だけ。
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

        /// <summary>ダウンロードするファイル (zip)。アプリのメタデータと、一緒に入れるフォルダの中身。フォルダを読めなければ null (足りないまま渡さない)。</summary>
        /// <param name="baseUri">アプリのアドレス</param>
        internal async Task<(string Name, MemoryStream Content)?> CreateFileAsync(string baseUri)
        {
            List<(string Name, byte[] Content)> added = [];
            if (!string.IsNullOrEmpty(Design.ResourceFolder))
            {
                if (await ReadFolderAsync() is not { } files) return null;
                added = files;
            }
            var documents = await new AppDocument(Services, baseUri).CreateFilesAsync(await ReadBusinessGuideAsync(), Design.ModuleNames, added.Select(e => e.Name).ToList());
            var content = new MemoryStream();
            using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
            {
                //同じ名前なら、作った方を入れる
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in documents.Select(e => (e.Name, Content: Encoding.UTF8.GetBytes(e.Text))).Concat(added))
                {
                    if (!names.Add(file.Name)) continue;
                    using var entry = zip.CreateEntry(file.Name).Open();
                    entry.Write(file.Content);
                }
            }
            content.Position = 0;
            return ("app-metadata.zip", content);
        }

        //一緒に入れるフォルダの中身 (名前は、フォルダの名前から始まる相対パス)。無い・読めないなら null
        async Task<List<(string Name, byte[] Content)>?> ReadFolderAsync()
        {
            var folder = Design.ResourceFolder.Replace('\\', '/').Trim('/');
            var root = folder[(folder.LastIndexOf('/') + 1)..];
            try
            {
                if (await Services.AppInfoService.GetResourcePathsAsync(folder) is not { Count: > 0 } paths) return null;
                var files = new List<(string Name, byte[] Content)>();
                foreach (var path in paths)
                {
                    var name = root + "/" + path[folder.Length..].TrimStart('/');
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
