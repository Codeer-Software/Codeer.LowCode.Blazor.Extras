## Design

**TypeFullName:** `Codeer.LowCode.Blazor.Extras.Designs.ApiAccessFieldDesign`

**外部ライブラリ:** `Codeer.LowCode.Blazor.Extras`

外から (REST API・MCP) のアクセスを、人ごとに許す設定。ログインユーザーのモジュールに置く (1 行 = 1 人)。アプリに 1 つだけ。
許可は、役割に指定した BooleanField の値で決まる。詳細画面では、キー (クライアント ID と秘密) を発行する・秘密を作り直すボタンになる。

- **役割は、使うものだけ指定する。** 指定しない (空の) 役割は、誰にも許さない。書き込みの役割が空なら、誰も読むだけ
- つなぎ方 (キー・ログイン) と口 (REST・MCP) は 1 つずつ要る
- 同じ BooleanField を複数の役割に指定してよい (ログインと MCP に同じ項目を指定すれば、チェック 1 つで両方を許す)
- キーの役割を指定しなければ、クライアント ID の項目と秘密の列は要らない。発行のボタンは出ない

- **セットアップで足す** (手で組まない):
  - メニュー: Tools > API アクセス許可のセットアップ
  - CLI (headless): `<designer.exe> api-access-setup "<projectDir>" [--admin-field <管理者を表す BooleanField>] [--items key,login,rest,mcp,write] [--ddl-out "<path.sql>"]`
  - `--items` で、人ごとに許可するものを選ぶ (`key` = キー、`login` = ログイン、`rest` = REST API、`mcp` = MCP、`write` = 書き込み。カンマ区切り)。省くと全部。選ばなかったものは項目を作らず、誰にも使わせない。つなぎ方 (`key`・`login`) と口 (`rest`・`mcp`) は 1 つずつ要る
  - 例: MCP を読むだけで使わせるアプリは `--items login,mcp`。足すチェックは `AllowMcp` の 1 つだけになる
  - 足す先は、アプリ設定 (app.clprj) のログインユーザーのモジュール (`CurrentUserModuleDesignName`)。選べない。未設定ならセットアップはエラーになるので、先に設定する
  - モジュールは作らない。レイアウト・PageFrame・UserWriteCondition にも触らない。ユーザーの詳細のレイアウトに、足された許可の項目と、キーを使うなら `ApiClientId` と `ApiAccess` を置く
  - DDL は自動実行されない。`--ddl-out` に書き出して流す
- **許可の項目を本人が書き換えられると、自分に許可を出せる。** 許可のチェックとキーの発行は、セットアップが足す PermissionField (`ApiAccessPermission`) の書き込み条件で、管理者だけに絞る。
  `--admin-field` を指定すると、その項目がオンの人だけが書ける条件が入る。省いたときの条件は「誰も満たさない」なので、管理者だけが満たす条件に変える
- **書き込み条件は、操作する人の項目 (`CurrentUser.〜`) だけで書く。** 行の値を見る条件 (`CurrentUser` を付けない `IsAdmin.Value == true` や、行の条件を Or で混ぜたもの) は守りにならず、デザインチェックのエラーになる。新しい行では素通しになるので、許可を付けたユーザーを追加できる。「その行が管理者か」という意味にもなり、管理者の行の許可とキーを誰でも書ける
- **書き込み条件が見る項目 (管理者の印) も、同じ条件で守る。** 守らないと、本人が自分を管理者にしてから許可を出せる。セットアップは、`--admin-field` で指定したフィールドを `ApiAccessPermission` の対象に入れる。条件を自分で書くときは、条件が見る項目も対象に足す (守られていなければデザインチェックのエラーになる)
- **`ApiAccessPermission` に読み取り条件を付けない。** 読み取り条件を持つ PermissionField は、ログインユーザーのモジュールには置けない (デザインチェックのエラーになる)
- 守るのはこの項目だけなので、本人が自分の行 (名前・パスワードなど) を編集できる設計のまま置ける
- **ほかの人の行を書けるのは管理者だけにする。** モジュールの行の書き込み条件 (DataWriteCondition) などで、一般の利用者が書けるのは自分の行だけにする。
  ほかの人のパスワードやログイン名 (外部ログインの名前・二要素認証の宛先も) を書き換えられると、その人としてログインできる。管理者としてログインすれば、許可も出せる。
  API を使わないアプリでも要る守りで、デザインチェックは見ない
