# MCP サーバー (AI からアプリのデータを読み書きする)

`Codeer.LowCode.Blazor.Extras.Server` の `Mcp` 名前空間。Claude などの MCP (Model Context Protocol) のクライアントが、
**ログインした人の権限で**アプリのデータを読み書きできるようにする部品。

## 考え方

- AI が使う道具は、AI チャット ([AIChatField](AIChatField.md)) の ModuleDataAccess と同じもの。ログインした人の `ModuleDataIO` を通るので、
  読める・書けるモジュール・行・項目は画面と同じになる (権限の設定を別に持たない)
- 書く道具の形・検査・楽観ロックは [レコード API](RestApi.md) と同じ
- MCP のクライアントは Cookie を持てないので、アクセストークンで認証する。トークンを発行する認可サーバーは、アプリ自身が持つ
  (`OAuthServer`)。本人確認は今のログイン画面 (パスワード・外部 IdP・二要素認証) をそのまま使う
- 部品は 2 つ: 道具の入口 (`ModuleDataMcpTools`) と[認可サーバー](OAuthServer.md) (`OAuthServer`)。
  MCP の通信 (Streamable HTTP) は公式の SDK `ModelContextProtocol.AspNetCore` をホストが参照して受け持つ (このパッケージは SDK に依存しない)

## はじめてつなぐ

