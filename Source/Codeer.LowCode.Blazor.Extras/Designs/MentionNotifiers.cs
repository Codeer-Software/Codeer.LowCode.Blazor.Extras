using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designs
{
    /// <summary>
    /// メンションの通知の、メール以外の届け方 1 つ (Teams など)。送る処理は Extras には無く、ホストが届け方の対応表 (サーバーの MentionApi に渡す、名前 → 届け方) に並べる。
    /// </summary>
    public class MentionNotifierSetting
    {
        /// <summary>届け方の名前。ホストの対応表が受ける名前 (例 Teams)。MailField の MailInfraName と同じ考え。前後の空白は除いて使う。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>この届け方での宛先の項目 (候補の一覧が読むモジュールのフィールド名)。Teams なら UPN かオブジェクト ID を入れた項目。</summary>
        public string AddressField { get; set; } = string.Empty;
    }

    /// <summary>メンションの通知の、メール以外の届け方の並び (デザイナのカスタムプロパティ編集用ラッパー)。</summary>
    public class MentionNotifiers : ICurrentSettingsText
    {
        public List<MentionNotifierSetting> Items { get; set; } = [];

        public string GetCurrentSettings()
            => string.Join(", ", Items.Select(e => e.Name?.Trim()).Where(e => !string.IsNullOrEmpty(e)));
    }
}
