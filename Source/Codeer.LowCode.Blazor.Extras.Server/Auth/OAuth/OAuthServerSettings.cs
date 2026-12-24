namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// <see cref="OAuthServer"/> (アプリに組み込む OAuth 2.1 の認可サーバー) の設定。appsettings のセクションからそのまま束縛できる。
    /// </summary>
    public class OAuthServerSettings
    {
        /// <summary>アクセストークンで守る口のパス (アプリのルートから。例: "/mcp")。トークンの宛先はこの URL に縛る。</summary>
        public string ResourcePath { get; set; } = "/mcp";

        /// <summary>
        /// クライアントが登録できる戻り先 URL (完全一致)。ここに無い戻り先を持つクライアントは登録できない。
        /// 誰でもクライアントを登録できるので、認可コードの届け先をここで決める。
        /// </summary>
        public string[] RedirectUris { get; set; } = [];

        /// <summary>
        /// 利用者の PC の中に戻る URL (http://localhost / http://127.0.0.1 / http://[::1]。ポートは問わない) を戻り先として認めるか。
        /// PC で動くクライアント (コマンドラインのツールなど) が使う。
        /// </summary>
        public bool AllowLoopbackRedirect { get; set; } = true;

        /// <summary>発行するスコープ。同意画面に出し、アクセストークンに入れる。</summary>
        public string[] Scopes { get; set; } = ["data.read"];

        /// <summary>アクセストークンの寿命 (分)。</summary>
        public int AccessTokenMinutes { get; set; } = 60;

        /// <summary>リフレッシュトークンの寿命 (日)。使うたびに新しいものを返し、そこからこの日数。</summary>
        public int RefreshTokenDays { get; set; } = 30;

        /// <summary>ログイン画面のパス (アプリのルートから)。未ログインの認可要求をここへ送る (戻り先は returnUrl)。</summary>
        public string LoginPath { get; set; } = "/login.html";
    }
}
