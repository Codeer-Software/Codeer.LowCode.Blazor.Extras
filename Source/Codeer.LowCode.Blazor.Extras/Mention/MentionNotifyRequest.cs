namespace Codeer.LowCode.Blazor.Extras.Mention
{
    /// <summary>
    /// メンションの通知の要求。保存が成功した後に、画面の RichTextField が送る (保存の要求とは別)。
    /// どれも画面が送る値なので、サーバー (MentionApi) が確かめてから使う: 増えた人は、DB にある今の本文に入っている Id だけ。
    /// 「全員」の宛先は、DB にある今の本文に「全員」が入っているときだけ。
    /// </summary>
    public class MentionNotifyRequest
    {
        /// <summary>RichTextField のあるモジュール名。</summary>
        public string ModuleName { get; set; } = string.Empty;

        /// <summary>保存したレコードの Id。</summary>
        public string RecordId { get; set; } = string.Empty;

        /// <summary>RichTextField の名前。</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>この保存で増えたメンションの人の Id。</summary>
        public List<string> Ids { get; set; } = new();

        /// <summary>
        /// この保存で「全員」が新しく入ったときの宛先 (画面が最後に読んだ候補の全員の Id)。入っていなければ空。
        /// 画面の一覧の検索条件 (編集中のレコードの値・CurrentUser.〜 が入る) をサーバーは再現できないので、候補を読んだ画面が伝える。
        /// </summary>
        public List<string> AllIds { get; set; } = new();
    }
}
