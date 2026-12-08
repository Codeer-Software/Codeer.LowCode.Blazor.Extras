namespace Codeer.LowCode.Blazor.Extras.Mention
{
    /// <summary>メンションの通知が共通の API (ExtrasTransport / Extras.Server の MentionApi) で使う機能名と操作名。</summary>
    public static class MentionApiNames
    {
        public const string Feature = "Mention";

        /// <summary>保存で増えたメンションの人へ通知メールを送る。要求 MentionNotifyRequest、応答 MentionNotifyResponse。</summary>
        public const string Notify = "Notify";
    }
}
