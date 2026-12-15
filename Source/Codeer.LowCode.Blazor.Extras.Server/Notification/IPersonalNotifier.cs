namespace Codeer.LowCode.Blazor.Extras.Server.Notification
{
    /// <summary>
    /// 利用者 1 人に通知を 1 つ送る届け方 (Teams・Slack など、メール以外)。
    /// 実装は Extras には無い (外部アプリへ送る処理は Connectors のシリーズが持つ)。ホストが、名前 → 届け方 の対応表に並べて、使う機能 (メンションの通知の MentionApi) に渡す。
    /// <list type="bullet">
    /// <item>呼ばれるのは、要求の応答を返した後の裏の処理から。要求の HttpContext・DB の接続・ModuleDataIO は無い</item>
    /// <item>1 人につき 1 回呼ばれる。呼ぶ側 (Extras) は再送しない・時間切れも掛けない。待ち直し (外部のサービスの流量の制限など) は、届け方の中で行う</item>
    /// <item>対応表は、呼ばれるたびに同じ届け方を返す (届け方がトークンなどを持ち回るため。ホストの側で持つ)</item>
    /// <item>届け方は並んで呼ばれることがある (通知の要求が重なったとき)</item>
    /// <item>知らない種類 (<see cref="PersonalNotification.Kind"/>) の通知は、送らずに <see cref="PersonalNotifyStatus.Failed"/> で返す (例外にしない。種類は今後増えることがある。ほかの種類の通知を、自分の文面で出さない)</item>
    /// </list>
    /// </summary>
    public interface IPersonalNotifier
    {
        /// <summary>
        /// 通知を 1 つ送る。送れなかったときは、例外ではなく結果の <see cref="PersonalNotifyResult.Status"/> で返す (例外を投げても、呼ぶ側は残りの人への通知を続ける)。
        /// </summary>
        /// <param name="notification">宛先と、通知の元。</param>
        /// <param name="cancellationToken">取り消し。メンションの通知は <see cref="CancellationToken.None"/> を渡す (ホストの停止で止めたい届け方は、ホストが届け方に停止の合図を渡す)。</param>
        Task<PersonalNotifyResult> SendAsync(PersonalNotification notification, CancellationToken cancellationToken);
    }
}
