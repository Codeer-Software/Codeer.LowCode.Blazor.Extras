# レコード API と MCP — アプリの外からデータを読み書きする

「ほかの業務システムとつなぎたい」「夜間のバッチからデータを入れたい」「API が要る」「REST で取りたい」「Claude からアプリのデータを使いたい」「MCP でつなぎたい」と言われたらこれ。
この機能は **Codeer.LowCode.Blazor.Extras.Server のサーバー機能**で、アプリにあるモジュールがそのまま読み書きの対象になる。モジュールごとの作業は要らない。

| つなぐもの | 口 | 認証 |
|---|---|---|
| ほかの業務システム・バッチ | レコード API (`/api/v1`) | 画面で発行したキー (クライアント ID と秘密) |
| Claude など、人が使う MCP のクライアント | MCP (`/mcp`) | その人がログインして許可する (ID と秘密は要らない) |
| 人がログインしない MCP のクライアント | MCP (`/mcp`) | 画面で発行したキー (クライアント ID と秘密) |

**アプリから外の API を呼ぶ**のはこれではない (WebApiField を使う)。

## やってはいけないこと

- **ID や秘密・許可を入れる項目を手で組まない**。下のセットアップで足す
- **連携用の API を Controller で自作しない**。読み書き・検索・集計・一括・添付まで、レコード API にある
- **管理者のユーザーのキーを使わない**。連携ごとに専用のユーザーを作り、要る権限だけを付ける
- **許可の項目とキーの発行を、本人が書ける状態にしない**。自分に許可を出せる。管理者かどうかを表す項目も同じ
- **`ApiAccessPermission` に読み取り条件を付けない**。読み取り条件を持つ PermissionField は、ログインユーザーのモジュールには置けない
- **秘密をデザインやソースに書かない**。つなぐ側の環境変数などに置く

## 動くときの決まり

- 権限は画面と同じ (モジュール・行・項目)
- 外からつなげる人は、ApiAccessField をログインユーザーのモジュールに置いて、人ごとのチェックで決める (下の「人ごとの許可」)
- **ApiAccessField を置いていないアプリでは、ログインできる人は誰でも、外から全部の口で読み書きできる**。キーは使えない
- **画面のスクリプトは動かない** (`OnDataChanged` や、スクリプトで隠す・読み取り専用にする制御)。守りたい項目は、モジュールの権限か PermissionField で絞る。スクリプトで計算している項目は、つなぐ側が値を入れる
- 名前はモジュール名とフィールド名で指す。列の名前は出ない

## 人ごとの許可

| チェック | オンのとき |
|---|---|
| キーでのアクセスを許可 | その人のキーでつなげる |
| ログインでのアクセスを許可 | その人がログインして許可したクライアントがつなげる |
| REST アクセスを許可 | レコード API を使える |
| MCP アクセスを許可 | MCP を使える |
| 書き込みを許可 | 読み書きできる。オフなら読むだけ |

- 使うものだけを置く。ApiAccessField で指定していない役割は、誰にも許さない (書き込みを指定しなければ、誰も読むだけ)。つなぎ方と口は 1 つずつ要る
- 同じチェックを複数の役割に指定してよい (ログインと MCP をチェック 1 つで許す)
- つなぐには、つなぎ方 (キー・ログイン) と口 (REST・MCP) の両方のチェックが要る。どれも入っていない人は、外からはつなげない
- キーは、その行の人の権限で動く。1 人に 1 つ。人がログインしない相手には、その連携のためのユーザーを作ってキーを発行する
- チェックを外すと、発行済みのトークンにも次の要求から効く

## 分担

| 作業 | 誰が | 内容 |
|---|---|---|
| 許可の項目と、列を足す DDL | デザイン | `api-access-setup` で生成する。画面 (ユーザーの詳細のレイアウト) にはデザインで置く |
| 口の有効化 | ホストの設定 (ユーザー) | アプリテンプレート (Cookie) なら appsettings の `RestApi` / `Mcp` の `Enabled` を `true`。デザインからは触れないので、ユーザーに伝える |
| 許可とキーの発行 | アプリの管理者 | ユーザーの画面でチェックを入れる。人がログインしない相手には「ID と秘密を発行」を押し、出た 3 つをつなぐ側に渡す |

