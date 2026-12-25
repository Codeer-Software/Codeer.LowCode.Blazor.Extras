namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// <see cref="OAuthServer"/> (アプリに組み込む OAuth 2.1 の認可サーバー) の設定。appsettings のセクションからそのまま束縛できる。
    /// </summary>
    public class OAuthServerSettings
    {
        /// <summary>
        /// 自分で登録するクライアント (MCP のクライアントなど) が登録できる戻り先 URL (完全一致)。ここに無い戻り先を持つクライアントは登録できない。
        /// 誰でもクライアントを登録できるので、認可コードの届け先をここで決める。<see cref="Clients"/> に書いたクライアントの戻り先はそちらに書く。
        /// </summary>
        public string[] RedirectUris { get; set; } = [];

        /// <summary>
        /// 自分で登録するクライアントに、利用者の PC の中に戻る URL (http://localhost / http://127.0.0.1 / http://[::1]。ポートは問わない) を戻り先として認めるか。
        /// PC で動くクライアント (コマンドラインのツールなど) が使う。
        /// </summary>
        public bool AllowLoopbackRedirect { get; set; } = true;

        /// <summary>アクセストークンの寿命 (分)。</summary>
        public int AccessTokenMinutes { get; set; } = 60;

        /// <summary>リフレッシュトークンの寿命 (日)。使うたびに新しいものを返し、そこからこの日数。</summary>
        public int RefreshTokenDays { get; set; } = 30;

        /// <summary>ログイン画面のパス (アプリのルートから)。未ログインの認可要求をここへ送る (戻り先は returnUrl)。</summary>
        public string LoginPath { get; set; } = "/login.html";

        /// <summary>前もって登録するクライアント (サーバー間連携・秘密を持てる Web アプリ)。ここから消すと、発行済みのトークンも使えなくなる。</summary>
        public OAuthClientSettings[] Clients { get; set; } = [];
    }

    /// <summary>
    /// 前もって登録するクライアントの 1 つ分。鍵 (<see cref="PublicKeys"/>) か秘密 (<see cref="Secrets"/>) で認証する。
    /// 人のいない連携は <see cref="ServiceAccount"/>、人がログインして許可する Web アプリは <see cref="RedirectUris"/> を書く (両方でもよい)。
    /// </summary>
    public class OAuthClientSettings
    {
        /// <summary>クライアント ID。空白と : を除く半角の文字。</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>同意画面に出す名前。空ならクライアント ID。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>このクライアントに渡せるスコープの上限。</summary>
        public string[] Scopes { get; set; } = [];

        /// <summary>
        /// サービスアカウントの名前 (appsettings の ServiceAccounts の Name)。書くと client_credentials でトークンを取れて、そのユーザーの権限で動く。
        /// </summary>
        public string ServiceAccount { get; set; } = string.Empty;

        /// <summary>戻り先 URL (完全一致)。書くと、人がログインして許可する認可コードの流れ (PKCE は必須) を使える。</summary>
        public string[] RedirectUris { get; set; } = [];

        /// <summary>
        /// クライアントの公開鍵 (PEM)。クライアントは対になる秘密鍵で署名した JWT で認証する (private_key_jwt)。RSA 2048 ビット以上か ECDSA の P-256 / P-384 / P-521。
        /// 入れ替えの間は新旧を並べて書ける。
        /// </summary>
        public string[] PublicKeys { get; set; } = [];

        /// <summary>
        /// クライアントの秘密 (32 文字以上。client_secret_basic / client_secret_post)。入れ替えの間は新旧を並べて書ける。
        /// appsettings.json には書かず、user-secrets・環境変数・Key Vault に置く。
        /// </summary>
        public string[] Secrets { get; set; } = [];
    }
}
