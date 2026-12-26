using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.DesignLogic.Refactor;
using Codeer.LowCode.Blazor.Extras.Components;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designs
{
    /// <summary>
    /// アプリの説明を、ブラウザを操作する AI に渡す部品。モジュールの一覧・項目の意味・入れられる値・データの JSON の見本を、
    /// ページの中の JavaScript (window.appMetadata) で返す。ボタンを押すと、同じ内容をクリップボードに書く (AI のチャットに貼る)。
    /// ページフレームのヘッダーやサイドバーに使うモジュールに 1 つ置けば、どの画面でも使える。値を持たないフィールド。
    /// </summary>
    [ToolboxIcon(PackIconMaterialKind = "RobotOutline")]
    [Designer(DisplayName = "$AppMetadataField")]
    [IgnoreBaseProperties(nameof(IgnoreModification), nameof(OnValidateInput))]
    public class AppMetadataFieldDesign() : FieldDesignBase(typeof(AppMetadataFieldDesign).FullName!)
    {
        /// <summary>デザインチェック指摘の番号。DesignCheckCode.Create で発行クラス名と結合して "クラス名:番号" になる。番号は固定 (追加は末尾・欠番は再利用しない)。</summary>
        private const int CodeGuideResourceNotFound = 1;

        /// <summary>リソースのファイルがあるか (デザイナが入れる。入っていなければ確かめない)。</summary>
        internal static Func<string, bool>? ResourceExists { get; set; }

        /// <summary>ボタンを出す。false なら画面には何も出ず、ページの中の JavaScript だけが使える。</summary>
        [Designer(Index = 1, DisplayName = "$AppMetadataShowButton")]
        public bool ShowButton { get; set; } = true;

        //文字とアイコンは書いたとおりに出す (空なら出さない)。既定はアイコンだけ

        /// <summary>ボタンの文字。空なら文字を出さない。</summary>
        [Designer(Index = 2, DisplayName = "$AppMetadataText")]
        public string Text { get; set; } = string.Empty;

        /// <summary>ボタンのアイコン。空ならアイコンを出さない。</summary>
        [Designer(Index = 3, CandidateType = CandidateType.Icon, DisplayName = "$AppMetadataIcon")]
        public string Icon { get; set; } = "bi bi-robot";

        /// <summary>ボタンの色と形 (本体のボタンと同じ)。</summary>
        [Designer(Index = 4, DisplayName = "$AppMetadataVariant")]
        public ButtonVariant Variant { get; set; } = ButtonVariant.OutlineSecondary;

        /// <summary>業務の説明 (Resources の Markdown のファイル)。説明の先頭にそのまま載る。</summary>
        [Designer(Index = 5, CandidateType = CandidateType.Resource, DisplayName = "$AppMetadataGuideResource")]
        public string GuideResource { get; set; } = string.Empty;

        /// <summary>一覧に出すモジュール。空なら、利用者が使えるモジュールの全部。</summary>
        [Designer(Index = 6, DisplayName = "$AppMetadataModuleNames")]
        public List<string> ModuleNames { get; set; } = [];

        public override string GetWebComponentTypeFullName() => typeof(AppMetadataFieldComponent).FullName!;

        public override string GetSearchWebComponentTypeFullName() => string.Empty;

        public override string GetSearchControlTypeFullName() => string.Empty;

        public override FieldBase CreateField() => new AppMetadataField(this);

        public override FieldDataBase? CreateData() => null;

        public override List<DesignCheckInfo> CheckDesign(DesignCheckContext context)
        {
            var result = new List<DesignCheckInfo>();
            context.CheckFieldName(Name).AddTo(result);
            foreach (var name in ModuleNames.Distinct()) context.CheckFieldModuleExistence(Name, nameof(ModuleNames), name).AddTo(result);
            if (!string.IsNullOrEmpty(GuideResource) && ResourceExists?.Invoke(GuideResource) == false)
            {
                result.Add(new FieldDesignCheckInfo
                {
                    Code = DesignCheckCode.Create(typeof(AppMetadataFieldDesign), CodeGuideResourceNotFound),
                    Location = new() { Module = context.OwnerModule, Field = Name, Member = nameof(GuideResource) },
                    Message = string.Format(Properties.Resources.AppMetadataCheck_GuideResourceNotFound, GuideResource)
                });
            }
            return result;
        }

        public override RenameResult ChangeName(RenameContext context)
        {
            var builder = context.Builder(base.ChangeName(context));
            for (var i = 0; i < ModuleNames.Count; i++)
            {
                var index = i;
                builder.AddModule(ModuleNames[index], x => ModuleNames[index] = x);
            }
            return builder.Build();
        }
    }
}
