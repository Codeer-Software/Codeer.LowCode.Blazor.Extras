namespace Codeer.LowCode.Blazor.Extras.Server.Notification
{
    /// <summary>
    /// 届け方 (<see cref="IPersonalNotifier"/>) に渡す、利用者 1 人への通知 1 つ。宛先は、呼ぶ側が確かめ済み (実在・有効)。
    /// 本文 (RichTextField の HTML)・レコードのほかの項目の値は入らない (送った人の名前と、元のレコードの場所だけ)。
    /// </summary>
    public sealed class PersonalNotification
    {
        /// <summary>通知の種類 (<see cref="PersonalNotificationKinds"/>)。メンションは "Mention"。種類は今後増えることがある (届け方は、知らない種類を送らずに Failed で返す)。</summary>
        public required string Kind { get; init; }

        /// <summary>この届け方での宛先 (デザインで指定した宛先の項目の、宛先の人の行の値。前後の空白は除いてある)。Teams なら UPN かオブジェクト ID。</summary>
        public required string RecipientAddress { get; init; }

        /// <summary>宛先の人のユーザー Id。</summary>
        public required string RecipientUserId { get; init; }

        /// <summary>宛先の人の表示名 (通知メールの {MentionRecipient} と同じ。表示名の項目。空ならサブ表示名)。</summary>
        public string RecipientDisplayName { get; init; } = string.Empty;

        /// <summary>通知を起こした人 (メンションなら、保存した人) のユーザー Id。</summary>
        public required string SenderUserId { get; init; }

        /// <summary>通知を起こした人の表示名 (通知メールの {MentionSender} と同じ)。</summary>
        public string SenderDisplayName { get; init; } = string.Empty;

        /// <summary>通知の元のレコードのモジュール (届け方が、開く画面へのリンクを作るのに使う)。</summary>
        public required string ModuleName { get; init; }

        /// <summary>通知の元のレコードの Id。</summary>
        public required string RecordId { get; init; }

        /// <summary>通知の元のフィールド (メンションなら、メンションの入った RichTextField)。</summary>
        public string FieldName { get; init; } = string.Empty;
    }

    /// <summary><see cref="PersonalNotification.Kind"/> の値。</summary>
    public static class PersonalNotificationKinds
    {
        /// <summary>メンション (RichTextField の本文でメンションされた)。</summary>
        public const string Mention = "Mention";
    }

    /// <summary>届け方が返す、通知 1 つの結果。</summary>
    public sealed class PersonalNotifyResult
    {
        public PersonalNotifyStatus Status { get; init; }

        /// <summary>失敗の理由。サーバーのログにだけ出る (画面への応答・監査ログには入らない)。</summary>
        public string Message { get; init; } = string.Empty;
    }

    public enum PersonalNotifyStatus
    {
        /// <summary>外部のサービスが受け付けた。</summary>
        Sent,

        /// <summary>送れなかった。</summary>
        Failed,

        /// <summary>送ったが応答を受け取れなかった (受け付けられたかは分からない)。</summary>
        Unknown,
    }
}
