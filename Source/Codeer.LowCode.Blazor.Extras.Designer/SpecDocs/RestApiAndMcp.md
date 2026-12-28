# レコード API と MCP — アプリの外からデータを読み書きする

「ほかの業務システムとつなぎたい」「夜間のバッチからデータを入れたい」「API が要る」「REST で取りたい」「Claude からアプリのデータを使いたい」「MCP でつなぎたい」と言われたらこれ。
この機能は **Codeer.LowCode.Blazor.Extras.Server のサーバー機能**で、アプリにあるモジュールがそのまま読み書きの対象になる。モジュールごとの作業は要らない。

| つなぐもの | 口 | 認証 |
|---|---|---|
| ほかの業務システム・バッチ | レコード API (`/api/v1`) | 画面で発行した ID と秘密 |
| Claude など、人が使う MCP のクライアント | MCP (`/mcp`) | その人がログインして許可する (ID と秘密は要らない) |
| 人がログインしない MCP のクライアント | MCP (`/mcp`) | 画面で発行した ID と秘密 |

**アプリから外の API を呼ぶ**のはこれではない (WebApiField を使う)。

## やってはいけないこと

- **ID や秘密を入れるモジュールを手で組まない**。下のセットアップで作る
- **連携用の API を Controller で自作しない**。読み書き・検索・集計・一括・添付まで、レコード API にある
- **動くユーザーに管理者を選ばない**。連携ごとに専用のユーザーを作り、要る権限だけを付ける
- **秘密をデザインやソースに書かない**。つなぐ側の環境変数などに置く

## 動くときの決まり

- 権限は画面と同じ (モジュール・行・項目)。API 用の権限の設定は無い
- **画面のスクリプトは動かない** (`OnDataChanged` や、スクリプトで隠す・読み取り専用にする制御)。守りたい項目は、モジュールの権限か PermissionField で絞る。スクリプトで計算している項目は、つなぐ側が値を入れる
- 名前はモジュール名とフィールド名で指す。列の名前は出ない

## 分担

| 作業 | 誰が | 内容 |
|---|---|---|
| 登録の画面とテーブル作成 DDL | デザイン | `api-client-setup` で生成する。人がログインして使う MCP だけなら要らない |
| 口の有効化 | ホストの設定 (ユーザー) | アプリテンプレート (Cookie) なら appsettings の `RestApi` / `Mcp` の `Enabled` を `true`。書き込みもするなら `Scopes` に `data.write` を足す。デザインからは触れないので、ユーザーに伝える |
| プログラムの登録 | アプリの管理者 | 登録の画面で「ID と秘密を発行」を押し、出た 3 つをつなぐ側に渡す |

## 準備 (ID と秘密でつなぐとき)

1. 登録の画面を作る
   - デザイナ: メニュー Tools > API クライアントのセットアップ
   - CLI (headless): `"<デザイナexeのパス>" api-client-setup "<projectDir>" [--module-name ApiClient] [--table api_clients] [--data-source <name>] [--user-name-field <表示名フィールド>] [--admin-field <管理者を表す BooleanField>] [--no-pageframe] [--ddl-out "<path.sql>"]`
   - 動くユーザーのリンク先は、アプリ設定 (app.clprj) のログインユーザーのモジュール (`CurrentUserModuleDesignName`)。選べない。未設定ならエラーになるので、先に設定する
2. **DDL は自動実行されない**。`--ddl-out` に書き出し、`sql` CLI で流してテーブルを作る
3. 登録できる人を管理者だけに絞る (生成したモジュールの `UserWriteCondition`)。このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れる。
   読める人も同じ条件で絞る (`UserReadCondition`)。`--admin-field` を指定すれば両方に入る。省いたときは、誰も登録できず全員が読める状態なので、両方に管理者の条件を入れる
4. `designcheck` を実行する
5. 口の有効化をユーザーに伝える (上の分担)

フィールドの設定・止め方・秘密の作り直しは ApiClientField の仕様を見る。

## つなぐ側に設定するもの

| 設定 | 値 |
|---|---|
| トークンの URL | `https://app.example.com/connect/token` |
| クライアント ID | `cli_` で始まる文字 |
| 秘密 | 発行したときに 1 回だけ表示される。パスワードと同じに扱う |

## レコード API の口

`https://app.example.com/api/v1/` の下。

