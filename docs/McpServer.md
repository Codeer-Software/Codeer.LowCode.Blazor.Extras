# MCP サーバー (AI からアプリのデータを読む)

`Codeer.LowCode.Blazor.Extras.Server` の `Mcp` 名前空間と `Auth.OAuth` 名前空間。Claude などの MCP (Model Context Protocol) のクライアントが、
**ログインした人の権限で**アプリのデータを読めるようにする部品。

## 考え方

- AI が使う道具は、AI チャット ([AIChatField](AIChatField.md)) の ModuleDataAccess と同じもの。ログインした人の `ModuleDataIO` を通るので、
  読めるモジュール・行・項目は画面と同じになる (権限の設定を別に持たない)
- MCP のクライアントは Cookie を持てないので、アクセストークンで認証する。トークンを発行する認可サーバーは、アプリ自身が持つ
  (`OAuthServer`)。本人確認は今のログイン画面 (パスワード・外部 IdP・二要素認証) をそのまま使う
- 部品は 2 つで、互いに依存しない: 道具の入口 (`ModuleDataMcpTools`) と認可サーバー (`OAuthServer`)。
  MCP の通信 (Streamable HTTP) は公式の SDK `ModelContextProtocol.AspNetCore` をホストが参照して受け持つ (このパッケージは SDK に依存しない)

## 道具 (ModuleDataMcpTools)

| 道具 | 内容 |
|---|---|
| `list_modules` / `describe_module` | 読めるモジュールの一覧と、モジュールの項目・リンク・一覧 |
| `find_records` / `get_record` | 条件・並び・ページでレコードを読む / 1 件を読む |
| `aggregate_records` / `cross_tab` | 集計・クロス集計 |
| `search_records` | 意味検索 (SemanticSearchField を置いたモジュールがあり、`SemanticSearchService` を渡したとき) |

今は読み取りだけ (保存・削除の道具は無い)。

```csharp
var tools = new ModuleDataMcpTools(
    userId => Task.FromResult(new ModuleDataAccessScope(moduleDataIO, owner, dbAccess)),  //そのユーザーの権限で読む口
    () => designData,
    new ModuleDataAccessOptions());

string instructions = tools.GetInstructions();                    //クライアントへ渡す使い方の説明
IReadOnlyList<AIFunction> functions = tools.CreateTools(userId);  //そのユーザーの権限で動く道具
```

`AIFunction` (Microsoft.Extensions.AI) で返すので、MCP の SDK では `McpServerTool.Create(function)` で道具になる。
1 回の呼び出しで返す行数・文字数と DB の負荷の上限は `ModuleDataAccessOptions` (AI チャットと同じ)。

## 認可サーバー (OAuthServer)

OAuth 2.1 の認可コード + PKCE (S256)。クライアントは秘密を持たない公開クライアントだけ。

| 口 | 内容 |
|---|---|
| `/.well-known/oauth-protected-resource{ResourcePath}` | 守る口のメタデータ (RFC 9728)。トークンなしの要求への 401 の `WWW-Authenticate` がここを指す |
| `/.well-known/oauth-authorization-server` | 認可サーバーのメタデータ (RFC 8414) |
| `/connect/register` | クライアントの登録 (RFC 7591)。認めた戻り先だけを受け付ける |
| `/connect/authorize` | 認可。未ログインならログイン画面へ送り、ログイン済みなら同意画面を出す |
| `/connect/token` | 認可コード / リフレッシュトークン → アクセストークン |

```csharp
builder.Services.AddAuthentication().AddOAuthServer(settings, http => /* LoginAccountStore */);
...
app.MapOAuthServer();
app.MapMcp(settings.ResourcePath).RequireAuthorization(OAuthServer.AuthorizationPolicy);
```

- **クライアントの登録を保存しない**: クライアント ID は、登録の内容 (名前・戻り先) を Data Protection で保護した文字列。DB の表は要らない
- **戻り先**: `RedirectUris` に書いたもの (完全一致) と、`AllowLoopbackRedirect` が true ならこの PC 自身 (`http://localhost` / `127.0.0.1` / `[::1]`。ポートは問わない)。
  それ以外の戻り先のクライアントは登録できない = 知らないサービスが勝手にクライアントになれない。設定から外した戻り先は、登録済みのクライアントでもその時点から使えなくなる
- **同意画面**: クライアントの名前・戻り先・ログイン中のユーザーを見せて、許可 / 拒否を選ばせる
- **トークンの宛先**: アクセストークンは `ResourcePath` の口だけに使える。画面用の API (Cookie) には使えない
- **失効**: ログインアカウント契約の「セッションの印」(`DbColumnSessionStamp`) があれば、トークンにも積んで要求のたびに照合する。
  パスワードの変更・ユーザーの停止で Cookie が失効するのと同じ時点で、発行済みのトークンも使えなくなる。印の列が無いアプリでは照合しないので、発行したトークンを失効させる手段が無い (リフレッシュトークンで更新し続ける限り使える。停止したユーザーも同じ)。MCP の口を出すアプリには印の列を置く
- **鍵**: トークンとクライアント ID は ASP.NET Core の Data Protection で保護する。鍵が失われる (保存先の無い構成での再起動・複数インスタンスで鍵を共有していない) と、
  発行済みのトークンとクライアント ID は無効になり、クライアントは接続し直しになる
- 認可コードは 1 回だけ使える (`IDistributedCache` に控える。複数インスタンスでは共有のキャッシュを登録する)

### 設定 (OAuthServerSettings)

| 項目 | 既定 | 内容 |
|---|---|---|
| `ResourcePath` | `/mcp` | 守る口のパス。クライアントに入力してもらう URL はこのパスまで |
| `RedirectUris` | 空 | クライアントに認める戻り先 (claude.ai のコネクターは `https://claude.ai/api/mcp/auth_callback`) |
| `AllowLoopbackRedirect` | true | この PC 自身への戻り先を認める (Claude Code などの手元で動くクライアント) |
| `Scopes` | `data.read` | 発行するスコープ |
| `AccessTokenMinutes` | 60 | アクセストークンの寿命 |
| `RefreshTokenDays` | 30 | リフレッシュトークンの寿命 |
| `LoginPath` | `/login.html` | 未ログインのときに送るログイン画面 (`returnUrl` に戻り先を付ける) |

## 配置の条件

- クライアントが見る URL (スキーム・ホスト) とアプリが見る URL が一致していること。リバースプロキシの裏では `ForwardedHeaders` を通す
  (メタデータとトークンの宛先がこの URL で決まる)
- claude.ai のコネクターは Anthropic のサーバーからつなぎに来るので、インターネットから届く必要がある。社内ネットワークだけで使うなら、手元で動くクライアント (Claude Code など)
- https が要る
