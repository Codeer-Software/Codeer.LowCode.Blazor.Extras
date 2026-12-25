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
    /// 人はコピー・貼り付けのボタン (コピーはクリップボードへ・貼り付けはダイアログの入力欄へ) で、ブラウザを操作するプログラムはページの中の JavaScript の口 (window.jsonTransfer) で使う。
    /// JSON の形はモジュールのデータ (ModuleData) そのまま。入れた内容は画面に反映するだけで、保存は通常の保存で行う。
    /// 置くだけで使える (既定はコピーと貼り付けの 2 つのアイコンだけのボタン)。出すボタン・文字・アイコン・色は設定で変えられる。値を持たないフィールド。
    /// ページの中の JavaScript の口は、ボタンの動作によらず取り出す・入れるの両方を出す。
    /// </summary>
    [ToolboxIcon(PackIconMaterialKind = "CodeJson")]
    [Designer(DisplayName = "$JsonTransferField")]
    [IgnoreBaseProperties(nameof(FieldDesignBase.IgnoreModification), nameof(FieldDesignBase.OnValidateInput))]
    public class JsonTransferFieldDesign() : FieldDesignBase(typeof(JsonTransferFieldDesign).FullName!)
    {
        /// <summary>出すボタン。既定はコピーと貼り付けの両方。</summary>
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

        /// <summary>ボタンの色と形 (本体のボタンと同じ)。ボタンが 2 つのときは両方に当たる。</summary>
        [Designer(Index = 6, DisplayName = "$JsonTransferVariant")]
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
    }
}
