# 認可サーバー (外部のプログラムにアクセストークンを発行する)

`Codeer.LowCode.Blazor.Extras.Server` の `Auth.OAuth` 名前空間。Cookie を持てない外部のプログラム (MCP のクライアント・ほかのシステムとの連携) が、
**アプリのユーザーの権限で**アプリの口を呼ぶためのアクセストークンを発行する、アプリに組み込む OAuth 2.1 の認可サーバー (`OAuthServer`)。

- 本人確認は今のログイン画面 (パスワード・外部 IdP・二要素認証) をそのまま使う
- 要求はアプリのユーザーとして動く。モジュール・行・項目の権限は画面と同じで、スコープはその上の「このプログラムに何をさせるか」の上限
- DB の表は要らない。トークンと、自分で登録したクライアントの登録内容は、ASP.NET Core の Data Protection で保護した文字列として相手が持つ。使用済みと失効の記録だけを `IDistributedCache` に置く

## 結線

```csharp
var oauth = builder.Configuration.GetSection("OAuthServer").Get<OAuthServerSettings>() ?? new();
var serviceAccounts = builder.Configuration.GetSection("ServiceAccounts").Get<ServiceAccount[]>() ?? [];

builder.Services.AddDistributedMemoryCache();   //複数インスタンスなら共有のキャッシュ
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(/* ... */)
    .AddOAuthServer(oauth,
        [
            new OAuthResource("/mcp", [OAuthScopes.DataRead]),
            new OAuthResource("/api/v1", [OAuthScopes.DataRead, OAuthScopes.DataWrite]),
        ],
        http => LoginAccountStore.Create(designData, dbAccessor),   //Cookie の OnValidatePrincipal に渡しているものと同じ
        serviceAccounts,
        http => ApiClientStore.Create(designData, dbAccessor));     //画面で登録したプログラム
...
app.UseAuthentication();
app.UseAuthorization();
app.MapOAuthServer();
app.MapGet("/api/v1/records", /* ... */).RequireAuthorization(OAuthServer.ReadPolicy);
app.MapPost("/api/v1/records", /* ... */).RequireAuthorization(OAuthServer.WritePolicy);
```

- コントローラなら `[Authorize(OAuthServer.ReadPolicy)]` / `[Authorize(OAuthServer.WritePolicy)]`
- ポリシーは `OAuthResource` のパスの下の口にだけ付ける。どの `OAuthResource` にも入らない口では、正しいトークンでも 401 になる
- 既定の認証スキームは Cookie のまま。アクセストークンでは画面用の API に入れない
- 口の中では、ログインした人は Cookie と同じに `LoginPrincipal.GetUserId(HttpContext.User)`、呼んだクライアントは `OAuthServer.GetClient(HttpContext.User)` で取れる (監査に残す)。
  画面か設定で登録したクライアントはクライアント ID、自分で登録したクライアントは名乗った名前と、許可のときに使った戻り先のホスト (`Claude (claude.ai)`)

## 出す口

| 口 | 内容 |
|---|---|
| `/connect/authorize` | 認可。未ログインならログイン画面へ送り、ログイン済みなら同意画面を出す |
| `/connect/token` | 認可コード・リフレッシュトークン・client_credentials → アクセストークン |
| `/connect/revoke` | 失効 (RFC 7009) |
| `/connect/register` | クライアントの登録 (RFC 7591)。`RedirectUris` が空で `AllowLoopbackRedirect` も false なら出さない |
| `/.well-known/oauth-authorization-server` | 認可サーバーのメタデータ (RFC 8414) |
| `/.well-known/oauth-protected-resource{Path}` | 守る口ごとのメタデータ (RFC 9728)。守る口が 1 つなら `{Path}` なしでも出す |

## 守る口とスコープ

| スコープ | 定数 | ポリシー | 同意画面の文 |
|---|---|---|---|
| `data.read` | `OAuthScopes.DataRead` | `OAuthServer.ReadPolicy` | データを読む |
| `data.write` | `OAuthScopes.DataWrite` | `OAuthServer.WritePolicy` | データを追加・変更・削除する |