## 準備

1. ログインユーザーのモジュールに、許可の項目を足す
   - デザイナ: メニュー Tools > API アクセス許可のセットアップ
   - CLI (headless): `"<デザイナexeのパス>" api-access-setup "<projectDir>" [--admin-field <管理者を表す BooleanField>] [--items key,login,rest,mcp,write] [--ddl-out "<path.sql>"]`
   - `--items` で、人ごとに許可するものを選ぶ (省くと全部)。選ばなかったものは項目を作らず、誰にも使わせない。つなぎ方 (`key`・`login`) と口 (`rest`・`mcp`) は 1 つずつ要る
   - 例: MCP を読むだけで使わせるアプリは `--items login,mcp`。足すチェックは `AllowMcp` の 1 つだけになる
   - 足す先は、アプリ設定 (app.clprj) のログインユーザーのモジュール (`CurrentUserModuleDesignName`)。選べない。未設定ならエラーになるので、先に設定する
2. **DDL は自動実行されない**。`--ddl-out` に書き出し、`sql` CLI で流してユーザーの表に列を足す
3. 許可を書ける人を管理者だけに絞る (足された PermissionField `ApiAccessPermission` の書き込み条件。対象は、足された許可の項目と `ApiClientId` (キーを選んだとき)・`ApiAccess`、`--admin-field` で指定したフィールド)。
   `--admin-field` を指定すれば条件が入る。省いたときは誰も書き換えられない状態なので、管理者だけが満たす条件を入れる。
   **条件は、操作する人の項目 (`CurrentUser.〜`) だけで書く**。行の値を見る条件 (`CurrentUser` を付けない `IsAdmin.Value == true` や、行の条件を Or で混ぜたもの) は守りにならず、デザインチェックのエラーになる。新しい行では素通しになるので、許可を付けたユーザーを追加できる。「その行が管理者か」という意味にもなり、管理者の行の許可とキーを誰でも書ける。
   **書き込み条件が見る項目 (管理者の印) も、同じ条件で守る**。守らないと、本人が自分を管理者にしてから許可を出せる。セットアップは指定したフィールドを対象に入れる。条件を自分で書くときは、条件が見る項目も対象に足す (守られていなければ designcheck のエラーになる)。
   本人が自分の行 (名前・パスワードなど) を編集できる設計のままでよい。**ほかの人の行を書けるのは管理者だけにする** (パスワードやログイン名を書き換えると、その人としてログインできる)。
   designcheck が見ないもの (リンク先の役割・同じ表を見る別のモジュールなど) は ApiAccessField の仕様を見る。
   **許可を書ける人は、ほかの人のキーを発行して、その人として動ける**
4. ユーザーの詳細のレイアウトに、足された許可の項目 (全部なら `AllowApiKey`・`AllowApiLogin`・`AllowRestApi`・`AllowMcp`・`AllowApiWrite`) を置く。キーを使うなら `ApiClientId` と `ApiAccess` (キーを発行するボタン) も置く。セットアップはレイアウトに触らない
5. `designcheck` を実行する
6. 口の有効化をユーザーに伝える (上の分担)

フィールドの設定・止め方・秘密の作り直しは ApiAccessField の仕様を見る。

## つなぐ側に設定するもの

キーでつなぐときの設定。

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

// ---- 3. 登録する (「書き込みを許可」がオンのとき)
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

トークンには期限がある (応答の `expires_in` 秒)。401 になったら取り直す。書き込みが 403 になるのは、「書き込みを許可」がオフ・キーの持ち主に権限が無い、のどちらか。「書き込みを許可」をオンにしたら、トークンを取り直す。

## MCP でつなぐ

つなぐ先は `https://app.example.com/mcp`。道具は `list_modules`・`describe_module`・`find_records`・`get_record`・`aggregate_records`・`cross_tab` と、「書き込みを許可」がオンの人の接続なら `create_record`・`update_record`・`delete_record`。

人が使うなら URL を登録するだけで、ブラウザにアプリのログイン画面と同意画面が出る。ApiAccessField を置いたアプリでは、その人の「ログインでのアクセスを許可」と「MCP アクセスを許可」が要る。Claude Code の例:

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