つなぐ先の URL は `https://app.example.com/mcp` (ホストが決めたパス)。つなぎ方は、使うのが人かプログラムかで 2 通り。
[人ごとの許可](OAuthServer.md#人ごとの許可)を使うアプリでは、つなぐ人の「MCP アクセスを許可」をオンにしておく。書き込みもするなら「書き込みを許可」もオンにする。
チェックは、アプリが使うものだけを置ける。MCP を読むだけで使わせるアプリなら、許可のセットアップを `--items login,mcp` で行うと、
チェックは「MCP アクセスを許可」の 1 つだけになる (ログインでのアクセスも一緒に許す。書き込みとキーは誰にも使わせない)。

### 人が使う (Claude など)

ID も秘密も要らない。URL を登録すると、ブラウザでアプリのログイン画面と同意画面が出る。ログインした人の権限で動く。
人ごとの許可を使うアプリでは、その人の「ログインでのアクセスを許可」も要る (「MCP アクセスを許可」の 1 つにまとめたアプリでは、それだけでよい)。

- **Claude Code**: 次の 2 つを実行する

```bash
claude mcp add --transport http myapp https://app.example.com/mcp
claude mcp login myapp
```

- **claude.ai**: コネクターの設定で、カスタムコネクターとして URL を追加する

つながらないときは、その人のチェックと、そのクライアントの戻り先がサーバーの設定で認められているかを見る ([OAuthServerSettings](OAuthServer.md#設定-oauthserversettings) の `RedirectUris`・`AllowLoopbackRedirect`)。

### プログラムが使う (人がログインしない)

アプリの管理者が、その連携のためのユーザーを作り、「キーでのアクセスを許可」と「MCP アクセスを許可」をオンにして「ID と秘密を発行」を押す ([キーを発行する](OAuthServer.md#キーを発行する))。
つないだプログラムは、そのユーザーの権限で動く。つなぐ側には、表示された 3 つを設定する。

| 設定 | 値 |
|---|---|
| トークンの URL | `https://app.example.com/connect/token` |
| クライアント ID | `cli_` で始まる文字 |
| 秘密 | 発行したときに 1 回だけ表示される。パスワードと同じに扱う |

C# の例 (パッケージは `ModelContextProtocol`)。`Order` はモジュール名:

```csharp
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json.Nodes;

var site = "https://app.example.com";
var clientId = Environment.GetEnvironmentVariable("MYAPP_CLIENT_ID")!;
var clientSecret = Environment.GetEnvironmentVariable("MYAPP_CLIENT_SECRET")!;

// ---- 1. トークンをもらう (レコード API と同じ)
using var http = new HttpClient();
var response = await http.PostAsync($"{site}/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
{
    ["grant_type"] = "client_credentials",
    ["client_id"] = clientId,
    ["client_secret"] = clientSecret,
}));
var body = await response.Content.ReadAsStringAsync();
if (!response.IsSuccessStatusCode) throw new Exception($"{(int)response.StatusCode}: {body}");
var token = JsonNode.Parse(body)!["access_token"]!.ToString();

// ---- 2. MCP の口につなぐ
await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new()
{
    Endpoint = new Uri($"{site}/mcp"),
    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
}));

// ---- 3. 使える道具を見る
foreach (var tool in await mcp.ListToolsAsync()) Console.WriteLine(tool.Name);

// ---- 4. 道具を呼ぶ
var result = await mcp.CallToolAsync("find_records", new Dictionary<string, object?>
{
    ["moduleName"] = "Order",
    ["purpose"] = "最近の注文を見る",
    ["limit"] = 5,
});
foreach (var text in result.Content.OfType<TextContentBlock>()) Console.WriteLine(text.Text);
```

トークンの期限と、書き込みの道具が出ないときに見る所は [レコード API](RestApi.md#はじめてつなぐ) と同じ。

## 道具 (ModuleDataMcpTools)

| 道具 | 内容 |
|---|---|
| `list_modules` / `describe_module` | 使えるモジュールの一覧と、モジュールの項目 (型・必須・文字数・範囲・候補・書けるか)・リンク・一覧・できる操作・スクリプト (計算や状態の決まり)。元は [レコード API のメタデータ](RestApi.md#アプリの説明-メタデータ) と同じで、レコードを持つモジュールと、読み書きできる項目だけが出る |
| `read_document` | 業務の説明の文書を読む (文書を渡したとき。下記) |
| `find_records` / `get_record` | 条件・並び・ページでレコードを読む / 1 件を子の一覧と `version` ごと読む |
| `aggregate_records` / `cross_tab` | 集計・クロス集計 |
| `search_records` | 意味検索 (SemanticSearchField を置いたモジュールがあり、`SemanticSearchService` を渡したとき) |
| `create_record` / `update_record` / `delete_record` | レコードを追加・更新・削除する。アクセストークンに `data.write` のスコープがある接続にだけ出る (人ごとの許可を使うアプリでは「書き込みを許可」がオンの人) |

`fields` の書き方は [レコード API](RestApi.md#値の書き方) と同じ (子の一覧の行の追加・更新・削除も)。楽観ロックのあるモジュールの更新と、論理削除のモジュールの削除には、
`get_record` で読んだ `version` が要る。読んだ後にほかの人が変えていれば保存しない。行を丸ごと入れ替える一覧 (「完全洗い替え」の一覧と、列に JSON で保存する一覧) は、`get_record` がそのレコードの行の全部を返せないとき (`ModuleDataAccessOptions` の `MaxRows` / `MaxResultChars` で切り詰められる・1 ページの件数の設定がある) は書けない (`not_allowed`。返らなかった行を消さないため。アプリの画面で直す)。その一覧を書かなければ、ほかの項目は保存できる。失敗は `{ "error", "code", "errors" }` で返り、何も保存されない。

```csharp
var tools = new ModuleDataMcpTools(
    userId => Task.FromResult(new ModuleDataAccessScope(moduleDataIO, owner, dbAccess)),  //そのユーザーの権限で読み書きする口
    () => designData,
    new ModuleDataAccessOptions(),
    isUniqueViolation: e => e is PostgresException { SqlState: "23505" });  //一意制約の違反の見分け方 (省略すると、重なりはサーバーの失敗になる)

string instructions = tools.GetInstructions();                    //クライアントへ渡す使い方と業務の説明 (接続ごとに取る)
IReadOnlyList<ModuleDataMcpTool> functions = tools.CreateTools(httpContext);  //接続した人の権限で動く道具 (リクエストごとに作る)
```

`ModuleDataMcpTool` は `AIFunction` (Microsoft.Extensions.AI) で、MCP の SDK の `McpServerTool.Create` にそのまま渡せる。クライアントが確認の出し方に使う印は、オプションに写す:

```csharp
var mcpTools = functions.Select(e => McpServerTool.Create(e, new McpServerToolCreateOptions { Title = e.Title, ReadOnly = e.IsReadOnly, Destructive = e.IsDestructive }));
```

印は手がかりで、守りではない (権限は呼び出しのたびに見る)。

### MCP の SDK に載せる

ホストは `ModelContextProtocol.AspNetCore` (2.5.0 以上) を参照し、要求ごとに、接続した人の道具と説明を SDK に渡す。

```csharp
builder.Services.AddMcpServer(options =>
        options.ServerInfo = new() { Name = builder.Environment.ApplicationName, Version = "1.0" })
    .WithHttpTransport(options =>
    {
        //セッションを持たない (要求ごとに、アクセストークンのユーザーの権限で動く道具を載せる)
        options.Stateless = true;
        options.ConfigureSessionOptions = (http, mcp, cancellationToken) =>
        {
            mcp.ServerInstructions = tools.GetInstructions();
            mcp.ToolCollection = [.. tools.CreateTools(http).Select(tool => McpServerTool.Create(tool,
                new McpServerToolCreateOptions { Title = tool.Title, ReadOnly = tool.IsReadOnly, Destructive = tool.IsDestructive }))];
            return Task.CompletedTask;
        };
    });
```

- `tools` は上の `ModuleDataMcpTools` (アプリに 1 つ作って使い回す)
- **セッションを持たないモードで使う** (`Stateless = true`)。道具は要求ごとに、その要求のアクセストークンのユーザーで作る前提。セッションを持つ設定にすると、最初の要求のユーザーの道具が使われ続ける
- 口のパスと認可は [認可サーバーとの結線](#認可サーバーとの結線) の `app.MapMcp("/mcp")`

### 業務の説明

設計から分からない決まり (用語の意味・状態の進め方・番号の付け方・計算して入れる項目など) は、文書で渡す。書き込みでは画面のスクリプトが動かないので、自動計算の決まりも書いておくと、AI が結果の値まで入れられる。

```csharp
var tools = new ModuleDataMcpTools(openScope, design, options,
    documents: () => AIChatDocument.ReadResources(designFileDirectory, "Guide"));  //デザインの Resources/Guide の .md / .txt
```

合計 8000 文字までなら全文が `GetInstructions()` に入り、超えると一覧と抜粋になる。どちらでも `read_document` で読める。
接続した人の全員に同じものを渡すので、見せてはいけないことは書かない。[AppMetadataField](AppMetadataField.md) の `GuideResource` に同じフォルダのファイルを指定すると、ダウンロードするメタデータにも同じ説明が入る。

### 権限と、画面の制御

効くのは、モジュール・行・項目の権限。スクリプトで隠す・読み取り専用にする制御は画面だけのもので、ここには効かない。守りたい項目は、モジュールの権限か PermissionField で絞る。

読めないモジュールを指した読む道具は、指定 (条件・項目など) が合っていても誤っていても、権限のエラー (`accessDenied`) だけを返す (指定の誤りの文言から、読めないモジュールの項目を確かめられない)。意味検索できるモジュールの名前も、使い方の説明 (`GetInstructions()`) には並べず、読める人の `describe_module` に出す。
サーバーの側の失敗 (DB のエラーなど) は決まった文言で返し、詳細は `loggerFactory` のログに書く。

[監査ログ](AuditLog.md) (`AuditLogger`) が登録されていれば、道具の呼び出しごとに記録する。操作名は `Mcp.<道具の名前>`、分類は DataRead / DataWrite、対象のモジュールと Id、つないだクライアント。
WebAPI と同じく実行の前と後の二段で書き、前の行が書けなければ (Strict) 実行しない。

1 回の呼び出しで返す行数・文字数と DB の負荷の上限は `ModuleDataAccessOptions` (AI チャットと同じ)。

## 認可サーバーとの結線

アクセストークンを発行する認可サーバーは [認可サーバー](OAuthServer.md) (設定・クライアントの登録・失効・配置の条件)。

```csharp
builder.Services.AddAuthentication(/* Cookie */)
    .AddOAuthServer(settings, [new OAuthResource("/mcp", OAuthResourceKind.Mcp)],
        http => LoginAccountStore.Create(designData, dbAccessor), serviceAccounts,
        http => ApiAccessStore.Create(designData, dbAccessor));   //人ごとの許可
...
app.MapOAuthServer();
app.MapMcp("/mcp").RequireAuthorization(OAuthServer.ReadPolicy);
```

誰が MCP につなげるか・書けるかは、[人ごとの許可](OAuthServer.md#人ごとの許可)で決まる。
ApiAccessField をデザインに置いていないアプリでは、ログインできる人は誰でもつなげて、書く道具も出る。

人がログインせずに動くプログラムから MCP の道具を呼ぶなら、アプリの画面で発行したキーを使い、client_credentials で取ったトークンでつなぐ
([キーを発行する](OAuthServer.md#キーを発行する))。道具は、キーの持ち主の権限で動く。

クライアントに入力してもらう URL は `OAuthResource` のパスまで (`https://app.example.com/mcp`)。

## 配置の条件

- claude.ai のコネクターは Anthropic のサーバーからつなぎに来るので、インターネットから届く必要がある。社内ネットワークだけで使うなら、手元で動くクライアント (Claude Code など)
