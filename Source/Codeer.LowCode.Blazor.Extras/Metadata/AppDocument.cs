using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// アプリのメタデータの文書 (Markdown)。ブラウザが持っている設計と現在のユーザーの権限から作る (サーバーに聞かない)。
    /// アプリの全部 (AppMetadataField。大きくなるのでモジュールごとのファイルに分ける) と、1 つの画面の分 (JsonTransferField のスキーマ) があり、モジュールの説明の形は同じ。
    /// </summary>
    internal sealed class AppDocument(Codeer.LowCode.Blazor.RequestInterfaces.Services services, string baseUri)
    {
        static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        DesignData Design => services.AppInfoService.GetDesignData();

        /// <summary>アプリの全部。先頭が入口のファイル。</summary>
        /// <param name="business">業務の説明 (設計者が書いた Markdown)</param>
        /// <param name="moduleNames">載せるモジュール。空なら、使えるものの全部。一覧の行・埋め込みのモジュールは、書いていなくても載せる</param>
        /// <param name="files">一緒に渡すファイルの名前</param>
        public async Task<List<(string Name, string Text)>> CreateFilesAsync(string? business, IReadOnlyList<string> moduleNames, IReadOnlyList<string> files)
        {
            var builder = CreateBuilder();
            var screens = new ScreenDocument(Design, builder);
            var names = (moduleNames.Count != 0 ? moduleNames : Design.Modules.GetModuleNames()).Distinct().ToList();
            var modules = await DescribeAsync(builder, screens, names);

            var list = new List<(string Name, string Text)> { (GuideName, CreateGuide()) };
            for (var i = 0; i < modules.Count; i++)
            {
                if (i % 20 == 19) await Task.Delay(1); //画面の描画に譲る
                var part = new StringBuilder();
                await AppendModuleAsync(part, builder, screens, modules[i], "#");
                list.Add(($"{ModuleFolder}/{modules[i].Name}.md", part.ToString()));
            }

            var text = new StringBuilder();
            text.Append("# ").Append(Properties.Resources.AppMetadata_Title).Append("\n\n");
            AppendSource(text);
            if (!string.IsNullOrWhiteSpace(business)) text.Append(business.ReplaceLineEndings("\n").Trim()).Append("\n\n---\n\n");
            Append(text, string.Format(Properties.Resources.AppMetadata_Contents, GuideName, ModuleFolder));
            //同じ名前なら、作った方が入る
            files = files.Except(list.Select(e => e.Name).Append(EntryName), StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count != 0) Append(text, string.Format(Properties.Resources.AppMetadata_Files, string.Join("\n", files.Select(e => $"- `{e}`"))));
            screens.AppendPages(text, modules);
            AppendList(text, modules);
            list.Insert(0, (EntryName, text.ToString()));
            return list;
        }

        const string EntryName = "app-metadata.md";
        const string GuideName = "operation-guide.md";
        const string ModuleFolder = "modules";

        static string CreateGuide()
        {
            var text = new StringBuilder();
            text.Append("# ").Append(Properties.Resources.AppMetadata_GuideTitle).Append("\n\n");
            Append(text, Properties.Resources.AppMetadata_JsonFirst);
            Append(text, Properties.Resources.AppMetadata_Guide);
            Append(text, Properties.Resources.AppMetadata_ModuleGuide);
            return text.ToString();
        }

        /// <summary>1 つのモジュールの説明 (一覧の行・埋め込みのモジュールつき)。使えないモジュールなら null。</summary>
        public async Task<string?> CreateAsync(string moduleName)
        {
            var builder = CreateBuilder();
            var screens = new ScreenDocument(Design, builder);
            var modules = await DescribeAsync(builder, screens, [moduleName]);
            if (modules.FirstOrDefault()?.Name != moduleName) return null;

            var text = new StringBuilder();
            text.Append("# ").Append(string.Format(Properties.Resources.AppMetadata_ModuleTitle, modules[0].Title ?? moduleName)).Append("\n\n");
            AppendSource(text);
            Append(text, Properties.Resources.AppMetadata_JsonFirst);
            Append(text, Properties.Resources.AppMetadata_ModuleGuide);
            foreach (var module in modules) await AppendModuleAsync(text, builder, screens, module, "##");
            return text.ToString();
        }

        AppMetadataBuilder CreateBuilder() => new(Design, Design.PageFrames, new ClientMetadataAccess(services), includesScreens: true);

        static void Append(StringBuilder text, string section) => text.Append(section.ReplaceLineEndings("\n").Trim()).Append("\n\n");

        void AppendSource(StringBuilder text) => Append(text, string.Format(Properties.Resources.AppMetadata_Source, DateTime.Now.ToString("yyyy-MM-dd HH:mm"), baseUri.TrimEnd('/'))); //モジュールの url は / で始まる

        //名前の順に説明を集める。後ろに、一覧の行・埋め込みに使うモジュールを足す
        static async Task<List<ModuleMetadata>> DescribeAsync(AppMetadataBuilder builder, ScreenDocument screens, List<string> names)
        {
            var list = new List<ModuleMetadata>();
            var known = names.ToHashSet();
            for (var i = 0; i < names.Count; i++)
            {
                //設計は初めて使うときに読み解かれるので、大きいアプリでは時間が掛かる。途中で画面の描画に譲る
                if (i % 20 == 19) await Task.Delay(1);
                if (await builder.DescribeAsync(names[i]) is not { } module) continue;
                list.Add(module);
                names.AddRange((module.Fields ?? []).Select(e => e.List is { Fields: null } rows ? rows.Module : e.Module).OfType<string>().Concat(await screens.FindShownModulesAsync(module.Name)).Where(known.Add));
            }
            return list;
        }

        static void AppendList(StringBuilder text, List<ModuleMetadata> modules)
        {
            text.Append("## ").Append(Properties.Resources.AppMetadata_ModulesTitle).Append("\n\n");
            text.Append(Properties.Resources.AppMetadata_ModulesHeader).Append("\n|---|---|---|---|\n");
            foreach (var module in modules) text.Append($"| [{Cell(module.Name)}]({ModuleFolder}/{module.Name}.md) | {Cell(module.Title)} | {Cell(module.Url?.List ?? module.Url?.Detail)} | {Operations(module)} |\n");
            text.Append('\n');
        }

        async Task AppendModuleAsync(StringBuilder text, AppMetadataBuilder builder, ScreenDocument screens, ModuleMetadata module, string heading)
        {
            text.Append(heading).Append(' ').Append(module.Name);
            if (module.Title != null) text.Append(" (").Append(module.Title.ReplaceLineEndings(" ")).Append(')');
            text.Append("\n\n");

            heading += "#";
            await screens.AppendAsync(text, module, heading);
            text.Append(heading).Append(' ').Append(Properties.Resources.AppMetadata_FieldsTitle).Append("\n\n");
            var json = JsonSerializer.SerializeToNode(module, _options)!.AsObject();
            AppendJson(text, json, "fields");

            var parts = Parts(module.Name).ToList();
            if (parts.Count != 0)
            {
                //ヘッダーなどに同じ名前のものがあっても、この画面の方を指すように
                var pages = screens.FindPageItems(Design.Modules.Find(module.Name)!);
                text.Append(heading).Append(' ').Append(Properties.Resources.AppMetadata_PartsTitle).Append("\n\n");
                text.Append(Properties.Resources.AppMetadata_PartsHeader).Append("\n|---|---|---|\n");
                foreach (var (name, button, kind, label) in parts) text.Append($"| `{(pages.TryGetValue(name, out var page) ? page + " " : null)}[data-name='{name}'] {button}` | {kind} | {Cell(label)} |\n");
                text.Append('\n');
            }
            if (await JsonTemplate.CreateAsync(Design, builder, module) is { } template)
            {
                text.Append(heading).Append(' ').Append(Properties.Resources.AppMetadata_Template).Append("\n\n");
                AppendJson(text, template, "Fields");
            }
        }

        //項目 1 つを 1 行にした JSON (長いファイルを行で検索できるように)
        static void AppendJson(StringBuilder text, JsonObject json, string fieldsName)
        {
            var fields = json[fieldsName];
            json.Remove(fieldsName);
            var head = json.ToJsonString(_options);
            text.Append("```json\n").Append(head, 0, head.Length - 1);
            var (open, close, lines) = fields switch
            {
                JsonArray array => ('[', ']', array.Select(e => e!.ToJsonString(_options))),
                JsonObject map => ('{', '}', map.Select(e => JsonSerializer.Serialize(e.Key, _options) + ":" + e.Value!.ToJsonString(_options))),
                _ => (' ', ' ', []),
            };
            if (fields != null) text.Append(",\"").Append(fieldsName).Append("\":").Append(open).Append('\n').Append(string.Join(",\n", lines)).Append('\n').Append(close);
            text.Append("}\n```\n\n");
        }

        //詳細の画面に置いてある、押すもの
        IEnumerable<(string Name, string Button, string Kind, string? Label)> Parts(string moduleName)
        {
            if (Design.Modules.Find(moduleName) is not { } module) yield break;
            var placed = module.DetailLayouts.Values.SelectMany(e => e.Layout.GetDescendantLayouts<FieldLayoutDesign>()).Select(e => e.FieldName).ToHashSet();
            foreach (var field in module.Fields.Where(e => placed.Contains(e.Name)))
            {
                if (field is SubmitButtonFieldDesign submit) yield return (field.Name, "button", Properties.Resources.AppMetadata_PartSave, submit.Text);
                else if (field is ButtonFieldDesign button) yield return (field.Name, "button", Properties.Resources.AppMetadata_PartButton, button.Text);
                else if (field is CopyModuleButtonFieldDesign copy) yield return (field.Name, "button", Properties.Resources.AppMetadata_PartButton, copy.Text);
                else if (field is JsonTransferFieldDesign { Action: JsonTransferAction.Both or JsonTransferAction.Paste or JsonTransferAction.All } json)
                    yield return (field.Name, "button[data-system='json-transfer-paste']", Properties.Resources.JsonTransfer_Paste, json.PasteText);
            }
        }

        static string Operations(ModuleMetadata module)
        {
            if (module.HasRecords == false) return Properties.Resources.AppMetadata_ScreenOnly;
            List<string> list = [];
            if (module.CanRead) list.Add(Properties.Resources.AppMetadata_Read);
            if (module.CanCreate) list.Add(Properties.Resources.AppMetadata_Create);
            if (module.CanUpdate) list.Add(Properties.Resources.AppMetadata_Update);
            if (module.CanDelete) list.Add(Properties.Resources.AppMetadata_Delete);
            return string.Join(" / ", list);
        }

        static string Cell(string? text) => (text ?? string.Empty).Replace("|", "\\|").ReplaceLineEndings(" ");
    }
}
