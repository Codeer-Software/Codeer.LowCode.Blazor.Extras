using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>モジュールの画面での呼び名と URL。どちらもモジュールの設計ではなく、ページフレームにある。</summary>
    internal static class ModulePages
    {
        /// <summary>
        /// モジュールのページ定義 (そのモジュールを表示するページフレーム上の設定)。フレームごとに、サイドバー・ヘッダーのリンク → その他のページ → トップページの順。
        /// </summary>
        static IEnumerable<(PageFrameDesign Frame, ModulePageDesign Page)> Pages(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            foreach (var name in pageFrames.GetPageFrameNames())
            {
                if (pageFrames.Find(name) is not { } frame) continue;
                foreach (var page in frame.Left.Links.Concat(frame.Right.Links).Concat(frame.Header.Links).Cast<ModulePageDesign>()
                    .Concat(frame.OtherPageModuleDesigns).Append(frame.TopPageModuleDesign))
                    if (page != null && page.Module == module.Name) yield return (frame, page);
            }
        }

        /// <summary>URL の 2 つの部分 (ページフレームとモジュール) が指すモジュールの名前。本体のページと同じ引き方 (大文字小文字は見ない・ほかのフレームへのリンクは見ない)。無ければ null。</summary>
        public static string? FindModuleName(IPageFrameDesigns pageFrames, string frameSegment, string moduleSegment) => FindPage(pageFrames, frameSegment, moduleSegment)?.Module;

        static ModulePageDesign? FindPage(IPageFrameDesigns pageFrames, string frameSegment, string moduleSegment)
        {
            if (string.IsNullOrEmpty(moduleSegment)) return null;
            var name = pageFrames.GetPageFrameNames().FirstOrDefault(e => Same(e, frameSegment));
            if (name == null || pageFrames.Find(name) is not { } frame) return null;
            var pages = frame.Header.Links.Concat(frame.Left.Links).Concat(frame.Right.Links).Where(e => string.IsNullOrEmpty(e.PageFrame) || Same(e.PageFrame, frame.Name)).Cast<ModulePageDesign>()
                .Concat(frame.OtherPageModuleDesigns).ToList();
            if (frame.TopPageModuleDesign is { } top) pages.Add(top);
            return pages.FirstOrDefault(e => Same(e.ModuleUrlSegment, moduleSegment)) ?? pages.FirstOrDefault(e => string.IsNullOrEmpty(e.ModuleUrlSegment) && Same(e.Module, moduleSegment));

            static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// モジュールの画面上の呼び名。サイドバーのリンクの表示名 → 一覧ページのタイトル → 詳細ページのタイトルの順。どれも無ければ null (モジュール名だけで呼ぶ)。
        /// </summary>
        public static string? Title(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            if (Pages(pageFrames, module).Select(e => e.Page).FirstOrDefault() is not { } page) return null;
            var title = (page as PageLink)?.Title;
            if (string.IsNullOrEmpty(title)) title = page.ListPageDesign.PageTitle;
            if (string.IsNullOrEmpty(title)) title = page.DetailPageDesign.PageTitle;
            return string.IsNullOrEmpty(title) || title == module.Name ? null : title;
        }

        /// <summary>
        /// モジュールの画面 URL (一覧と詳細の雛形)。CLB の URL は /{ページフレーム}/{モジュールの URL セグメント}[/{Id}]。
        /// ページの種類で開けない方は null。どちらも無ければ (開けるページの無いモジュール) 全体が null。
        /// レコードを Id で指せないモジュール (画面だけのものなど) の詳細は、{Id} の付かない URL。
        /// </summary>
        public static (string? List, string? Detail)? Urls(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            string? list = null, detail = null;
            foreach (var (frame, page) in Pages(pageFrames, module))
            {
                var frameName = string.IsNullOrEmpty(page.PageFrame) ? frame.Name : page.PageFrame;
                var segment = string.IsNullOrEmpty(page.ModuleUrlSegment) ? module.Name : page.ModuleUrlSegment;
                //開いたときに使われるのは、そのフレームの中でセグメントから引いたページの設定
                if (FindPage(pageFrames, frameName, segment) is not { } opened || opened.Module != module.Name) continue;
                var url = "/" + frameName + "/" + segment;
                var showsList = ShowsList(opened, module);
                if (showsList) list ??= url;
                if (opened.ModulePageType == ModulePageType.List) continue;
                if (FieldRules.IdField(module) != null) detail ??= url + "/{Id}";
                else if (!showsList) detail ??= url;
            }
            return list == null && detail == null ? null : (list, detail);
        }

        //Id の無い URL で一覧が出るか (出なければ詳細)。本体のページと同じ判定
        static bool ShowsList(ModulePageDesign page, ModuleDesign module) => page.ModulePageType switch
        {
            ModulePageType.ListToDetail or ModulePageType.List => true,
            ModulePageType.Auto => page.ListPageDesign.ListFieldDesign is not ListFieldDesign list
                || module.ListLayouts.TryGetValue(list.LayoutName, out var layout) && layout.Elements.SelectMany(e => e).Any(e => !string.IsNullOrEmpty(e.FieldName) || !string.IsNullOrEmpty(e.DetailLayoutName)),
            _ => false,
        };
    }
}
