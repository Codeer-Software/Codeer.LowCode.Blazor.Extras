namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>アクセストークンのスコープ (その口でできること)。どのデータを読み書きできるかは、いつもどおりユーザーの権限で決まる。</summary>
    public static class OAuthScopes
    {
        /// <summary>データを読む。</summary>
        public const string DataRead = "data.read";

        /// <summary>データを追加・変更・削除する。読むこと (<see cref="DataRead"/>) は含まない。レコード API の更新と upsert (と、版を書いた削除) は今の内容と比べるので、<see cref="DataRead"/> も要る。</summary>
        public const string DataWrite = "data.write";
    }
}
