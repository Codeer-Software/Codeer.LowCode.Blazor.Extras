using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Components;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designs
{
    /// <summary>
    /// 置いた画面 (モジュール) のデータを JSON で出し入れする部品。
    /// コピーはクリップボードへ。貼り付けは、今の JSON が入ったダイアログの入力欄で (読む・書き換える・貼り付ける)。人も、ブラウザを操作する AI も、同じボタンを使う。
    /// スキーマは、この画面の JSON の書き方 (項目・候補値・見本) を 1 つのファイルでダウンロードする。
    /// JSON の形はモジュールのデータ (ModuleData) そのまま。入れた内容は画面に反映するだけで、保存は通常の保存で行う。
    /// 置くだけで使える (既定はコピーと貼り付けの 2 つのアイコンだけのボタン)。出すボタン・文字・アイコン・色は設定で変えられる。値を持たないフィールド。
    /// </summary>
    [ToolboxIcon(PackIconMaterialKind = "CodeJson")]
    [Designer(DisplayName = "$JsonTransferField")]
    [IgnoreBaseProperties(nameof(FieldDesignBase.IgnoreModification), nameof(FieldDesignBase.OnValidateInput))]
    public class JsonTransferFieldDesign() : FieldDesignBase(typeof(JsonTransferFieldDesign).FullName!)
    {
        /// <summary>出すボタン。既定はコピーと貼り付け。</summary>
        [Designer(Index = 1, DisplayName = "$JsonTransferAction")]
        public JsonTransferAction Action { get; set; } = JsonTransferAction.Both;

        //文字とアイコンは書いたとおりに出す (空なら出さない = アイコンだけ・文字だけのボタンにできる)。既定はアイコンだけ

        /// <summary>コピーのボタンの文字。空なら文字を出さない。</summary>
        [Designer(Index = 2, DisplayName = "$JsonTransferCopyText")]
        public string CopyText { get; set; } = string.Empty;

        /// <summary>コピーのボタンのアイコン。空ならアイコンを出さない。</summary>
        [Designer(Index = 3, CandidateType = CandidateType.Icon, DisplayName = "$JsonTransferCopyIcon")]
        public string CopyIcon { get; set; } = "bi bi-clipboard";

        /// <summary>貼り付けのボタンの文字。空なら文字を出さない。</summary>
        [Designer(Index = 4, DisplayName = "$JsonTransferPasteText")]
        public string PasteText { get; set; } = string.Empty;

        /// <summary>貼り付けのボタンのアイコン。空ならアイコンを出さない。</summary>
        [Designer(Index = 5, CandidateType = CandidateType.Icon, DisplayName = "$JsonTransferPasteIcon")]
        public string PasteIcon { get; set; } = "bi bi-clipboard-check";

        /// <summary>スキーマのボタンの文字。空なら文字を出さない。</summary>
        [Designer(Index = 6, DisplayName = "$JsonTransferSchemaText")]
        public string SchemaText { get; set; } = string.Empty;

        /// <summary>スキーマのボタンのアイコン。空ならアイコンを出さない。</summary>
        [Designer(Index = 7, CandidateType = CandidateType.Icon, DisplayName = "$JsonTransferSchemaIcon")]
        public string SchemaIcon { get; set; } = "bi bi-file-earmark-code";

        /// <summary>ボタンの色と形 (本体のボタンと同じ)。出すボタンの全部に当たる。</summary>
        [Designer(Index = 8, DisplayName = "$JsonTransferVariant")]
        public ButtonVariant Variant { get; set; } = ButtonVariant.OutlineSecondary;

        public override string GetWebComponentTypeFullName() => typeof(JsonTransferFieldComponent).FullName!;

        public override string GetSearchWebComponentTypeFullName() => string.Empty;

        public override string GetSearchControlTypeFullName() => string.Empty;

        public override FieldBase CreateField() => new JsonTransferField(this);

        public override FieldDataBase? CreateData() => null;

        public override List<DesignCheckInfo> CheckDesign(DesignCheckContext context)
        {
            var result = new List<DesignCheckInfo>();
            context.CheckFieldName(Name).AddTo(result);
            return result;
        }
    }

    /// <summary>JSON 入出力のフィールドが出すボタン。</summary>
    public enum JsonTransferAction
    {
        [Designer(DisplayName = "$JsonTransferAction_Both")] Both,
        [Designer(DisplayName = "$JsonTransferAction_Copy")] Copy,
        [Designer(DisplayName = "$JsonTransferAction_Paste")] Paste,
        [Designer(DisplayName = "$JsonTransferAction_Schema")] Schema,
        [Designer(DisplayName = "$JsonTransferAction_All")] All,
    }
}
