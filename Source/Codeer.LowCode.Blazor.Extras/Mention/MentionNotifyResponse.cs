namespace Codeer.LowCode.Blazor.Extras.Mention
{
    /// <summary>メンションの通知の応答。</summary>
    public class MentionNotifyResponse
    {
        /// <summary>
        /// 受け付けた通知メールの数 (宛先を確かめて、送ることにした数)。
        /// サーバーは応答を返した後に送るので、送れた数ではない (送れなかったメールはサーバーのログとメールの送信履歴に残る)。
        /// </summary>
        public int AcceptedCount { get; set; }

        /// <summary>
        /// 受け付けた、メール以外の届け方 (Teams など) の通知の数 (宛先を確かめて、送ることにした数。届け方が 2 つあれば、届け方ごとの人数の合計)。
        /// メールと同じく、送れた数ではない (送れなかった通知はサーバーのログに残る)。
        /// </summary>
        public int NotifierAcceptedCount { get; set; }
    }
}