| 口 | 内容 |
|---|---|
| `GET records/{module}` | 一覧 (`filter`・`sort`・`fields`・`limit`・`cursor`) |
| `POST records/{module}/query` | 一覧 (指定を本文に書く) |
| `POST records/{module}/aggregate` | 集計 |
| `GET records/{module}/{id}` | 1 件と、その子の一覧 |
| `POST records/{module}` | 追加 |
| `PATCH records/{module}/{id}` | 更新 (書いた項目だけ) |
| `PUT records/{module}/by/{field}/{value}` | キーの値で探して、あれば更新・無ければ追加 |
| `DELETE records/{module}/{id}` | 削除 |
| `POST batch` | 複数の操作を 1 つのトランザクションで |
| `GET modules` / `GET modules/{module}` | 使えるモジュールの一覧 / 項目・型・制約・候補 |
| `GET openapi.json?modules=` | OpenAPI の文書 |

### C# の例

追加のパッケージは要らない。`Order` はモジュール名、`Title` は項目名:

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

// ---- 設定 (秘密はソースに書かず、環境変数などから読む)
var site = "https://app.example.com";
var clientId = Environment.GetEnvironmentVariable("MYAPP_CLIENT_ID")!;
var clientSecret = Environment.GetEnvironmentVariable("MYAPP_CLIENT_SECRET")!;

using var http = new HttpClient();

// ---- 1. ID と秘密を渡して、トークンをもらう (1 時間有効)
var tokenResponse = await http.PostAsync($"{site}/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
{
    ["grant_type"] = "client_credentials",
    ["client_id"] = clientId,
    ["client_secret"] = clientSecret,
}));
var token = (await ReadAsync(tokenResponse))["access_token"]!.ToString();
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

// ---- 2. 読む
var records = $"{site}/api/v1/records/Order";
var list = await ReadAsync(await http.GetAsync($"{records}?limit=5"));
foreach (var record in list["records"]!.AsArray())
    Console.WriteLine($"{record!["id"]}: {record["fields"]!["Title"]}");

// ---- 3. 登録する (画面で「書き込みを許す」がオンのとき)
var created = await ReadAsync(await http.PostAsJsonAsync(records, new { fields = new Dictionary<string, object> { ["Title"] = "APIから登録" } }));
var id = created["id"]!.ToString();
Console.WriteLine($"登録した Id: {id}");

// ---- 4. 更新する (変える項目だけ送る)。楽観ロックのあるモジュールでは、登録の応答 (か、読んだレコード) の version を付ける
var version = created["version"]?.ToString();   // 楽観ロックの無いモジュールでは応答に無い (null のまま送ってよい)
await ReadAsync(await http.PatchAsJsonAsync($"{records}/{id}", new { version, fields = new Dictionary<string, object> { ["Title"] = "APIから変更" } }));

// 失敗したら、サーバーが返した理由を付けて例外にする
static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
{
    var body = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"{(int)response.StatusCode}: {body}");
    return JsonNode.Parse(body)!;
}
```

楽観ロックのあるモジュールの更新には、読んだときの版が要る (無ければ 428)。本文の `version` か `If-Match` ヘッダーに書く。楽観ロックの無いモジュールでは省ける。削除 (`DELETE`) の版は `If-Match` ヘッダーだけ (本文は読まない)。

トークンには期限がある (応答の `expires_in` 秒)。401 になったら取り直す。書き込みが 403 になるのは、「書き込みを許す」がオフ・ホストの `Scopes` に `data.write` が無い・動くユーザーに権限が無い、のどれか。

## MCP でつなぐ

つなぐ先は `https://app.example.com/mcp`。道具は `list_modules`・`describe_module`・`find_records`・`get_record`・`aggregate_records`・`cross_tab` と、書き込みを許した接続なら `create_record`・`update_record`・`delete_record`。

人が使うなら URL を登録するだけで、ブラウザにアプリのログイン画面と同意画面が出る。Claude Code の例:

```bash
claude mcp add --transport http myapp https://app.example.com/mcp
claude mcp login myapp
```

claude.ai では、コネクターの設定でカスタムコネクターとして URL を追加する。

プログラムがつなぐときの C# の例 (パッケージは `ModelContextProtocol`):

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

## 仕様の全文

- [レコード API](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras/blob/main/docs/RestApi.md): 値の書き方・条件・集計・楽観ロック・添付・誤りの形
- [MCP サーバー](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras/blob/main/docs/McpServer.md): 道具・業務の説明の渡し方・ホストの結線
- [認可サーバー](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras/blob/main/docs/OAuthServer.md): 結線・設定・トークン