- **宛先** (RFC 8707): 要求の `resource` で口の URL を 1 つ指定すると、その口だけのトークンになる。指定が無ければ全部の口。知らない URL・複数の指定は `invalid_target`。
  トークンの要求の `resource` は、認可された口の中から絞ることだけができる
- **効くスコープ** = トークンのスコープ ∩ その口のスコープ (画面で登録したプログラムなら ∩ 「書き込みを許す」の範囲、設定で登録したクライアントなら ∩ その `Scopes`)。要求のたびに計算する。`data.write` は `data.read` を含まない。レコード API の更新と upsert は今の内容と比べるので、`data.write` に加えて `data.read` も要る (追加・削除・添付のアップロードは `data.write` だけ。版を書いた削除は `data.read` も要る)
- 要求のスコープのうち、出せるものだけを出す (実際に出したものは応答の `scope`)。1 つも出せなければ `invalid_scope`。指定が無ければ出せるもの全部
- トークンは `Authorization: Bearer` ヘッダーだけで受ける (URL・本文では受けない)

| 応答 | `WWW-Authenticate` |
|---|---|
| トークンなし 401 | `Bearer resource_metadata="..."` |
| 無効なトークン 401 (期限切れ・失効・宛先違い・使えなくなったクライアント) | `Bearer error="invalid_token", resource_metadata="..."` |
| スコープ不足 403 | `Bearer error="insufficient_scope", scope="data.write", resource_metadata="..."` |

## クライアントの登録のしかた

| | 自分で登録 (`/connect/register`) | アプリの画面で登録 (ApiClientField) | 設定で登録 (`Clients`) |
|---|---|---|---|
| 使う場面 | 利用者が選んで使う MCP のクライアント (claude.ai・Claude Code など) | 人がログインしない連携。夜間のバッチ・ほかの業務システム | 鍵で認証する連携・ログインを使う自社の Web アプリ |
| 登録する人 | クライアント自身 | アプリの管理者 (再起動は要らない) | サーバーの設定を持つ人 |
| 動く人 | ログインして許可した人 | 登録で選んだユーザー (client_credentials) | サービスアカウントのユーザー (client_credentials) か、ログインして許可した人 |
| 認証 | 無し (公開クライアント。PKCE で守る) | 秘密 | 鍵 (private_key_jwt) か秘密 |
| 認める範囲 | `RedirectUris` と `AllowLoopbackRedirect` で戻り先を決める | 登録の「書き込みを許す」 | クライアントごとに `Scopes`・`RedirectUris` |
| やめさせる | 戻り先を `RedirectUris` から外す (その戻り先で許可したトークンもその時点で使えなくなる。クライアントがほかの戻り先を登録していても同じ) | 登録を無効にするか削除する (発行済みのトークンもその時点で使えなくなる) | 設定から消す (同じ。戻り先だけを消せば、その戻り先で許可したトークン) |

どの登録のしかたでも、レコード API と MCP の両方の口に使える。

自分で登録するクライアントは誰でも作れるので、認可コードの届け先を戻り先の設定で決める。同意画面には名乗った名前と戻り先のホストを両方出す。

## アプリの画面で登録する

### 準備 (アプリを作る人が一度だけ)

1. デザイナの **Tools > API クライアントのセットアップ** で、登録のモジュールと表を作る
   (CLI は `api-client-setup`。[ApiClientField](../Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/ApiClientFieldDesign.md)を置いたモジュールができる)
2. 登録できる人を決める。登録のモジュールの UserWriteCondition を、管理者だけが満たす条件にする。閲覧 (UserReadCondition) も同じ条件に絞る (登録の内容 = 連携の名前・動くユーザー・クライアント ID を、一般の利用者に見せない)。セットアップで管理者を表す項目を指定したときは、両方に入っている。
   **このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れる**
