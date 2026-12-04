using Codeer.LowCode.Blazor.Json;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    /// <summary>
    /// 「全員」のメンションの通知の宛先。画面の一覧の検索条件 (編集中のレコードの値・CurrentUser.〜 が入る) をサーバーは再現できないので、
    /// 候補を読んだ画面 (RichTextField) が、この編集で「全員」が新しく入ったときだけ、最後に読んだ候補の全員の Id を Submit の ExtendedData に載せる。
    /// サーバーの MentionNotifier は、保存の前の本文に「全員」が無く、保存の後の本文にあるときだけ使う。Id は個別のメンションと同じ規則で確かめる
    /// (画面が送る値なので、書き換えれば候補でない人も入れられる。本文の data-mention-id と同じ強さ)。
    /// </summary>
    public class MentionAllRecipientsData : JsonAbstract
    {
        public MentionAllRecipientsData() : base(typeof(MentionAllRecipientsData).FullName!) { }

        /// <summary>RichTextField のあるモジュール名。</summary>
        public string ModuleName { get; set; } = string.Empty;

        /// <summary>レコードの Id (未保存のレコードは仮 Id。サーバーが保存の結果で採番後の Id に読み替える)。</summary>
        public string RecordId { get; set; } = string.Empty;

        /// <summary>RichTextField の名前。</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>候補の全員の Id。</summary>
        public List<string> Ids { get; set; } = new();
    }
}
