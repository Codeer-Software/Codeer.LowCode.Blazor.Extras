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

## 道具 (ModuleDataMcpTools)

| 道具 | 内容 |
|---|---|
| `list_modules` / `describe_module` | 使えるモジュールの一覧と、モジュールの項目 (型・必須・文字数・範囲・候補・書けるか)・リンク・一覧・できる操作・スクリプト (計算や状態の決まり)。元は [レコード API のメタデータ](RestApi.md#アプリの説明-メタデータ) と同じで、レコードを持つモジュールと、読み書きできる項目だけが出る |
| `read_document` | 業務の説明の文書を読む (文書を渡したとき。下記) |
| `find_records` / `get_record` | 条件・並び・ページでレコードを読む / 1 件を子の一覧と `version` ごと読む |
| `aggregate_records` / `cross_tab` | 集計・クロス集計 |
| `search_records` | 意味検索 (SemanticSearchField を置いたモジュールがあり、`SemanticSearchService` を渡したとき) |
| `create_record` / `update_record` / `delete_record` | レコードを追加・更新・削除する。アクセストークンに `data.write` のスコープがある接続にだけ出る |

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

[監査ログ](AuditLog.md) (`AuditLogger`) が登録されていれば、道具の呼び出しごとに記録する。操作名は `Mcp.<道具の名前>`、分類は DataRead / DataWrite、対象のモジュールと Id、つないだクライアント。
WebAPI と同じく実行の前と後の二段で書き、前の行が書けなければ (Strict) 実行しない。

1 回の呼び出しで返す行数・文字数と DB の負荷の上限は `ModuleDataAccessOptions` (AI チャットと同じ)。

## 認可サーバーとの結線

アクセストークンを発行する認可サーバーは [認可サーバー](OAuthServer.md) (設定・クライアントの登録・失効・配置の条件)。

```csharp
builder.Services.AddAuthentication(/* Cookie */)
    .AddOAuthServer(settings, [new OAuthResource("/mcp", [OAuthScopes.DataRead])], http => /* LoginAccountStore */);
...
app.MapOAuthServer();
app.MapMcp("/mcp").RequireAuthorization(OAuthServer.ReadPolicy);
```

人がログインせずに動くプログラムから MCP の道具を呼ぶなら、アプリの画面で ID と秘密を発行し、client_credentials で取ったトークンでつなぐ
([アプリの画面で登録する](OAuthServer.md#アプリの画面で登録する)。`AddOAuthServer` に `ApiClientStore` を渡す)。道具は、登録で選んだユーザーの権限で動く。

クライアントに入力してもらう URL は `OAuthResource` のパスまで (`https://app.example.com/mcp`)。

## 配置の条件

- claude.ai のコネクターは Anthropic のサーバーからつなぎに来るので、インターネットから届く必要がある。社内ネットワークだけで使うなら、手元で動くクライアント (Claude Code など)
