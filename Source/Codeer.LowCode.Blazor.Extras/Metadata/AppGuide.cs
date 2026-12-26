using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>ブラウザを操作する AI が最初に読む文章 (Markdown)。業務の説明 (設計者が書いたもの)・使い方・モジュールの一覧。</summary>
    internal static class AppGuide
    {
        public static string Create(string? business, IReadOnlyList<ModuleMetadata> modules)
        {
            var text = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(business)) text.Append(business.Trim()).Append("\n\n---\n\n");
            text.Append(Properties.Resources.AppMetadata_Guide.ReplaceLineEndings("\n").Trim()).Append("\n\n");

            text.Append("## ").Append(Properties.Resources.AppMetadata_ModulesTitle).Append("\n\n");
            var pages = modules.Where(e => e.Url != null).ToList();
            if (pages.Count != 0)
            {
                text.Append(Properties.Resources.AppMetadata_ModulesHeader).Append("\n|---|---|---|---|\n");
                foreach (var module in pages)
                    text.Append($"| {Cell(module.Name)} | {Cell(module.Title)} | {Cell(module.Url!.List ?? module.Url.Detail)} | {Operations(module)} |\n");
            }
            if (modules.Count != pages.Count)
            {
                if (pages.Count != 0) text.Append('\n');
                text.Append(string.Format(Properties.Resources.AppMetadata_OtherModules, modules.Count - pages.Count)).Append('\n');
            }
            return text.ToString();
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