- **デザインチェックが見ないもの** (設計で気を付ける):
  - 条件が見る項目がリンクの先にあるとき (`CurrentUser.Role.IsAdmin.Value`)、確かめるのはリンクの項目 (`Role`) まで。リンク先のモジュール (役割) も、管理者だけが書けるようにする
  - 管理者の印を、JSON の項目の中の項目にしない。書けるかどうかは親の JSON の項目で決まり、除外モードの PermissionField で親を除外していても、チェックは気付かない
  - 許可の列・秘密の列・管理者の印の列を、別のフィールドや、同じ表を見る別のモジュールから書けるようにしない
  - SQL を実行する項目 (ExecuteSqlField) でユーザーの表を更新するなら、実行できる人も絞る
- **つなぐには、つなぎ方と口の両方の許可が要る**: キーかログイン × REST か MCP。どれも入っていない人は、外からはつなげない
- **このフィールドを置いていないアプリ**では、人ごとには絞らない。ログインできる人は誰でも、外から全部の口で読み書きできる。キーは使えない
- **キーは、その行の人の権限で動く。** 1 人に 1 つ。人がログインしない相手 (夜間のバッチ・ほかの業務システム) には、その連携のためのユーザーを作り、要る権限だけを付けて、キーを発行する。管理者のユーザーのキーを使わない (秘密が漏れると、API から許可の項目も書き換えられる)
- **許可を書ける人 (管理者) は、ほかの人のキーを発行して、その人として動ける。** それを任せられる人だけにする
- **秘密**は画面が作り、サーバーへはハッシュだけを送る。発行の直後に、トークンの URL・クライアント ID・秘密 を 1 回だけ表示する。後から見ることはできない。無くしたら作り直す
- キーを発行済みのユーザーをコピーして作ったユーザーには、キーは写らない。新しいユーザーで発行する。許可のチェックは写るので、要らないものは外す
- **止める**: チェックを外す。発行済みのアクセストークンにも次の要求から効く
- **作り直す**: ID は変わらず秘密だけが替わる。前の秘密と、それで取ったアクセストークンはすぐ使えなくなる。止めずに入れ替えるなら、同じ権限のユーザーをもう 1 人作ってキーを発行し、相手を切り替えてから古い方を止める
- ボタンを押すとモジュール全体が保存される (SubmitButtonField と同じ)。一覧・表示専用の画面ではボタンを出さない
- つなぐ側の手順 (C# の例) とサーバーの有効化は、レコード API と MCP の仕様 (`_specs/RestApiAndMcp.md`)

### セットアップが足すもの

全部を選んだとき (`--items` を省いたとき) に足すもの。

| フィールド | 型 | 列 | 内容 |
|---|---|---|---|
| `AllowApiKey` | BooleanField | `allow_api_key` | キーでのアクセスを許可 |
| `AllowApiLogin` | BooleanField | `allow_api_login` | ログインでのアクセスを許可 |
| `AllowRestApi` | BooleanField | `allow_rest_api` | REST アクセスを許可 |
| `AllowMcp` | BooleanField | `allow_mcp` | MCP アクセスを許可 |
| `AllowApiWrite` | BooleanField | `allow_api_write` | 書き込みを許可 |
| `ApiClientId` | TextField | `api_client_id` (一意の索引を張る) | クライアント ID。`TextEditEmptyType` は `Null` (長さ 0 の文字で保存すると、2 人目で一意の索引に当たる) |
| `ApiAccess` | ApiAccessField | `api_secret_hash` | キーを発行するボタン |
| `ApiAccessPermission` | PermissionField | (無し) | 足したほかの項目の全部と、`--admin-field` で指定したフィールドを書ける人 (書き込み条件だけ) |

- 選ばなかった許可の項目は足さず、ApiAccessField のその役割を空にする
- キーを選ばなければ、`ApiClientId`・秘密の列 (`api_secret_hash`)・一意の索引を作らない
- つなぎ方も口も 1 つずつなら、つなぎ方の項目 (`AllowApiKey`・`AllowApiLogin`) は足さず、口の項目をつなぎ方の役割にも指定する (`--items login,mcp` なら `AllowLoginField` と `AllowMcpField` の両方が `AllowMcp`)

ApiAccessField が既にあれば何もしない。同じ名前のフィールドが既にあれば、何も書かずにエラーになる。

### プロパティ

> 共通プロパティ（Name）は [_FieldCommon.md](_FieldCommon.md) を参照。IgnoreModification / OnValidateInput / フォーカス系はデザイナ非表示。

| プロパティ | 型 | デフォルト | 説明 |
|---|---|---|---|
| `AllowKeyField` | string | `""` | キー (クライアント ID と秘密) でのアクセスを許すか。BooleanField。空なら、キーは誰にも使わせない |
| `AllowLoginField` | string | `""` | ログインして許可するアクセスを許すか。BooleanField。空なら、誰にも使わせない |
| `AllowRestField` | string | `""` | REST API へのアクセスを許すか。BooleanField。空なら、誰にも使わせない |
| `AllowMcpField` | string | `""` | MCP へのアクセスを許すか。BooleanField。空なら、誰にも使わせない |
| `AllowWriteField` | string | `""` | 書き込みを許すか。BooleanField。オフなら読むだけ。空なら、誰も読むだけ |
| `ClientIdField` | string | `""` | クライアント ID の TextField (`AllowKeyField` を指定したときは必須)。値は発行のときに入り、画面では表示専用になる。列には一意制約を付け、フィールドの `TextEditEmptyType` は `Null` にする |
| `DbColumnSecretHash` | string | `""` | 秘密のハッシュの列 (書き込み専用。TEXT。`AllowKeyField` を指定したときは必須) |
| `IssueText` | string | `"ID と秘密を発行"` | 発行するボタンの文字 |
| `ReissueText` | string | `"秘密を作り直す"` | 作り直すボタンの文字 |
| `ReissueConfirmMessage` | string | `"秘密を作り直すと、今の秘密でつないでいるプログラムはすぐに使えなくなります。よろしいですか？"` | 作り直す前の確認 |
| `Variant` | ButtonVariant | `OutlinePrimary` | ボタンの色と形 |

### デザインチェック

| 番号 | 内容 |
|---|---|
| `ApiAccessFieldDesign:1` | `AllowKeyField` を指定しているのに、`ClientIdField` か `DbColumnSecretHash` が空 |
| `ApiAccessFieldDesign:2` | ログインユーザーのモジュールに置いていない |
| `ApiAccessFieldDesign:3` | 書ける人を絞っていない項目がある (項目ごとに 1 件)。見るのは、役割に指定した許可の項目・`ClientIdField` の項目・ApiAccessField 自身と、それらを守る条件が見る `CurrentUser` の項目 (管理者の印。`Id` は除く)。`CurrentUser` の項目だけを見る書き込み条件を持つ PermissionField の対象にする。行の値を見る条件は守りに数えない。モジュールの UserWriteCondition に有効な条件があれば、指摘しない |
| `ApiAccessFieldDesign:4` | アプリに 2 つ以上ある |
| `ApiAccessFieldDesign:5` | 表の無いモジュール・クエリのモジュールに置いている (SQL のデータソースの表が要る) |
| `ApiAccessFieldDesign:6` | つなぎ方 (`AllowKeyField`・`AllowLoginField`) か、口 (`AllowRestField`・`AllowMcpField`) が 1 つも無い |

### JSON例

全部の役割を使う:

```json
{
  "AllowKeyField": "AllowApiKey",
  "AllowLoginField": "AllowApiLogin",
  "AllowRestField": "AllowRestApi",
  "AllowMcpField": "AllowMcp",
  "AllowWriteField": "AllowApiWrite",
  "ClientIdField": "ApiClientId",
  "DbColumnSecretHash": "api_secret_hash",
  "Name": "ApiAccess",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.ApiAccessFieldDesign"
}
```

ログインした人に MCP を読むだけで使わせる (チェック 1 つ):

```json
{
  "AllowLoginField": "AllowMcp",
  "AllowMcpField": "AllowMcp",
  "Name": "ApiAccess",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.ApiAccessFieldDesign"
}
```

## Script

スクリプトから使うメンバーは無い。クライアント ID と許可は、それぞれのフィールドの `Value` で読める。
