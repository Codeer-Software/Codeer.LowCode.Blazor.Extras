# レコード API

アプリのレコードを、ログインした人の権限で読み書きする REST の API (`Codeer.LowCode.Blazor.Extras.Server` の `RestApi` 名前空間)。
ほかのシステムとの連携・バッチ・自作のツールから使う。

## 考え方

- **権限は画面と同じ**: 読み書きは全部、要求した人の `ModuleDataIO` を通る。モジュール・行・項目の権限、論理削除、最大件数、楽観ロック、保存時の処理 (ExecuteSql・添付・意味検索の索引・編集履歴・監査ログ) が画面の保存と同じに働く。
  API 用の権限の設定は無い。スクリプトの画面のイベント (`OnDataChanged` など) は動かない。
  スクリプトで隠す・読み取り専用にする制御も効かない。守りたい項目は、モジュールの権限か PermissionField で絞る
- **モジュールがそのまま資源になる**: モジュール名と項目名 (フィールド名) で指す。列の名前は出ない
- **読んだ形のまま書ける**: `fields` の値の形は、読むときと書くときで同じ。読んだレコードの一部を直して丸ごと送り返せば、直した所だけが変わる
- 公開する型は `RestApiService` と `RestApiOptions` だけ。ルートと認証はホストの Controller が持つ ([結線](#ホストの結線))

以下の例は、ルートを `/api/v1`、`$TOKEN` をアクセストークンとする (トークンの取り方は [認可サーバー](OAuthServer.md)。ほかの業務システムやバッチからつなぐときは、[アプリの画面で ID と秘密を発行する](OAuthServer.md#アプリの画面で登録する))。

## はじめてつなぐ

ほかの業務システムやバッチからつなぐときの、最初から最後まで。

1. **アプリの側**: アプリの管理者が、登録の画面でプログラムを 1 件登録し「ID と秘密を発行」を押す ([アプリの画面で登録する](OAuthServer.md#アプリの画面で登録する))。
   書き込みもするなら「書き込みを許す」をオンにする
2. **つなぐ側**: 発行のときに表示された 3 つを設定する

| 設定 | 値 |
|---|---|
| トークンの URL | `https://app.example.com/connect/token` |
| クライアント ID | `cli_` で始まる文字 |
| 秘密 | 発行したときに 1 回だけ表示される。パスワードと同じに扱う |

3. トークンをもらい、`Authorization: Bearer` を付けて `https://app.example.com/api/v1/` の下の口を呼ぶ

C# の例 (追加のパッケージは要らない)。`Order` はモジュール名、`Title` は項目名:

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

- トークンには期限がある (応答の `expires_in` 秒)。切れると 401 になるので、同じ手順で取り直す
- 楽観ロックのあるモジュールの更新には、読んだときの版が要る (無ければ 428)。本文の `version` か `If-Match` ヘッダーに書く。楽観ロックの無いモジュールでは省ける ([更新と楽観ロック](#更新と楽観ロック))
- 書き込みが 403 になるのは、「書き込みを許す」がオフ・サーバーの設定がこの口に書き込みを許していない・動くユーザーにその権限が無い、のどれか。設定を直したらトークンを取り直す
- 更新 (PATCH) と upsert (PUT) には、`data.write` と `data.read` の両方のスコープが要る (今の内容と比べるため。`data.write` だけなら 403)。追加・削除・添付のアップロードは `data.write` だけでよい (削除に版を書くなら `data.read` も要る。`If-Match: *` なら要らない)
- 使えるモジュールは `GET modules`、項目の名前と型は `GET modules/{module}` で分かる ([アプリの説明](#アプリの説明-メタデータ))

## 口

| 口 | 内容 | 成功 |
|---|---|---|
| `GET records/{module}` | 一覧 | 200 |
| `POST records/{module}/query` | 一覧 (指定を本文に書く) | 200 |
| `POST records/{module}/aggregate` | 集計 | 200 |
| `GET records/{module}/{id}` | 1 件と、その子の一覧 | 200 |
| `POST records/{module}` | 追加 | 201 |
| `PATCH records/{module}/{id}` | 更新 (書いた項目だけ) | 200 |
| `PUT records/{module}/by/{field}/{value}` | キーの値で探して、あれば更新・無ければ追加 (upsert) | 200 / 201 |
| `DELETE records/{module}/{id}` | 削除 | 204 |
| `POST batch` | 複数の操作を 1 つのトランザクションで | 200 |
| `POST records/{module}/files/{field}?fileName=` | 添付のアップロード | 200 |
| `GET records/{module}/{id}/files/{field}` | 添付のダウンロード | 200 |
| `GET me` | 現在のユーザーとつないだクライアント | 200 / 304 |
| `GET modules` | 使えるモジュールの一覧 | 200 / 304 |
| `GET modules/{module}` | モジュールの説明 (項目・型・制約・候補) | 200 / 304 |
| `GET openapi.json?modules=` | OpenAPI 3.1 の文書 | 200 / 304 |

パスに書く値 (id・キーの値) は URL エンコードする。`/` は `%2F`。複合キーのレコードの id は、構成する値を Id の項目の区切り文字でつないだもの。

IIS (Azure App Service の Windows を含む) では、`/`・`+`・`\` を含む値をパスに書けない (アプリに届く前に 404 になる)。値を本文に書く口を使う:
追加・更新・削除は [batch](#batch)、読むのは `POST records/{module}/query` の `filter`。添付のダウンロードには本文に書く口が無いので、添付を持つモジュールの Id にはこれらの文字を使わない。

## レコードの形

```json
{
  "module": "Order",
  "id": "12",
  "version": "bjM",
  "fields": {
    "Title": "机",
    "Amount": 1200,
    "OrderedOn": "2026-04-01",
    "StartsAt": "2026-04-01T00:00:00Z",
    "Customer": "3",
    "Attachment": { "fileName": "見積.pdf", "fileSize": 20480 },
    "Items": [
      { "id": "40", "version": "bjE", "fields": { "Product": "天板", "Qty": 1 } }
    ]
  }
}
```

- `version`: 楽観ロックの版。中身に意味は無い (そのまま送り返す)。楽観ロックの項目の無いモジュールでは出ない
- 値が空の項目は `null`。読む権限の無い項目は、項目ごと出ない
- `incomplete`: 行数の上限 (既定 1000) で全部を返せなかった子の一覧の名前。続きは、子のモジュールを一覧で読む

### 値の書き方

| 項目 | JSON |
|---|---|
| 文字・書式つきの文章 (HTML)・Markdown・色・選択・ラジオグループ・リンク・Id | 文字列。候補のある項目は表示名ではなく値、リンクは相手の値 (通常は Id) |
| 数値 | 数値。小数の桁数の上限を超えると誤り (丸めない) |
| 真偽 | `true` / `false` |
| 日付 | `"yyyy-MM-dd"` |
| 時刻 | `"HH:mm:ss"`。「UTC で保存する」時刻の項目は UTC の時刻 |
| 日時 (「UTC で保存する」) | 読むと `"2026-04-01T00:00:00Z"`。書くときは `Z`・時差つき・時差なし (UTC とみなす) のどれでもよい |
| 日時 (それ以外) | 読むと時差なし `"2026-04-01T09:00:00"`。サーバーの現地時刻で、時差は `GET me` の `timeZone` (`"Asia/Tokyo"`) と `utcOffset` (今の時差。`"+09:00"`) で分かる。時差つきで書くと、サーバーの現地時刻に直して保存する |
| 時差つきの日時 (`datetimeoffset`。アプリやほかのライブラリが作った項目の値) | 読むと時差つき `"2026-04-01T09:00:00+09:00"`。書くときは時差 (`+09:00` か `Z`) が必須 |
| JSON | JSON のまま (オブジェクト)。書くと、書いたキーだけが変わる。書けるのは、キーの値を持つ項目があるものだけ |
| パスワード | 読めない。書くのは文字列 (保存時にハッシュになる) |
| 添付 | 読むと `{ "fileName", "fileSize" }`。書くのは `{ "fileToken": "..." }` (中身を DB の列に入れる項目は `{ "fileName", "content" }`) か、消すなら `null` ([添付](#添付)) |
| 埋め込み (ModuleField) | `{ "id", "version", "fields" }` |
| 子の一覧 (ListField・タグ) | `{ "id", "version", "fields" }` の配列 |
| 値を複数持つ項目 | `{ "Start": "2026-04-01", "End": "2026-04-30" }` ([値を複数持つ項目](#値を複数持つ項目)) |

書けない項目: 採番される Id・作成日時や更新者などサーバーが入れる項目・リンクの先の項目 (`Customer.Name`)・「更新禁止」の項目 (追加のときだけ書ける)・書き込み専用の列を持つ項目。
追加で書くと `read_only` の誤りになる。更新では、今の値と同じなら変更なしとして通し、違えば `read_only` の誤りになる (読む・書く権限の無い項目は、値によらず同じ `read_only`)。
このように更新と upsert は送られた内容を今のレコードと比べるので、アクセストークンの要求では、書くスコープ (`data.write`) に加えて読むスコープ (`data.read`) も要る。無ければ、何も読まず・何も書かずに 403 `access_denied` になる (batch は、更新・upsert・版を書いた削除が 1 つでもあれば全体)。追加・削除・添付のアップロードは、書くスコープだけでできる。ただし版を書いた削除は今の版と比べるので、読むスコープも要る (「今の版で」の `If-Match: *` は比べないので要らない)。
楽観ロックの無いモジュールでは、読んだ後にほかの人が更新していると `UpdatedAt` などが今の値と違うので `read_only` になる。読み直すか、直す項目だけを送る。

### 値を複数持つ項目

アプリやほかのライブラリが作った項目には、期間 (開始と終了) や金額と通貨のように、1 つの項目で 2 つ以上の列に値を持つものがある。
中の値の名前は、項目の設計が列を宣言している名前 (`[DbColumn(nameof(PeriodFieldData.Start))]` なら `Start`)。登録や設定は要らない。

```json
{ "fields": { "Period": { "Start": "2026-04-01", "End": null } } }
```

- 読むと、中の値の全部が出る。全部が空なら、項目ごと `null`
- 更新で書くと、書いた中の値だけが変わる。`{ "Period": { "End": "2026-05-31" } }` なら `Start` は今のまま。`"Period": null` は、中の値の全部を空にする
- 追加で書かなかった中の値は、その項目の最初の値になる
- `fields` には項目の名前を書く (`Period`)。中の値だけを読むことはできない
- 条件・並び・集計の `groupBy` と `countDistinct` では、中の値を `Period.End` と指す (`Customer.Period.End`・`Items.Period.End` も)。`Period` だけでは誤り。集計の結果の名前も `Period.End`・`countDistinct_Period.End`
- upsert のキーには使えない
- 必須の項目は、`Value` という名前の中の値があればそれが、無ければ中の値のどれか 1 つが要る
- 権限は項目ごとに決まり、中の値の全部に同じに当たる
- JSON の値にできない型の中の値は、読むと出ず、書けない (ほかの中の値を書いても、今の値のまま残る)
- 開始が終了より後でないか、のような項目に独自の検査は画面で動くもので、API では動かない

アプリやほかのライブラリが作った、値が 1 つの項目 (`Value` という名前の値だけを持つもの) は、ほかの項目と同じに値をそのまま書く。
どちらの項目も `sum`・`avg`・`min`・`max` と `dateUnit` を使えるのは、数値や日付の項目から派生したものだけ。
数値や日付の項目から派生して型の違う値を足した項目では、足した値は集計の `groupBy` と `countDistinct` に使えない (条件と並びには使える)。

**項目を作る人へ**: 列を宣言した値は、その項目を読める人の API の応答に出る (画面のデータと同じ)。利用者に見せない値の列は、`[DbColumn(..., IsWriteOnly = true)]` にする。書き込み専用の列を 1 つでも持つ項目は、API では読み書きも条件への指定もできず、説明にも出ない。

## 読む

### 1 件

```bash
curl -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/records/Order/12"
curl -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/records/Order/12?fields=Title,Customer.Name,Items.Product"
```

`fields` を省くと、値の項目の全部と、子の一覧・埋め込みの値の項目の全部を返す。
中身を DB の列に入れる添付は、読むたびにサーバーが中身まで読むので、子の一覧の行と埋め込みでは `fields` に書いたときだけ返る (`Items.Photo`)。`fields` に書けるもの:

| 書き方 | 内容 |
|---|---|
| `Title` | 値の項目 |
| `Customer.Name` | リンクの先の項目 (その先も `Customer.Region.Name`)。画面に置いていなくてもよい |
| `Items` | 子の一覧 (行の値の項目の全部) |
| `Items.Product` / `Items.Parts` | 子の行の項目 / 孫の一覧 |

一覧と埋め込みを辿れるのは 5 段まで。書ける名前は 1000 個まで、1 つの名前の区切りは 20 段まで。

1 回の応答で読む子の行には、合計の上限がある (既定 10000。一覧の応答では全部のレコードの分を合わせる。行の無い一覧と埋め込みも 1 件と数える)。
超えると 400 (`errors` の `code` は `too_many_records`) になるので、`fields` を絞るか `limit` を下げる。

応答の `ETag` ヘッダーは `version` と同じ値。無いレコードと、読む権限の無いレコードは、どちらも 404。

### 一覧

```bash
curl -G -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/records/Order" \
  --data-urlencode 'filter={"field":"Amount","comparison":"greaterThanOrEqual","value":1000}' \
  --data-urlencode 'sort=-OrderedOn,Title' \
  --data-urlencode 'fields=Title,Amount,Customer.Name' \
  --data-urlencode 'limit=200'
```

長い条件は本文に書く (`POST records/{module}/query`)。`sort` と `fields` は文字列でも配列でもよい。

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://example.com/api/v1/records/Order/query" -d '{
    "filter": [
      { "field": "Status", "comparison": "in", "value": ["10", "20"] },
      { "or": [ { "field": "Customer.Name", "comparison": "like", "value": "商事" }, { "field": "IsUrgent", "value": true } ] }
    ],
    "sort": ["-OrderedOn"], "fields": ["Title", "Amount"], "limit": 200 }'
```

```json
{ "records": [ { "module": "Order", "id": "12", "version": "bjM", "fields": { "Title": "机", "Amount": 1200 } } ], "nextCursor": "CfDJ8...", "totalCount": 431 }
```

- `limit`: 省略は 100、上限は 500 (ホストの設定)。モジュールに「一度に読める最大件数」があれば、小さい方。`cursor` を付けた続きの要求で省くと、始めたときの件数
- `sort`: 項目名。`-` を付けると降順。同じ値の行は Id の順。同じ項目を 2 回書くと、先に書いた方だけが効く
- `fields` を省くと値の項目の全部。子の一覧と、中身を DB の列に入れる添付は、`fields` に書いたときだけ返る (子の一覧は行ごとに読むので、件数が多いと遅い。添付は行ごとに中身まで読む)
- `totalCount`: 条件に合う件数。続きの要求では、最初に数えた件数が入る

### 条件

項目の比較 `{ "field", "comparison", "value" }` か、グループ `{ "and": [...] }` (すべて) / `{ "or": [...] }` (どれか)。
グループは入れ子にでき、`"not": true` で否定する (項目の比較にも付けられる)。`filter` に配列を書くと、すべて満たす。

| comparison | 内容 |
|---|---|
| `equal` (省略時) / `notEqual` | 等しい / 等しくない。空の項目は `"value": null` |
| `lessThan` / `lessThanOrEqual` / `greaterThan` / `greaterThanOrEqual` | 大小 |
| `like` | 部分一致 |
| `in` / `notIn` | 値の配列のどれか / どれでもない。配列に `null` は書けない |
| `containsAll` | 子の一覧の行の項目 (`Tags.Name`) に、配列の値の全部が現れる |
| `exists` / `notExists` | 子の一覧 (`Items`・リンクの先なら `Customer.Orders`) に、行がある / 無い。`value` は書かない |
| `similar` | 意味検索の項目に、内容の近い文章を持つ行。`value` に文章を書く。遠い行は、項目の設計の「距離の上限」で除く |

`field` には、リンクの先の項目 (`Customer.Name`) と、子の一覧の行の項目 (`Items.Product` = 当てはまる行がある) も書ける。値を複数持つ項目は、中の値を指す (`Period.End`)。
添付は、名前と大きさを指す (`File.fileName`・`File.fileSize`)。並びにも使えるが、集計には使えない。
読む権限の無い項目での条件・並びは 403。
1 つの要求に書ける項目の比較は 100 個まで、値 (`in`・`notIn`・`containsAll` の配列の値と、意味検索の項目のキーワードの語) は合わせて 1000 個まで (ホストの設定。集計の `withinGroupsOf` の中も合わせる)。`containsAll` があると、名前の先頭の項目 (`Tags.Name` なら `Tags`) がそれと同じ条件について、条件の数と値の数の合計を、`containsAll` の値 1 つにつき 1 回ずつ余分に数える (例: `Tags.Name` の `containsAll` に 3 つ、`Tags.Kind` の `in` に 10 個なら 13 + 3 × (2 + 13) = 58)。超えると 400 (`errors` の `code` は `invalid_query`)。

**空の項目**: 空の項目は、`notEqual`・`notIn`・大小・`like` のどれにも当てはまらず、それを `not` で否定しても当てはまらない。空の行も含めるときは `or` で足す。

```json
{ "or": [ { "field": "Status", "comparison": "notEqual", "value": "20" }, { "field": "Status", "value": null } ] }
```

**子の一覧の行の項目**: `and` (と、配列で並べた条件) の中で同じ一覧を指す条件は、**同じ 1 行**が全部を満たすことを表す。「A の行と B の行の両方がある」は `containsAll` で書く。
`{ "field": "Items.Kind", "comparison": "notEqual", "value": "A" }` は「A でない行がある」、`{ "field": "Items.Kind", "value": "A", "not": true }` は「A の行が無い」。

**項目どうしを比べる**: `value` の代わりに、比べる相手の項目を `otherField` に書く (等しい・等しくない・大小だけ)。型の同じ項目を指す (DB の列の型も同じであること)。どちらかの項目が空なら当たらない。

- 同じレコードの項目どうし。リンクの先の項目 (`Customer.CreditLimit`) とも比べられる。同じ一覧の行の項目どうし (`Items.Shipped` と `Items.Quantity`) なら、同じ行で比べる
- 子の一覧の行の項目 (`field`) と、その一覧を持つレコードの項目 (`otherField`)

```json
[ { "field": "ShippedOn", "comparison": "greaterThan", "otherField": "DueDate" }, { "field": "Items.DeliveredOn", "comparison": "greaterThan", "otherField": "DueDate" } ]
```

**意味検索**: 意味検索の項目には、`similar` (文章) と `like` (空白で区切ったキーワードを全部含む) を使う。`similar` を書いたときは、並びにもその項目を書けて、近い順に並ぶ。

```json
{ "filter": { "field": "Search", "comparison": "similar", "value": "納期が遅れている相談" }, "sort": "Search", "limit": 20 }
```

`similar` は、埋め込みのプロバイダを設定したアプリで、ベクトル検索のできる DB (PostgreSQL の pgvector・SQL Server 2025) のときに使える。使えないときは、理由を付けて 400 を返す。

### 全件を取り出す

`sort` を付けずに読み、`nextCursor` が `null` になるまで `cursor` に渡して続ける。

```bash
CURSOR=""
while :; do
  PAGE=$(curl -s -G -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/records/Order" --data-urlencode "limit=500" --data-urlencode "cursor=$CURSOR")
  echo "$PAGE" | jq -c '.records[]'
  CURSOR=$(echo "$PAGE" | jq -r '.nextCursor // empty')
  [ -z "$CURSOR" ] && break
done
```

- `sort` が無い一覧は Id の順に「最後に返した Id より後」を読むので、途中でレコードが足されたり消えたりしても、残りの行が抜けたり重なったりしない
- `sort` を付けた一覧と Id の無いモジュールはページの番号で続くので、途中の追加・削除で行が抜けたり重なったりすることがある。`limit` は途中で変えられない
- `cursor` は、受け取った人の、同じ `filter`・`sort` の要求だけで使える (違えば `invalid_cursor`)

### 変わった分だけ取り出す

更新日時の項目 (`UpdatedAt`) を持つモジュールは、前回からの変更だけを読める。

1. 取り出しを始める前の時刻を控える
2. `filter={"field":"UpdatedAt","comparison":"greaterThanOrEqual","value":"前回控えた時刻"}` を、`sort` なしで最後まで読む
3. 受け取った側では、id で突き合わせて上書きする (境目のレコードは 2 回来ることがある)
4. 全部終わったら、1 で控えた時刻を次回のために保存する

控える時刻は、保存に時間のかかる処理があるアプリでは数分前にずらす (保存の途中のレコードは、更新日時が付いた後に見えるようになる)。
削除されたレコードは一覧に出ないので、ときどき id だけ (`fields=` に項目を 1 つ) を全件読んで突き合わせる。

### 集計

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://example.com/api/v1/records/Order/aggregate" -d '{
    "filter": { "field": "Status", "value": "20" },
    "groupBy": [ { "field": "Customer" }, { "field": "OrderedOn", "dateUnit": "month" } ],
    "measures": [ { "function": "count" }, { "function": "sum", "field": "Amount" } ],
    "having": [ { "measureIndex": 1, "comparison": "greaterThan", "value": 10000 } ],
    "sort": [ { "target": "measure", "index": 1, "descending": true } ],
    "limit": 50 }'
```

```json
{ "groups": [ { "key": { "Customer": "3", "OrderedOn": "2026-04-01" }, "text": { "Customer": "青空商事" }, "values": { "count": 4, "sum_Amount": 48000 } } ], "totalCount": 120, "groupCount": 18, "limited": false }
```

- `function`: `count` / `countDistinct` / `sum` / `avg` / `min` / `max`。`dateUnit`: `year` / `quarter` / `month` / `week` / `day` / `hour` (キーは期間の始まり)。年度は `groupBy` の `fiscalYearStartMonth`
- `utcOffsetMinutes`: 「UTC で保存する」日時を月や日にまとめるときの時差 (日本は 540)
- `having` / `sort` の番号は `measures` / `groupBy` の何番目か (0 始まり)。グループ数の上限は 1000 (ホストの設定)。`limited` が `true` なら続きがある
- `withinGroupsOf`: 集計する行を、別の集計が返すグループの行だけに絞る。中には `filter`・`groupBy`・`measures`・`having`・`sort`・`limit` を同じ形で書く (`filter` は外側から引き継がない。入れ子にはできない)

金額の多い得意先 10 件の、月ごとの金額:

```json
{
  "groupBy": [ { "field": "Customer" }, { "field": "OrderedOn", "dateUnit": "month" } ],
  "measures": [ { "function": "sum", "field": "Amount" } ],
  "withinGroupsOf": {
    "groupBy": [ { "field": "Customer" } ],
    "measures": [ { "function": "sum", "field": "Amount" } ],
    "sort": [ { "target": "measure", "index": 0, "descending": true } ],
    "limit": 10
  }
}
```

## 書く

### 追加

```bash
curl -i -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://example.com/api/v1/records/Order" -d '{
    "fields": { "Title": "机", "Amount": 1200, "Customer": "3",
      "Items": [ { "fields": { "Product": "天板", "Qty": 1 } }, { "fields": { "Product": "脚", "Qty": 4 } } ] } }'
```

`201 Created`、`Location` ヘッダー、本文は `{ "id": "12", "version": "bjE" }` (書いた人が読めないレコードでは `version` は無い)。

- 書かない項目は DB の列の既定値になる (画面の初期値・スクリプトの初期値は入らない)
- Id を手で入力するモジュールは `fields` に `Id` を書く。複合キーは構成する項目を書く

### 更新と楽観ロック

```bash
curl -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -H 'If-Match: "bjE"' \
  "https://example.com/api/v1/records/Order/12" -d '{ "fields": { "Amount": 1500, "Memo": null } }'
```

- 変わるのは書いた項目だけ。今と同じ値だけなら何も保存しない (版も進まない)。読んだレコードを丸ごと (`module`・`id`・`version` も含めて) 送ってよい
- 楽観ロックのあるモジュールでは、読んだときの版が要る。`If-Match` ヘッダーか、本文の `"version"` に書く。無ければ 428。
  読んだ後にほかの人が変えていたら 409 (`version_conflict`。書いた値の誤りより先に返る)。読み直してからやり直す
- 版に `*` を書くと、今の版で保存する (ほかの人の変更を見ずに、書いた項目を上書きする)
- `If-Match` と本文の `version` の両方を書くなら同じ値にする (違えば 400 `invalid_request`)

### 削除

```bash
curl -X DELETE -H "Authorization: Bearer $TOKEN" -H 'If-Match: "bjE"' "https://example.com/api/v1/records/Order/12"
```

`204 No Content` (本文なし)。

- 版は `If-Match` ヘッダーだけに書く (本文は読まない)。`*` も書ける
- 楽観ロックのあるモジュールでは、論理削除のモジュールの削除にも版が要る (無ければ 428)。物理削除は版が無くてもよい (書けば比べる)
- 楽観ロックの無いモジュールでは `If-Match` は要らない

### 子の一覧

書いた行だけを変える。書いていない行は、そのまま残る。

```json
{ "version": "bjI", "fields": { "Items": [
  { "fields": { "Product": "棚板", "Qty": 2 } },
  { "id": "40", "version": "bjE", "fields": { "Qty": 3 } },
  { "id": "41", "version": "bjE", "delete": true } ] } }
```

- `id` なし = 追加、`id` つき = 更新、`"delete": true` = 削除。行の中の一覧 (孫) も同じ書き方
- できるのは、一覧の設定 (追加・更新・削除) が許す操作だけ。一覧の項目に書く権限が無ければ 403。ほかの親の行・一覧の条件に合わない行の `id` は、無い行と同じ誤りになる
- 親への結び付きと、一覧の条件の固定値はサーバーが入れる。違う値は書けない
- 親の版に `*` を書いた要求では、子の行の版は省ける
- 子の行だけを変えても、親は更新されたことになる (親の版と更新日時が進む)
- 「列に JSON で保存する」一覧と「完全洗い替え」の一覧は、書いた配列が行の全部になる (書かない行は消える)。今と同じ内容なら何も変わらない
- 「完全洗い替え」の一覧は、今の行が 1 回に返せる行数 (既定 1000) を超えていると書けない (`not_allowed`。読めなかった行を消さないため)。その一覧を書かなければ、ほかの項目は保存できる
- 「完全洗い替え」の一覧の行と、「更新行を削除して追加」の一覧で変える行は、保存で作り直されて `id` が変わる。下に一覧の行がある行は作り直せない (`not_allowed`)。参照するだけの一覧は、親と一緒に削除する設定か、作り直しで変わる行の `id` に結び付いているときだけ
- 作り直す行に、その人が読めない項目 (その行だけ読めないときも)・書く権限の無い項目 (値があるとき)・パスワードのハッシュのように読み出しに出ない項目があると、その値を残せないので断る (`not_allowed`)。「列に JSON で保存する」一覧も、今の行に読めない項目があれば断る。同じ内容の送り返しと、「更新行を削除して追加」の一覧への行の追加はできる

埋め込み (ModuleField) は、まだ無ければ追加し、あれば更新する。外す・別のレコードに替えることはできない。

### upsert

相手のシステムのコードなど、値が 1 件に決まる項目で書く。

```bash
curl -X PUT -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  "https://example.com/api/v1/records/Customer/by/Code/C-001" -d '{ "version": "*", "fields": { "Name": "青空商事" } }'
```

- 読んだレコードを丸ごと送るときの `id` は、キーで見つかったレコードのものでなければ誤り
- 無ければ追加 (201。キーの項目にも値が入る。`fields` にキーと違う値は書けない)、1 件なら更新 (200)、2 件以上なら 409 (`duplicate`)
- キーに `Id` を指定できるが、追加になるのは Id を手で入力するモジュールだけ。採番の Id・複合キーの Id で無ければ 404 (`record_not_found`)
- 楽観ロックのあるモジュールは、更新になったときのために版が要る (`*` でよい)。`*` 以外の版を書いて、レコードが無ければ 409
- 探すのは、その人が読めるレコードだけ。読めないレコードに同じ値があると追加になるので、キーの列には DB の一意制約を付けておく (重なれば 409 になる)。同時に 2 つの要求が追加するときも、守るのは一意制約

### batch

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" "https://example.com/api/v1/batch" -d '{
  "operations": [
    { "method": "create", "module": "Customer", "ref": "c", "fields": { "Name": "新しい客" } },
    { "method": "create", "module": "Order", "ref": "o", "fields": { "Title": "机", "Customer": { "ref": "c" } } },
    { "method": "update", "module": "Order", "id": "8", "version": "bjE", "fields": { "Status": "20" } },
    { "method": "upsert", "module": "Product", "key": { "field": "Code", "value": "P-1" }, "version": "*", "fields": { "Name": "天板" } },
    { "method": "delete", "module": "Order", "id": "9", "version": "*" } ] }'
```

応答は操作の順に `{ "results": [ { "id": "31", "version": "bjE", "status": "created" }, ... ] }` (`status` は `created` / `updated` / `deleted`)。

- 全部が成功するか、全部が取り消される。誤りの応答の `operation` は、何番目の操作か (0 始まり)
- `ref` を付けると、後の操作の `id` と、文字の値の項目 (リンクなど) に `{ "ref": "名前" }` と書いて、そのレコードの id を指せる
- 検査と今の内容の読み出しは、全部の操作について保存の前に行う。前の操作で足すレコードを、後の upsert が見つけることはない。同じレコードへの操作は 1 つだけ書く
- 操作の数の上限は 100 (ホストの設定)

## 添付

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" --data-binary @見積.pdf \
  "https://example.com/api/v1/records/Order/files/Attachment?fileName=%E8%A6%8B%E7%A9%8D.pdf"
# { "fileToken": "CfDJ8...", "fileName": "見積.pdf", "fileSize": 20480 }

curl -X PATCH -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -H 'If-Match: "bjE"' \
  "https://example.com/api/v1/records/Order/12" -d '{ "fields": { "Attachment": { "fileToken": "CfDJ8..." } } }'

curl -OJ -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/records/Order/12/files/Attachment"
```

- 本文はファイルの中身そのもの (multipart ではない)。大きさの上限と拡張子は、添付の項目の設計のとおり
- `fileToken` は、アップロードした本人が、同じモジュールの同じ項目に使える。保存に使うか、一時ファイルの掃除で消えると使えなくなる
- ファイルの中身を DB の列に入れる項目は、アップロードせずに、レコードの本文に base64 で書く (子の行・batch・upsert でも同じ)。
  拡張子と大きさ (項目の設定。既定 10 MB) に合わなければ `errors` に場所つきで返る。本文の全体は `MaxRequestBodyBytes` (既定 16 MB = 中身で 12 MB ほど) まで。base64 は中身より 3 割ほど大きくなるので、大きいファイルを受けるアプリはこの上限を上げる

  ```json
  { "fields": { "Photo": { "fileName": "a.png", "content": "iVBORw0KGgo..." } } }
  ```
- 入れ方を取り違えると 400 (`not_allowed`)。`message` に正しい入れ方が入る
- ダウンロードは `Range` と `If-None-Match` に対応する

## アプリの説明 (メタデータ)

どんなモジュールと項目があり、何を書いてよいかを返す。画面のデザインから作るので、デザインを変えれば説明も変わる。

```bash
curl -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/modules"
curl -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/modules/Order"
```

```json
{
  "name": "Order", "title": "受注", "url": { "list": "/Order", "detail": "/Order/{Id}" },
  "canRead": true, "canCreate": true, "canUpdate": true, "canDelete": true, "idInput": "auto", "versioned": true,
  "fields": [
    { "name": "Id", "type": "id", "readOnly": true, "search": true },
    { "name": "Title", "label": "件名", "type": "text", "required": true, "search": true, "maxLength": 50 },
    { "name": "Amount", "label": "金額", "type": "number", "search": true, "min": 0, "decimals": 0 },
    { "name": "Status", "type": "select", "search": true, "candidates": [ { "value": "10", "text": "進行中" }, { "value": "20", "text": "完了" } ] },
    { "name": "Customer", "type": "link", "search": true, "link": { "module": "Customer", "valueField": "Id", "displayField": "Name" } },
    { "name": "Items", "type": "list", "list": { "module": "OrderItem", "canCreate": true, "canUpdate": true, "canDelete": true, "presetFields": [ "OrderId" ] } }
  ]
}
```

- **レコードを持つモジュールだけ**: この API で読み書きできるものの説明なので、画面だけのモジュールは出ない (404)
- **その人が使えるものだけ**: 使えないモジュールは 404 で、リンク先や一覧の相手としても出ない。レコードによらず読めない項目は出ない。DB の表と列の名前・スクリプトも出ない
- `fields` の項目は、レコードの応答の `fields` と同じ (加えて `Id` と、`readable` が `false` の項目)
- 追加だけできて読めないモジュール (`canRead` が `false`) では、書ける項目だけが出る
- 当てはまらない属性は省かれる (`false` と無しは同じ)

モジュール:

| 属性 | 内容 |
|---|---|
| `title` / `url` | 業務での呼び名 / レコードを画面で開く URL (`detail` の `{Id}` にレコードの id を入れる)。画面の無いモジュールには `url` が無い。一覧だけのページなら `detail` が、詳細だけのページなら `list` が無い |
| `canRead` / `canCreate` / `canUpdate` / `canDelete` | できる操作 (設計と、現在のユーザーの権限) |
| `conditional` | 更新・削除できるかが、レコードの内容でも変わる |
| `idInput` | Id の決まり方。`auto` = 採番 / `manual` = 追加するときに `fields` の `Id` に書く / `composite` = `idFields` の値をつなぐ (読めない項目の名前は省かれる) / `none` = Id が無い |
| `versioned` | 楽観ロックがある (更新に `version` が要る) |
| `maxReadCount` | 一度に読める最大件数 |

項目:

| 属性 | 内容 |
|---|---|
| `type` | `id` `text` `html` `markdown` `color` `number` `boolean` `date` `time` `datetime` `datetimeoffset` `select` `radio` `link` `password` `json` `object` (値を複数持つ項目) `file` `list` `module` `textsearch` `other` (値の書き方が決まっていない項目。コネクターの添付など。値は読めるが書けない) |
| `label` | 画面での名前 |
| `required` | 空にできない (追加では必ず書く) |
| `readOnly` / `createOnly` | 書けない / 追加のときだけ書ける |
| `readable: false` | 値は読めない (パスワード・意味検索の項目) |
| `conditional` | 読める・書けるかが、レコードの内容でも変わる |
| `search` | 条件 (`filter`) と並び (`sort`) に使える。`textsearch` は `like` と `similar`、`list` は `exists` と `notExists` だけ (行の項目は `Items.Product` と指す)、`file` は `File.fileName`・`File.fileSize` と指す |
| `maxLength` / `multiline` / `min` / `max` / `decimals` | 文字数・複数行・範囲・小数の桁数 |
| `utc` | 日時と時刻を UTC で持つ |
| `candidates` | 入れられる値の全部 (`value` を書く) |
| `link` | 値は `module` の `valueField` の値。画面には `displayField` が出る。読めない項目の名前は省かれる |
| `list` | 子の一覧。`canCreate` / `canUpdate` / `canDelete`、`wholeReplace` (書いた配列が行の全部になる)、`presetFields` (サーバーが値を入れるので書かなくてよい行の項目。値を複数持つ項目の一部なら `Money.Currency`。読めない項目の名前は省かれる)、`fields` (行を親の列に JSON で持つ一覧だけ。それ以外は `module` の説明を見る) |
| `module` | 埋め込んだレコードのモジュール |
| `file` | `maxSize` (バイト)・`extensions`・`content` (`true` = 中身を本文に書く。一覧・子の一覧の行・埋め込みでは、`fields` に書いたときだけ返る / `false` = 先にアップロードする) |
| `keys` | JSON の項目に書けるキーと、同じ値を持つ項目 |
| `members` | `object` の項目の中の値。`name`・`type`・`required` など。条件と並びでは `項目名.name` と指す |

`GET me` は `{ "user": { "id", "name" }, "client", "scopes", "app", "timeZone", "utcOffset", "apiVersion" }`。つながったか・誰として動いているかの確認に使う。

この 4 つの口の応答には `ETag` が付く。`If-None-Match` に書いて送ると、内容が同じなら 304 (本文なし) が返る。
内容は人によって違うので、別の人の応答を使い回さない (`Cache-Control: private, no-cache`)。

### OpenAPI

```bash
curl -H "Authorization: Bearer $TOKEN" "https://example.com/api/v1/openapi.json?modules=Order,Customer" -o openapi.json
```

OpenAPI 3.1 の文書。モジュールごとの口 (`/records/Order` など) と、作成・更新・応答のスキーマ (必須・文字数・範囲・候補・読み取り専用)、条件・並び・集計の書き方と例 (`api.Filter`・`api.Query`・`api.Aggregate`) が入り、クライアントのコードの生成や API のツールに使える。

- `modules` を省くと、使えるモジュールの全部。モジュールが多いアプリでは大きくなるので、使うものだけを指定する
- OpenAPI 3.1 を取り込めない道具 (Power Automate など) では、HTTP の要求を送る部品で口を直接呼ぶ
- 取り込める操作の数に上限のある道具では、`?modules=` で使うモジュールだけに絞る
- できない操作と書けない項目は、トークンの持ち主の権限で決まる。生成したコードを使う人と同じ権限で取る
- スキーマの名前と `operationId` は英数字だけ。名前にそれ以外の文字があれば `_x53D7` のような符号になる

## エラー

本文は RFC 9457 の `application/problem+json`。プログラムでは `code` で見分ける (`detail` と `message` は人が読む文で、変わることがある)。

```json
{
  "type": "about:blank", "title": "Bad Request", "status": 400,
  "detail": "正しくない値があります。errors を見てください。", "code": "validation_failed", "requestId": "0HN7...",
  "errors": [ { "path": "Items[0].Qty", "code": "out_of_range", "message": "値が範囲 (1 ～ ) の外です。" } ]
}
```

| 状態 | code | 内容 |
|---|---|---|
| 400 | `validation_failed` | 指定か値の誤り。見つかった誤りの全部が `errors` に入る |
| 400 | `invalid_request` | 本文が JSON でない・`If-Match` の書き方の誤り・`If-Match` と本文の `version` が違う |
| 400 | `invalid_cursor` | `cursor` が使えない |
| 400 | `rejected` | 保存・読み出しをアプリが断った (理由は `detail`) |
| 403 | `access_denied` | 権限が無い |
| 404 | `module_not_found` / `record_not_found` / `unknown_field` | 無い、または読めない (`unknown_field` は添付の口の項目名) |
| 405 | `method_not_allowed` | そのモジュールでは追加・更新・削除ができない設定 |
| 409 | `version_conflict` | 読んだ後に変更された。読み直してやり直す |
| 409 | `duplicate` | 一意の値が重なった・upsert のキーに 2 件以上当たった |
| 413 | `too_large` | 本文・ファイル・操作の数が上限を超えた |
| 428 | `version_required` | 版が要る |
| 500 | `server_error` | サーバーの失敗。原文は出さない (サーバーのログに `requestId` と一緒に残る) |
| 元の状態 | `unreverted` | 保存は失敗したが、`unreverted` に並ぶレコードへの書き込みは残っている (トランザクションに入らない外部サービスのデータソース) |

`errors` の `code`: `required` / `invalid_type` / `invalid_value` / `too_long` / `out_of_range` / `not_in_candidates` / `unknown_field` / `unknown_property` / `read_only` / `not_allowed` / `record_not_found` / `version_required` / `unknown_ref` / `invalid_file_token` / `invalid_query` / `too_many_records` / `too_large` (本文に書いた添付の中身が、項目の大きさの上限を超えた)。

401 (トークンが無い・期限切れ) と、スコープ不足の 403 は、認証の側 (ホスト) が返す。更新・upsert・版を書いた削除に読むスコープ (`data.read`) が無いときの 403 だけは、この API が `access_denied` で返す (足りないスコープは `detail` に書く)。

保存の前に見るのは、必須・文字数・数値の範囲・候補・追加後の変更禁止・子の一覧の設定。画面のスクリプトで書いた検査は動かないので、API からも守りたい規則は DB の制約か、保存時に動く処理 (ExecuteSql など) に置く。
DB の制約の違反のうち、見分けて返すのは一意制約 (409 `duplicate`) だけ。それ以外 (NOT NULL・CHECK・外部キー) の違反は 500 `server_error` になる (保存は取り消される。原文は返さず、サーバーのログに出る)。

## 監査ログ

[監査ログ](AuditLog.md) を使うアプリでは、画面の操作と同じ形で残る。対象のレコードと件数、失敗の `code` と理由、つないだクライアント (`Client=`) が入る。分類は Controller のアクションの `[Audit]` で付ける。

## ホストの結線

```csharp
builder.Services.AddDataProtection();              //続きの位置 (cursor) と添付の札 (fileToken) の保護
builder.Services.AddSingleton(new RestApiOptions
{
    IsUniqueViolation = e => e is PostgresException { SqlState: "23505" },   //DB の一意制約の違反 (例外の型は DB ごと)
    ShowServerErrorDetail = builder.Environment.IsDevelopment(),
    ApplicationName = "受注管理",                                           //GET me と OpenAPI に出すアプリの名前
});
//リクエストのユーザーの権限を持つ ModuleDataIO で作る
builder.Services.AddScoped(sp =>
{
    var data = sp.GetRequiredService<DataService>();
    return new RestApiService(data.ModuleDataIO, data.TemporaryFileManager, designData, sp.GetRequiredService<RestApiOptions>(), sp.GetService<ILogger<RestApiService>>(),
        new PageLinkUrlResolver());   //画面の URL の作り方 (IPageLinkUrlResolver。省くと設計のまま)
});
```

```csharp
[ApiController, Route("api/v1"), Authorize(Policy = OAuthServer.ReadPolicy)]
public class RecordsController(RestApiService api) : ControllerBase
{
    [HttpGet("records/{module}"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> List(string module) => api.GetRecordsAsync(HttpContext, module);

    [HttpPost("records/{module}/query"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Query(string module) => api.QueryRecordsAsync(HttpContext, module);

    [HttpPost("records/{module}/aggregate"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Aggregate(string module) => api.AggregateAsync(HttpContext, module);

    [HttpGet("records/{module}/{id}"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Get(string module, string id) => api.GetRecordAsync(HttpContext, module, id);

    [HttpGet("records/{module}/{id}/files/{field}"), Audit(AuditCategory.Export)]
    public Task<IActionResult> Download(string module, string id, string field) => api.DownloadFileAsync(HttpContext, module, id, field);

    [HttpGet("me"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Me() => api.GetMeAsync(HttpContext);

    [HttpGet("modules"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Modules() => api.GetModulesAsync(HttpContext);

    [HttpGet("modules/{module}"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> Module(string module) => api.GetModuleAsync(HttpContext, module);

    [HttpGet("openapi.json"), Audit(AuditCategory.DataRead)]
    public Task<IActionResult> OpenApi() => api.GetOpenApiAsync(HttpContext);
}

[ApiController, Route("api/v1"), Authorize(Policy = OAuthServer.WritePolicy)]
public class RecordWritesController(RestApiService api) : ControllerBase
{
    [HttpPost("records/{module}"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Create(string module) => api.CreateRecordAsync(HttpContext, module);

    [HttpPatch("records/{module}/{id}"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Update(string module, string id) => api.UpdateRecordAsync(HttpContext, module, id);

    [HttpPut("records/{module}/by/{field}/{value}"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Upsert(string module, string field, string value) => api.UpsertRecordAsync(HttpContext, module, field, value);

    [HttpDelete("records/{module}/{id}"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Delete(string module, string id) => api.DeleteRecordAsync(HttpContext, module, id);

    [HttpPost("batch"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Batch() => api.BatchAsync(HttpContext);

    [HttpPost("records/{module}/files/{field}"), Audit(AuditCategory.DataWrite)]
    public Task<IActionResult> Upload(string module, string field) => api.UploadFileAsync(HttpContext, module, field);
}
```

- アクションの引数に本文を受け取らない (`[FromBody]` を書かない)。本文はライブラリが読む
- Cookie での認証を認めるなら、書くアクションに CSRF の対策が要る。アクセストークンだけで認証するなら要らない
- 複数インスタンスでは Data Protection の鍵を共有する (共有しないと、別のインスタンスが出した `cursor` と `fileToken` が使えない)

### RestApiOptions

| 項目 | 既定 | 内容 |
|---|---|---|
| `DefaultLimit` / `MaxLimit` | 100 / 500 | 一覧の件数の既定と上限 |
| `MaxChildRecords` | 1000 | 1 レコードと一緒に返す子の一覧の行数の上限 (一覧ごと)。「完全洗い替え」の一覧を書ける行数の上限でもある |
| `MaxTotalChildRecords` | 10000 | 1 回の応答で読む子の行の合計の上限 |
| `MaxGroups` | 1000 | 集計のグループ数の上限 |
| `MaxFilterConditions` | 100 | 1 つの要求の条件に書ける、項目の比較の数の上限 |
| `MaxFilterValues` | 1000 | 1 つの要求の条件に書ける値の数の合計の上限 (`in`・`notIn`・`containsAll` の配列の値と、意味検索の項目のキーワードの語)。値は 1 つずつ SQL のパラメータになるので、DB のパラメータの数の上限 (SQL Server は 2100) に収まる数にする。`containsAll` があると、名前の先頭の項目 (`Tags.Name` なら `Tags`) がそれと同じ条件について、条件の数と値の数の合計を、`containsAll` の値 1 つにつき 1 回ずつ余分に数える (値ごとの条件に展開され、同じ一覧のほかの条件がその数だけ複製される) |
| `MaxBatchOperations` | 100 | batch の操作の数の上限 |
| `MaxRequestBodyBytes` | 16 MB | JSON の本文の大きさの上限 (本文に書く添付の base64 を含む) |
| `FiscalYearStartMonth` | 1 | 集計の年度の開始月の既定 |
| `IsUniqueViolation` | なし | 例外が一意制約の違反かを見分ける関数。渡さないと、重なりは 500 になる |
| `ApplicationName` | なし | `GET me` と OpenAPI に出すアプリの名前 |
| `ShowServerErrorDetail` | false | サーバーの失敗の原文を応答に出す (開発環境だけ) |