3. `AddOAuthServer` に `ApiClientStore` を渡し ([結線](#結線))、使う口 (レコード API・MCP) を有効にする

### プログラムを 1 つ足す (管理者)

1. その連携だけに使うユーザーを作り、要る権限だけを付ける。**管理者のユーザーを選ばない** (秘密が漏れると、API からこの登録も書き換えられる)
2. 登録の画面で新規作成し、名前・動くユーザー・書き込みを許すかを入れて「ID と秘密を発行」を押す
3. 1 回だけ表示される トークンの URL・クライアント ID・秘密 を、つなぐ側に渡す

つなぐ側は [サーバー間連携](#サーバー間連携-client_credentials) の手順でトークンを取り、`Authorization: Bearer` を付けて口を呼ぶ。

### 止める・入れ替える

- 「有効」をオフにするか登録を削除すると、発行済みのアクセストークンも次の要求から使えない。動くユーザーを替えたときも同じ (新しいユーザーで取り直す)
- 「秘密を作り直す」は ID を変えずに秘密だけを替える。前の秘密と、それで取ったアクセストークンはすぐ使えなくなる
- 相手を止めずに入れ替えるなら、同じユーザーでもう 1 件登録し、相手を切り替えてから古い方を止める

秘密は 32 バイトの乱数で、画面が作る。サーバーへ送り、表に残すのは SHA-256 のハッシュだけ。登録の表は SQL のデータソースに置く。
登録は要求のたびに読む (ID での 1 行の読み出し)。

## 設定 (OAuthServerSettings)

| 項目 | 既定 | 内容 |
|---|---|---|
| `RedirectUris` | 空 | 自分で登録するクライアントに認める戻り先 (完全一致)。claude.ai のコネクターは `https://claude.ai/api/mcp/auth_callback`。戻り先をいくつもまとめて登録するクライアントは、認める分だけが登録される (1 つも無ければ登録できない) |
| `AllowLoopbackRedirect` | true | 自分で登録するクライアントに、利用者の PC の中への戻り先 (`http://localhost` / `127.0.0.1` / `[::1]`。ポートは問わない) を認める |
| `AccessTokenMinutes` | 60 | アクセストークンの寿命 |
| `RefreshTokenDays` | 30 | リフレッシュトークンの寿命。使うたびに新しいものを返し、そこからこの日数 |
| `LoginPath` | `/login.html` | 未ログインのときに送るログイン画面 (`returnUrl` に戻り先を付ける) |
| `Clients` | 空 | 設定で登録するクライアント |

### Clients (OAuthClientSettings)

| 項目 | 内容 |
|---|---|
| `ClientId` | クライアント ID (空白と `:` を除く半角) |
| `Name` | 同意画面に出す名前。空なら `ClientId` |
| `Scopes` | 渡せるスコープの上限 (必須) |
| `ServiceAccount` | サービスアカウントの名前 (`ServiceAccounts` の `Name`。ジョブと同じもの)。書くと client_credentials を使える |
| `RedirectUris` | 戻り先 (完全一致。https か、PC の中への http)。書くと認可コードの流れを使える |
| `PublicKeys` | 公開鍵 (PEM。証明書でもよい)。RSA 2048 ビット以上か ECDSA の P-256 / P-384 / P-521 |
| `Secrets` | 秘密 (32 文字以上) |

`ServiceAccount` か `RedirectUris`、`PublicKeys` か `Secrets` の、それぞれ少なくとも一方が要る。設定の誤りは起動時に例外になる。

```json
"ServiceAccounts": [ { "Name": "billing", "User": "billing-batch" } ],
"OAuthServer": {
  "RedirectUris": [ "https://claude.ai/api/mcp/auth_callback" ],
  "Clients": [
    {
      "ClientId": "billing-system",
      "Name": "請求システム",
      "Scopes": [ "data.read", "data.write" ],
      "ServiceAccount": "billing",
      "PublicKeys": [ "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----" ]
    }
  ]
}
```

サービスアカウントのユーザーには、その連携に要る権限だけを付ける。

## 鍵と秘密

鍵 (`PublicKeys`) を勧める。アプリの側には公開鍵しか置かないので、設定が漏れてもクライアントになりすませない。

```bash
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out client-private.pem   # クライアントの側だけに置く
openssl pkey -in client-private.pem -pubout -out client-public.pem                     # PublicKeys に書く
```

秘密 (`Secrets`) を使うなら `openssl rand -hex 32` で作る。**`appsettings.json` に直接書かず**、開発中は user-secrets、本番は環境変数か Key Vault などに置く。

```bash
dotnet user-secrets set "OAuthServer:Clients:0:Secrets:0" "<秘密>"
# 環境変数なら OAuthServer__Clients__0__Secrets__0
```

どちらも配列なので、入れ替えるときは新旧を並べて書き、クライアントを新しい方へ替えてから古い方を消す。

## サーバー間連携 (client_credentials)

秘密で認証する場合 (`-u` = client_secret_basic。本文に `client_id` と `client_secret` を書く client_secret_post でもよい):

```bash
curl -u "$CLIENT_ID:$CLIENT_SECRET" \
  -d grant_type=client_credentials -d scope=data.read \
  --data-urlencode "resource=https://app.example.com/api/v1" \
  https://app.example.com/connect/token
```

鍵で認証する場合 (private_key_jwt)。`$ASSERTION` は秘密鍵で署名した JWT:

```bash
curl -d grant_type=client_credentials -d scope=data.read \
  -d client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer \
  --data-urlencode "client_assertion=$ASSERTION" \
  https://app.example.com/connect/token
```

| JWT の項目 | 値 |
|---|---|
| `alg` | RS256 / 384 / 512・PS256 / 384 / 512・ES256 / 384 / 512 |
| `iss`・`sub` | クライアント ID |
| `aud` | 認可サーバーの URL (`https://app.example.com/`) かトークンの口の URL の、どちらか 1 つ |
| `exp` | 10 分以内 |
| `jti` | 要求ごとに違う値。同じ値は 1 回しか使えない |

返るのはアクセストークンだけ (リフレッシュトークンは無い。切れたら取り直す)。動くユーザーが見つからない・停止中なら `invalid_grant`。

## 更新と失効

- リフレッシュトークンは使うたびに新しいものに替わる。使い済みのものがもう一度来たら、盗まれたとみなして、その認可から続くトークンを全部使えなくする。
  応答を受け取れなかったクライアントのやり直しのため、最初に使ってから 30 秒以内の再使用は通す (やり直しで返すものは最初に返したものと同じ続き番号を持ち、
  片方を使ってから 30 秒を過ぎてもう片方が来たら、これも再使用とみなす)。認可コードの再使用も同じ (こちらは猶予なし)
- `/connect/revoke` は、アクセストークン・リフレッシュトークンのどちらを渡しても、その認可から続くトークンを全部使えなくする。
  画面か設定で登録したクライアントは、ここでも認証が要る。ほかのクライアントのトークンは無効にしない (応答は 200)
- ログインアカウント契約の「セッションの印」(`DbColumnSessionStamp`) があれば、トークンにも積んで要求のたびに照合する。
  パスワードの変更・ユーザーの停止で Cookie が失効するのと同じ時点で、発行済みのトークンも使えなくなる。
  印の列が無いアプリでは照合しないので、ユーザーを停止しても、発行済みのトークンは残る。トークンを発行するアプリには印の列を置く

## 配置の条件

- **https** が要る。発行者とトークンの宛先はリクエストの URL から作るので、クライアントが見る URL とアプリが見る URL を一致させる。
  リバースプロキシの裏では `ForwardedHeaders` を通し、`AllowedHosts` に公開するホスト名を書く (既定の `*` は、要求に書かれたどのホスト名でも受ける)
- **Data Protection の鍵**を消えない所に保存する。鍵が失われると、発行済みのトークンと、自分で登録したクライアントの ID が無効になり、クライアントはつなぎ直しになる
- **`IDistributedCache` の登録が要る** (無ければ `MapOAuthServer` で例外)。読み書きに失敗した要求は通さない
- `AddDistributedMemoryCache` はプロセスのメモリなので、**再起動で失効と使用済みの記録が消える** = 失効させたトークンが、寿命が切れるまでまた使えるようになる。
  `/connect/revoke` での失効を再起動の後も効かせるなら、1 台でも共有のキャッシュ (Redis・SQL Server など) を使う。セッションの印での失効は DB にあるので、再起動しても効く
- **複数インスタンス**では、共有のキャッシュと、全インスタンスで同じ Data Protection の鍵 (`PersistKeysTo...` と同じ `SetApplicationName`) の両方が要る。
  `IDistributedCache` には「無ければ書く」を 1 回で行う操作が無いので、同じ認可コード・同じ `jti` が別のインスタンスにまったく同時に届いたときは、両方通ることがある
