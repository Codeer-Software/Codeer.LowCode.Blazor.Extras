## Design

**TypeFullName:** `Codeer.LowCode.Blazor.Extras.Designs.ApiClientFieldDesign`

**外部ライブラリ:** `Codeer.LowCode.Blazor.Extras`

API・MCP につなぐプログラム (夜間のバッチ・ほかの業務システムなど、人がログインしないもの) を、アプリの画面で登録するフィールド。1 行 = 1 つのプログラムのモジュールに置く。
詳細画面では「ID と秘密を発行」のボタンになり、押すと行を保存して、つなぐのに要る トークンの URL・クライアント ID・秘密 を 1 回だけ表示する。

- **モジュールはセットアップで作る** (手で組まない):
  - メニュー: Tools > API クライアントのセットアップ
  - CLI (headless): `<designer.exe> api-client-setup "<projectDir>" [--module-name ApiClient] [--table api_clients] [--data-source <name>] [--user-name-field <表示名フィールド>] [--admin-field <管理者を表す BooleanField>] [--no-pageframe] [--ddl-out "<path.sql>"]`
  - 動くユーザーのリンク先は、アプリ設定 (app.clprj) のログインユーザーのモジュール (`CurrentUserModuleDesignName`)。選べない。未設定ならセットアップはエラーになるので、先に設定する
- **このモジュールに書ける人は、好きなユーザーとして動くプログラムを作れる。** モジュールの UserWriteCondition で、書ける人を管理者だけに絞る。
  `--admin-field` を省いたときの条件は「誰も満たさない」なので、管理者の条件に変える。管理者かどうかの項目を本人が書き換えられないことも確かめる
- **読める人も管理者だけに絞る** (UserReadCondition)。絞らないと、連携の名前・動くユーザー・クライアント ID をログインした全員が読める (秘密のハッシュは誰にも出ない)。
  `--admin-field` を指定すると UserWriteCondition と同じ条件が入る。省いたときは空 (全員が読める) なので、管理者の条件を入れる
- **動くユーザー**: 連携ごとに専用のユーザーを作り、要る権限だけを付ける。管理者を選ばない (秘密が漏れると、API からこのモジュールも書き換えられる)
- **秘密**は画面が作り、サーバーへはハッシュだけを送る。後から見ることはできない。無くしたら作り直す
- **止める**: 「有効」をオフにするか、行を削除する。発行済みのアクセストークンも次の要求から使えない
- **作り直す**: ID は変わらず秘密だけが替わる。前の秘密と、それで取ったアクセストークンはすぐ使えなくなる。止めずに入れ替えるなら、同じユーザーでもう 1 行登録し、相手を切り替えてから古い行を止める
- ボタンを押すとモジュール全体が保存される (SubmitButtonField と同じ)。一覧・表示専用の画面ではボタンを出さない
- つなぐ側の手順 (C# の例) とサーバーの有効化は、レコード API と MCP の仕様 (`_specs/RestApiAndMcp.md`)

### プロパティ

> 共通プロパティ（Name）は [_FieldCommon.md](_FieldCommon.md) を参照。IgnoreModification / OnValidateInput / フォーカス系はデザイナ非表示。

| プロパティ | 型 | デフォルト | 説明 |
|---|---|---|---|
| `NameField` | string | `""` | プログラムの名前のフィールド (必須) |
| `UserField` | string | `""` | どのユーザーとして動くか。ログインユーザーモジュールへの LinkField で、値は Id (必須) |
| `AllowWriteField` | string | `""` | 書き込みを許すか。BooleanField (必須)。オフなら読むだけ。オンでも、サーバーの設定がその口に許している範囲まで |
| `IsEnabledField` | string | `""` | 有効か。BooleanField (必須) |
| `ClientIdField` | string | `""` | クライアント ID の TextField (必須)。値は発行のときに入り、画面では表示専用になる。列には一意制約を付ける |
| `DbColumnSecretHash` | string | `""` | 秘密のハッシュの列 (書き込み専用。TEXT。必須) |
| `IssueText` | string | `"ID と秘密を発行"` | 発行するボタンの文字 |
| `ReissueText` | string | `"秘密を作り直す"` | 作り直すボタンの文字 |
| `ReissueConfirmMessage` | string | `"秘密を作り直すと、今の秘密でつないでいるプログラムはすぐに使えなくなります。よろしいですか？"` | 作り直す前の確認 |
| `Variant` | ButtonVariant | `OutlinePrimary` | ボタンの色と形 |

### デザインチェック

| 番号 | 内容 |
|---|---|
| `ApiClientFieldDesign:1` | 必須の設定が空 |
| `ApiClientFieldDesign:2` | `UserField` が、ログインユーザーモジュールの Id へのリンクでない |
| `ApiClientFieldDesign:3` | モジュールの UserWriteCondition が空 (誰でも登録できる) |
| `ApiClientFieldDesign:4` | アプリに 2 つ以上ある |
| `ApiClientFieldDesign:5` | 表の無いモジュール・クエリのモジュールに置いている (SQL のデータソースの表が要る) |

### JSON例

```json
{
  "NameField": "Name",
  "UserField": "User",
  "AllowWriteField": "AllowWrite",
  "IsEnabledField": "Enabled",
  "ClientIdField": "ClientId",
  "DbColumnSecretHash": "secret_hash",
  "Name": "Issue",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.ApiClientFieldDesign"
}
```

## Script

スクリプトから使うメンバーは無い。クライアント ID は `ClientIdField` のフィールドの `Value` で読める。
