using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// 画面の説明 (Markdown)。どの画面がどこから開けて、何がどの順に並んでいるか。ページフレームとレイアウトの設計から作る。
    /// 載せるのは、現在のユーザーに説明する項目だけ (<see cref="AppMetadataBuilder.FindPlacedAsync"/>)。
    /// </summary>
    internal sealed class ScreenDocument(DesignData design, AppMetadataBuilder builder)
    {
        /// <summary>画面の一覧 (ページフレームごとに、メニューの並びの順)。</summary>
        public void AppendPages(StringBuilder text, List<ModuleMetadata> modules)
        {
            var pages = modules.SelectMany(e => ModulePages.OpenPages(design.PageFrames, design.Modules.Find(e.Name)!)).ToLookup(e => e.Frame.Name);
            text.Append("## ").Append(Properties.Resources.AppMetadata_PagesTitle).Append("\n\n");
            foreach (var name in design.PageFrames.GetPageFrameNames())
            {
                if (design.PageFrames.Find(name) is not { } frame || !pages[name].Any()) continue;
                text.Append("### ").Append(name).Append("\n\n");
                AppendFrameModule(text, modules, Properties.Resources.AppMetadata_PlaceHeader, frame.Header.IsVisible, frame.Header.ModuleName);
                AppendFrameModule(text, modules, Properties.Resources.AppMetadata_PlaceLeft, frame.Left.IsVisible, frame.Left.ModuleName);
                AppendFrameModule(text, modules, Properties.Resources.AppMetadata_PlaceRight, frame.Right.IsVisible, frame.Right.ModuleName);
                text.Append(Properties.Resources.AppMetadata_PagesHeader).Append("\n|---|---|---|---|---|\n");
                foreach (var (place, page) in Places(frame))
                {
                    var found = pages[name].FirstOrDefault(e => ReferenceEquals(e.Link, page));
                    if (found.Link == null) continue;
                    var isRecord = found.List == null || !string.IsNullOrEmpty(page.Id);
                    var kind = isRecord ? Properties.Resources.AppMetadata_ScreenDetail : Properties.Resources.AppMetadata_ScreenList;
                    text.Append($"| {place} | {Cell((page as PageLink)?.Title)} | {Cell(Url(page, found.List, found.Detail))} | {kind} | {Cell(page.Module)} |\n");
                }
                text.Append('\n');
            }
        }

        static void AppendFrameModule(StringBuilder text, List<ModuleMetadata> modules, string place, bool isVisible, string module)
        {
            if (isVisible && modules.Any(e => e.Name == module)) text.Append("- ").Append(string.Format(Properties.Resources.AppMetadata_FrameModule, place, module)).Append("\n\n");
        }

        static IEnumerable<(string Place, ModulePageDesign Page)> Places(PageFrameDesign frame)
        {
            var other = Properties.Resources.AppMetadata_PlaceOther;
            if (frame.TopPageModuleDesign is { } top) yield return (Properties.Resources.AppMetadata_PlaceTop, top);
            foreach (var e in frame.Header.Links) yield return (frame.Header.IsVisible ? Properties.Resources.AppMetadata_PlaceHeader : other, e);
            foreach (var e in frame.Left.Links) yield return (frame.Left.IsVisible ? Properties.Resources.AppMetadata_PlaceLeft : other, e);
            foreach (var e in frame.Right.Links) yield return (frame.Right.IsVisible ? Properties.Resources.AppMetadata_PlaceRight : other, e);
            foreach (var e in frame.OtherPageModuleDesigns) yield return (other, e);
        }

        //リンクを押すと開くアドレス (本体のメニューと同じ組み方)
        string? Url(ModulePageDesign page, string? list, string? detail)
        {
            var url = list ?? detail?.Replace("/{Id}", string.Empty);
            if (!string.IsNullOrEmpty(page.Id)) url += "/" + Uri.EscapeDataString(page.Id);
            var module = design.Modules.Find(page.Module)!;
            var query = !ModulePages.ShowsList(page, module) ? page.DetailPageDesign.UrlParameter
                : module.SearchLayouts.TryGetValue(page.ListPageDesign.SearchLayoutName, out var search) && !string.IsNullOrEmpty(search.OnSearchInitialization) ? "initialize_search=true" : null;
            return string.IsNullOrEmpty(query) ? url : url + "?" + query;
        }

        /// <summary>1 つのモジュールの画面 (開くアドレスと、レイアウトごとの並び)。</summary>
        /// <param name="heading">見出しの印</param>
        public async Task AppendAsync(StringBuilder text, ModuleMetadata metadata, string heading)
        {
            var module = design.Modules.Find(metadata.Name)!;
            var pages = ModulePages.OpenPages(design.PageFrames, module).ToList();
            var lists = pages.Where(e => e.List != null).Select(e => e.Opened.ListPageDesign).ToList();
            var rows = pages.SelectMany(e => PageRows(metadata, module, e.Opened, e.List, e.Detail)).Distinct().ToList();
            if (rows.Count != 0)
            {
                text.Append(heading).Append(' ').Append(Properties.Resources.AppMetadata_ModulePagesTitle).Append("\n\n");
                text.Append(Properties.Resources.AppMetadata_ModulePagesHeader).Append("\n|---|---|---|---|\n").Append(string.Concat(rows)).Append('\n');
            }
            foreach (var (name, layout) in module.DetailLayouts)
            {
                List<string> places = [];
                if (pages.Any(e => e.Detail != null && e.Opened.DetailPageDesign.LayoutName == name)) places.Add(Place(Properties.Resources.AppMetadata_SelectorPage, $"[data-module='{module.Name}'] {Item}"));
                foreach (var (selector, place) in FrameSelectors(module.Name)) if (name.Length == 0) places.Add(Place(place, $"{selector} {Item}"));
                if (lists.Any(e => e.ListFieldDesign is ListFieldDesign list && module.ListLayouts.TryGetValue(list.LayoutName, out var table) && table.Elements.Any(r => r.Any(c => c.DetailLayoutName == name && name.Length != 0))))
                    places.Add(Place(Properties.Resources.AppMetadata_SelectorListPage, $"[list-module='{module.Name}'] [data-system='list-field'] tbody tr {Item}"));
                if (lists.Any(e => e.ListFieldDesign is ListFieldDesignBase list and not ListFieldDesign && list.LayoutName == name))
                    places.Add(Place(Properties.Resources.AppMetadata_SelectorListPage, $"[list-module='{module.Name}'] [data-system='list-field'] {Item}"));
                places.Add(Place(Properties.Resources.AppMetadata_SelectorDialog, $"[data-module-design='{module.Name}'] {Item}"));
                await AppendLayoutAsync(text, metadata, module, $"{heading} {DetailName(name)}", places, layout.Layout, false);
            }
            foreach (var (name, layout) in module.ListLayouts)
            {
                var lines = new List<string>();
                foreach (var row in layout.Elements)
                {
                    var items = new List<string>();
                    foreach (var element in row)
                    {
                        if (!string.IsNullOrEmpty(element.DetailLayoutName)) items.Add("→ " + DetailName(element.DetailLayoutName));
                        else if (await ItemAsync(metadata, module, element.FieldName, element.IsViewOnly == true || IsLinked(element.FieldName) && !(element.IsViewOnly == false && design.AppSettings.CanWriteLinkedFields), element.Label) is { } item) items.Add(item);
                    }
                    if (items.Count != 0) lines.Add("- " + string.Join(Separator, items));
                }
                List<string> places = lists.Any(e => e.ListFieldDesign is ListFieldDesign list && list.LayoutName == name)
                    ? [Place(Properties.Resources.AppMetadata_SelectorListPage, $"[list-module='{module.Name}'] [data-system='list-field'] tbody tr {Item}")] : [];
                AppendLines(text, $"{heading} {ListName(name)}", places, lines);
            }
            foreach (var (name, layout) in module.SearchLayouts)
            {
                List<string> places = [];
                if (lists.Any(e => e.SearchLayoutName == name))
                {
                    var page = $"[list-module='{module.Name}'] [data-system='search-field']";
                    places.Add(Place(Properties.Resources.AppMetadata_SelectorListPage, $"{page} {Item}"));
                    if (layout.ShowDefaultSearchButtons) places.AddRange([Place(Properties.Resources.AppMetadata_SelectorSearch, $"{page} [data-system='search']"), Place(Properties.Resources.AppMetadata_SelectorClear, $"{page} [data-system='clear']")]);
                }
                await AppendLayoutAsync(text, metadata, module, $"{heading} {SearchName(name)}", places, layout.Layout, true);
            }
        }

        //ヘッダーとサイドバーに出るモジュール (名前の無いレイアウトで出る)
        IEnumerable<(string Selector, string Place)> FrameSelectors(string module)
        {
            var frames = design.PageFrames.GetPageFrameNames().Select(design.PageFrames.Find).OfType<PageFrameDesign>().ToList();
            if (frames.Any(e => e.Header.IsVisible && e.Header.ModuleName == module)) yield return ("[data-system='topbar']", Properties.Resources.AppMetadata_PlaceHeader);
            if (frames.Any(e => e.Left.IsVisible && e.Left.ModuleName == module)) yield return ("[data-system='sidebar'][data-system-placement='left']", Properties.Resources.AppMetadata_PlaceLeft);
            if (frames.Any(e => e.Right.IsVisible && e.Right.ModuleName == module)) yield return ("[data-system='sidebar'][data-system-placement='right']", Properties.Resources.AppMetadata_PlaceRight);
        }

        /// <summary>1 件の画面に置いてある項目と、その場所を指す CSS セレクタ。どの画面にも無い項目は出ない。</summary>
        public Dictionary<string, string> FindPageItems(ModuleDesign module)
        {
            var items = new Dictionary<string, string>();
            foreach (var name in ModulePages.OpenPages(design.PageFrames, module).Where(e => e.Detail != null).Select(e => e.Opened.DetailPageDesign.LayoutName).Distinct())
            {
                if (!module.DetailLayouts.TryGetValue(name, out var layout)) continue;
                var bands = (layout.Layout as GridLayoutDesign)?.Rows.Select(e => (Selector: BandSelector((GridLayoutDesign)layout.Layout, e), Row: e)).Where(e => e.Selector != null) ?? [];
                foreach (var (selector, row) in bands)
                    foreach (var field in row.Columns.Select(e => e.Layout).OfType<LayoutDesignBase>().SelectMany(Fields)) items.TryAdd(field, selector!);
                foreach (var field in Fields(layout.Layout)) items.TryAdd(field, $"[data-module='{module.Name}']");
            }
            return items;

            static IEnumerable<string> Fields(LayoutDesignBase layout)
                => layout is FieldLayoutDesign field ? [field.FieldName] : layout.GetDescendantLayouts<FieldLayoutDesign>().Select(e => e.FieldName);
        }

        //画面の上下の帯に出る行 (いちばん外の枠の、先頭のヘッダー行と最後のフッター行)。画面の要素の外に出る
        static string? BandSelector(GridLayoutDesign root, GridRow row)
            => row.GridRowType == GridRowType.Header && ReferenceEquals(row, root.Rows[0]) ? "main > header"
                : row.GridRowType == GridRowType.Footer && ReferenceEquals(row, root.Rows[^1]) ? "main > footer" : null;

        //項目を指す CSS セレクタ (「項目名」を、その下に並ぶ名前に置き換える)
        static string Item => $"[data-name='{Properties.Resources.AppMetadata_SelectorItem}']";

        static string Place(string place, string selector) => $"{place} `{selector}`";

        /// <summary>モジュールの画面に出る、ほかのモジュール (一覧の行・埋め込み)。</summary>
        public async Task<List<string>> FindShownModulesAsync(string moduleName)
        {
            var module = design.Modules.Find(moduleName)!;
            var names = module.DetailLayouts.Values.SelectMany(e => e.Layout.GetDescendantLayouts<FieldLayoutDesign>()).Select(e => e.FieldName).ToHashSet();
            var list = new List<string>();
            foreach (var field in module.Fields.Where(e => names.Contains(e.Name)))
                if (Target(field) is { } target && await builder.CanShowAsync(module, field.Name) && await FindTargetAsync(target.Module) != null) list.Add(target.Module);
            return list;
        }

        static IEnumerable<string> PageRows(ModuleMetadata metadata, ModuleDesign module, ModulePageDesign page, string? list, string? detail)
        {
            if (list != null)
            {
                var layouts = (page.ListPageDesign.ListFieldDesign as ListFieldDesignBase) switch
                {
                    ListFieldDesign table => ListName(table.LayoutName) + " / ",
                    { } other => DetailName(other.LayoutName) + " / ",
                    _ => string.Empty,
                } + SearchName(page.ListPageDesign.SearchLayoutName);
                var buttons = new List<string>();
                if (metadata.CanCreate && page.ListPageDesign.UseNavigateToCreate) buttons.Add(Properties.Resources.AppMetadata_PageCreate);
                if (page.ListPageDesign.CanBulkDataDownload) buttons.Add(Properties.Resources.AppMetadata_PageDownload);
                if (metadata.CanCreate && metadata.CanUpdate && page.ListPageDesign.CanBulkDataUpdate) buttons.Add(Properties.Resources.AppMetadata_PageUpload);
                if (page.ListPageDesign.UseSubmitButton) buttons.Add(Properties.Resources.AppMetadata_PartSave);
                yield return $"| {Cell(list)} | {Properties.Resources.AppMetadata_ScreenList} | {Cell(layouts)} | {string.Join(" / ", buttons)} |\n";
            }
            if (detail != null) yield return $"| {Cell(detail)} | {Properties.Resources.AppMetadata_ScreenDetail} | {Cell(DetailName(page.DetailPageDesign.LayoutName))} |  |\n";
        }

        static string DetailName(string layout) => LayoutName(Properties.Resources.AppMetadata_ScreenDetail, layout);
        static string ListName(string layout) => LayoutName(Properties.Resources.AppMetadata_ListColumns, layout);
        static string SearchName(string layout) => LayoutName(Properties.Resources.AppMetadata_SearchFields, layout);
        static string LayoutName(string kind, string layout) => string.IsNullOrEmpty(layout) ? kind : $"{kind} `{layout}`";

        const string Separator = " ｜ ";

        async Task AppendLayoutAsync(StringBuilder text, ModuleMetadata metadata, ModuleDesign module, string heading, List<string> places, LayoutDesignBase layout, bool isSearch)
        {
            var lines = new List<string>();
            if (!isSearch && layout is GridLayoutDesign root && root.Rows.Any(e => BandSelector(root, e) != null))
            {
                await AddBandAsync(root.Rows[0], "main > header", Properties.Resources.AppMetadata_BandTop);
                await AddAsync(lines, metadata, module, new GridLayoutDesign { Rows = root.Rows.Where(e => BandSelector(root, e) == null).ToList(), IsViewOnly = root.IsViewOnly, IsExpandable = root.IsExpandable, ExpanderLabel = root.ExpanderLabel }, 0, false, false);
                await AddBandAsync(root.Rows[^1], "main > footer", Properties.Resources.AppMetadata_BandBottom);

                async Task AddBandAsync(GridRow row, string selector, string title)
                {
                    if (BandSelector(root, row) != selector) return;
                    var part = new List<string>();
                    await AddAsync(part, metadata, module, new GridLayoutDesign { Rows = [row], IsViewOnly = root.IsViewOnly }, 1, false, false);
                    if (part.Count != 0) lines.AddRange(part.Prepend("- " + string.Format(title, selector)));
                }
            }
            else await AddAsync(lines, metadata, module, layout, 0, false, isSearch);
            AppendLines(text, heading, places, lines);
        }

        static void AppendLines(StringBuilder text, string heading, List<string> places, List<string> lines)
        {
            if (lines.Count == 0) return;
            text.Append(heading).Append("\n\n");
            if (places.Count != 0) text.Append("CSS: ").Append(string.Join(Separator, places)).Append("\n\n");
            text.Append(string.Join("\n", lines)).Append("\n\n");
        }

        //画面で横に並ぶ項目を 1 行にする。タブと折りたたみは見出しの行を作って、中を字下げする
        async Task AddAsync(List<string> lines, ModuleMetadata metadata, ModuleDesign module, LayoutDesignBase layout, int depth, bool isViewOnly, bool isSearch)
        {
            isViewOnly = layout.IsViewOnly ?? isViewOnly;
            switch (layout)
            {
                case TabLayoutDesign tab:
                    for (var i = 0; i < tab.Layouts.Count; i++)
                        await AddGroupAsync(string.Format(Properties.Resources.AppMetadata_Tab, OneLine(tab.Tabs.ElementAtOrDefault(i))), [[tab.Layouts[i]]]);
                    break;
                case GridLayoutDesign grid:
                    var rows = grid.Rows.Select(e => e.Columns.Select(c => c.Layout));
                    if (grid.IsExpandable) await AddGroupAsync(string.Format(Properties.Resources.AppMetadata_Expander, OneLine(grid.ExpanderLabel)), rows);
                    else await AddRowsAsync(rows, depth);
                    break;
                case CanvasLayoutDesign canvas:
                    await AddRowsAsync(canvas.Elements.GroupBy(e => e.Top).OrderBy(e => e.Key).Select(e => e.OrderBy(c => c.Left).Select(c => c.Layout)), depth);
                    break;
                default:
                    await AddRowsAsync([[layout]], depth);
                    break;
            }

            async Task AddGroupAsync(string title, IEnumerable<IEnumerable<LayoutDesignBase?>> rows)
            {
                var count = lines.Count;
                lines.Add(Indent(depth) + title);
                await AddRowsAsync(rows, depth + 1);
                if (lines.Count == count + 1) lines.RemoveAt(count); //説明する項目が中に無い
            }

            async Task AddRowsAsync(IEnumerable<IEnumerable<LayoutDesignBase?>> rows, int depth)
            {
                foreach (var row in rows)
                {
                    var items = new List<string>();
                    foreach (var cell in row.OfType<LayoutDesignBase>())
                    {
                        if (cell is FieldLayoutDesign field)
                        {
                            if (await ItemAsync(metadata, module, field.FieldName, !isSearch && IsLinked(field.FieldName) || (field.IsViewOnly ?? isViewOnly)) is { } item) items.Add(item);
                            continue;
                        }
                        Flush();
                        await AddAsync(lines, metadata, module, cell, depth, isViewOnly, isSearch);
                    }
                    Flush();

                    void Flush()
                    {
                        if (items.Count != 0) lines.Add(Indent(depth) + string.Join(Separator, items));
                        items.Clear();
                    }
                }
            }
        }

        //リンク越しの項目は、設計で外さない限り書けない (外せるのは一覧の列だけ)
        static bool IsLinked(string name) => name.Contains('.');

        static string Indent(int depth) => new string(' ', depth * 2) + "- ";

        //項目 1 つ。`名前` 画面に出る文字 [種類・印] → 中に出るもの。説明しない項目は null
        async Task<string?> ItemAsync(ModuleMetadata metadata, ModuleDesign module, string name, bool isViewOnly, string? header = null)
        {
            if (string.IsNullOrEmpty(name) || await builder.FindPlacedAsync(module, name) is not { } placed) return null;
            var field = placed.Field;
            if (field is LabelFieldDesign label && IsNameOfField(module, label)) return null;

            var isMultiple = FieldRules.IsMultiple(field) && !FieldRules.IsOpaque(field);
            var isValue = FieldRules.ValueType(field) != null || isMultiple;
            List<string> marks = [isMultiple ? FieldTypes.Object : isValue ? AppMetadataBuilder.TypeName(field) : KindName(field)];
            if (isValue && !name.Contains('.') && !FieldRules.IsSystem(name) && metadata.Fields?.Any(e => e.Name == name) != true) marks.Add(Properties.Resources.AppMetadata_NotSaved);
            if (isViewOnly) marks.Add(Properties.Resources.AppMetadata_ViewOnly);

            var text = new StringBuilder($"`{name}`");
            var caption = OneLine(!string.IsNullOrEmpty(header) ? header : Caption(field) ?? AppMetadataBuilder.Label(placed.Module, field));
            if (caption.Length != 0) text.Append(' ').Append(caption);
            text.Append(" [").Append(string.Join(", ", marks)).Append(']');
            if (Target(field) is { } target && await FindTargetAsync(target.Module) != null) text.Append(" → `").Append(target.Module).Append('`').Append(target.Layout.Length == 0 ? null : " " + target.Layout);
            //相手を選ぶ画面に出るもの
            else if (field is LinkFieldDesign { SearchCondition.ModuleName.Length: > 0 } link && await FindTargetAsync(link.SearchCondition.ModuleName) != null) text.Append($" → `{link.SearchCondition.ModuleName}` {ListName(link.ListLayoutName)} / {SearchName(link.SearchLayoutName)}");
            else if (field is SearchFieldDesign { ResultsViewFieldName: { Length: > 0 } results } && await builder.CanShowAsync(module, results)) text.Append(" → `").Append(results).Append('`');
            return text.ToString();
        }

        //項目に付けたラベルで、項目の名前を出しているだけのもの (文字が空なら、画面には項目の名前が出る)。名前は項目の方に載る
        static bool IsNameOfField(ModuleDesign module, LabelFieldDesign label)
            => string.IsNullOrEmpty(label.OnClick) && module.Fields.FirstOrDefault(e => e.Name == label.RelativeField) is { } field
                && (string.IsNullOrWhiteSpace(label.Text) || label.Text.Trim() == (AppMetadataBuilder.Label(module, field) ?? field.Name));

        async Task<ModuleDesign?> FindTargetAsync(string name) => design.Modules.Find(name) is { } module && await builder.IsVisibleAsync(module) ? module : null;

        //項目の中に出る、ほかのモジュールとそのレイアウト
        static (string Module, string Layout)? Target(FieldDesignBase field) => field switch
        {
            ModuleFieldDesign { ModuleName.Length: > 0 } embedded => (embedded.ModuleName, DetailName(embedded.LayoutName)),
            ListFieldDesign { SearchCondition.ModuleName.Length: > 0 } list => (list.SearchCondition.ModuleName, ListName(list.LayoutName)),
            ListFieldDesignBase { SearchCondition.ModuleName.Length: > 0 } list => (list.SearchCondition.ModuleName, DetailName(list.LayoutName)),
            //カレンダー・ガントなど
            ISearchResultsViewFieldDesign { SearchCondition.ModuleName.Length: > 0 } view => (view.SearchCondition.ModuleName, string.Empty),
            _ => null,
        };

        /// <summary>ボタン・ラベルに出る文字。それ以外の項目は null。</summary>
        public static string? Caption(FieldDesignBase field) => field switch
        {
            SubmitButtonFieldDesign submit => submit.Text,
            ButtonFieldDesign button => button.Text,
            CopyModuleButtonFieldDesign copy => copy.Text,
            LabelFieldDesign { IsHtml: true } label => WebUtility.HtmlDecode(Regex.Replace(label.Text, "<[^>]*>", " ")),
            LabelFieldDesign label => label.Text,
            _ => null,
        };

        //値を持たない項目の種類。フィールドの型の名前から取る
        static string KindName(FieldDesignBase field)
        {
            const string suffix = "FieldDesign";
            var name = field.GetType().Name;
            return name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;
        }

        static string OneLine(string? text) => Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();

        static string Cell(string? text) => OneLine(text).Replace("|", "\\|");
    }
}
