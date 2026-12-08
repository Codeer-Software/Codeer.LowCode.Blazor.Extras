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
    }
}
