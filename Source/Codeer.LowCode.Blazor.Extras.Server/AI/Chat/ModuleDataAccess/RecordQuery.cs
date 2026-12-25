using System.ComponentModel;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess
{
    /// <summary>
    /// 条件・並び・集計の指定の形。AI の道具の引数 (説明は AI が読む) と、レコード API の要求の本文の両方に使う。
    /// 本体の条件への変換は <see cref="RecordQueryBuilder"/>。
    /// </summary>
    internal static class RecordQuery
    {
        /// <summary>
        /// 絞り込み条件 1 つ。項目の比較 (Field / Comparison / Value) か、条件のグループ (All = すべて満たす / Any = どれかを満たす) のどちらか。
        /// グループは入れ子にでき、Not で否定する。本体の MultiMatchCondition (AND / OR / NOT の木) にそのまま落ちる。
        /// </summary>
        internal sealed class Filter
        {
            [Description("項目名 (describe_module のフィールド名)。リンク先の項目は「リンクの項目名.項目名」(例: Customer.Name。その先のリンクも Customer.Region.Name)、一覧の行の項目は「一覧の項目名.項目名」(例: Items.Product)。グループ (All / Any) のときは省略。")]
            public string? Field { get; set; }
            [Description("Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual / Like (部分一致) / In / NotIn。省略は Equal。")]
            public string? Comparison { get; set; }
            [Description("比較する値。候補値のある項目はコード (候補値の左側)。日付は yyyy-MM-dd。In / NotIn は配列。")]
            public JsonElement Value { get; set; }
            [Description("すべて満たす条件のグループ (AND)。入れ子にできる。Any と同時には指定しない。")]
            public Filter[]? All { get; set; }
            [Description("どれかを満たす条件のグループ (OR)。入れ子にできる。All と同時には指定しない。")]
            public Filter[]? Any { get; set; }
            [Description("true ならこの条件 (またはグループ) を否定する。")]
            public bool Not { get; set; }
        }

        /// <summary>並び順 1 つ。</summary>
        internal sealed class Sort
        {
            [Description("項目名。")]
            public string Field { get; set; } = string.Empty;
            [Description("true なら降順。")]
            public bool Descending { get; set; }
        }

        /// <summary>aggregate_records / cross_tab のグループ化の項目 (本体の AggregateGroup: 値そのまま、日付は単位でまとめる)。</summary>
        internal sealed class GroupBy
        {
            [Description("項目名。")]
            public string Field { get; set; } = string.Empty;
            [Description("日付・日時の項目をまとめる単位: year / quarter / month / week / day / hour。それ以外の項目では省略。")]
            public string? DateUnit { get; set; }
            [Description("year / quarter のときの年度の開始月 (1〜12)。省略すると設定の既定 (通常 1 = 暦年)。")]
            public int? FiscalYearStartMonth { get; set; }
        }

        /// <summary>集計値 (本体の AggregateMeasure)。</summary>
        internal sealed class Measure
        {
            [Description("count (件数) / countDistinct (値の種類数) / sum / avg / min / max。")]
            public string Function { get; set; } = "count";
            [Description("集計する項目の名前。count では省略。sum / avg は数値項目、min / max は数値・日付・文字でも可。")]
            public string? Field { get; set; }
        }

        /// <summary>集計後の絞り込み (HAVING 相当。本体の AggregateHaving)。</summary>
        internal sealed class Having
        {
            [Description("measures の何番目の値か (0 始まり)。")]
            public int MeasureIndex { get; set; }
            [Description("Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual。")]
            public string? Comparison { get; set; }
            [Description("比較する数値。")]
            public decimal Value { get; set; }
        }

        /// <summary>集計結果の並び (本体の AggregateSort)。</summary>
        internal sealed class AggregateOrder
        {
            [Description("group (グループ化した項目) か measure (集計値)。")]
            public string Target { get; set; } = "group";
            [Description("groupBy または measures の何番目か (0 始まり)。")]
            public int Index { get; set; }
            [Description("true なら降順。")]
            public bool Descending { get; set; }
        }
    }
}
