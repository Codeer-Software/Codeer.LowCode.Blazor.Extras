using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>モジュールの画面での呼び名と URL。どちらもモジュールの設計ではなく、ページフレームにある。</summary>
    internal static class ModulePages
    {
        /// <summary>
        /// モジュールのページ定義 (そのモジュールを表示するページフレーム上の設定)。サイドバーのリンク → その他のページ → トップページの順で探す。無ければ null。
        /// </summary>
        static (PageFrameDesign Frame, ModulePageDesign Page)? FindPage(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            foreach (var name in pageFrames.GetPageFrameNames())
            {
                var frame = pageFrames.Find(name);
                if (frame == null) continue;
                var page = frame.Left.Links.Concat(frame.Right.Links).FirstOrDefault(l => l.Module == module.Name)
                           ?? frame.OtherPageModuleDesigns.FirstOrDefault(p => p.Module == module.Name)
                           ?? (frame.TopPageModuleDesign?.Module == module.Name ? frame.TopPageModuleDesign : null);
                if (page != null) return (frame, page);
            }
            return null;
        }

        /// <summary>
        /// モジュールの画面上の呼び名。サイドバーのリンクの表示名 → 一覧ページのタイトル → 詳細ページのタイトルの順。どれも無ければ null (モジュール名だけで呼ぶ)。
        /// </summary>
        public static string? Title(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            if (FindPage(pageFrames, module) is not { } found) return null;
            var title = (found.Page as PageLink)?.Title;
            if (string.IsNullOrEmpty(title)) title = found.Page.ListPageDesign.PageTitle;
            if (string.IsNullOrEmpty(title)) title = found.Page.DetailPageDesign.PageTitle;
            return string.IsNullOrEmpty(title) || title == module.Name ? null : title;
        }

        /// <summary>
        /// モジュールの画面 URL (一覧と詳細の雛形)。CLB の URL は /{ページフレーム}/{モジュールの URL セグメント}[/{Id}]。
        /// ページフレームにそのモジュールのページがあればそのフレームとセグメントを使い、無ければアプリのルートのフレーム (無ければ最初のフレーム) の下で組む。
        /// フレームが 1 つも無ければ null。
        /// </summary>
        public static (string List, string Detail)? Urls(IPageFrameDesigns pageFrames, ModuleDesign module)
        {
            string? frameName;
            var segment = module.Name;
            if (FindPage(pageFrames, module) is { } found)
            {
                frameName = string.IsNullOrEmpty(found.Page.PageFrame) ? found.Frame.Name : found.Page.PageFrame;
                if (!string.IsNullOrEmpty(found.Page.ModuleUrlSegment)) segment = found.Page.ModuleUrlSegment;
            }
            else
            {
                var names = pageFrames.GetPageFrameNames();
                frameName = names.FirstOrDefault(n => pageFrames.Find(n)?.IsApplicationRoot == true) ?? names.FirstOrDefault();
                if (string.IsNullOrEmpty(frameName)) return null;
            }
            var baseUrl = "/" + frameName + "/" + segment;
            return (baseUrl, baseUrl + "/{Id}");
        }
    }
}
