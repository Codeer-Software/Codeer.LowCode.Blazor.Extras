## Design

**TypeFullName:** `Codeer.LowCode.Blazor.Extras.Designs.RichTextFieldDesign`

**外部ライブラリ:** `Codeer.LowCode.Blazor.Extras`

書式付きテキスト（太字・箇条書き・リンク等）をリッチテキストエディタで入力し、HTML 文字列として DB カラムに保存する値フィールド。`ValueFieldDesignBase` を継承し、値の型は `string`（HTML マークアップ）。

> 表示専用で HTML を出すだけなら [MarkupStringField](MarkupStringField.md)（core）。ユーザーに書式付きで**入力**させたいときに RichTextField を使う。

### C# クラス定義 (真実の源)

このフィールドは外部ライブラリ `Codeer.LowCode.Blazor.Extras` で定義されている。`ValueFieldDesignBase` を継承する。

### プロパティ

> 共通プロパティ（Name, IgnoreModification, OnValidateInput）は [_FieldCommon.md](_FieldCommon.md) を参照。
> 値フィールド共通プロパティ（DisplayName, IsRequired, OnDataChanged）は [_FieldCommon.md](_FieldCommon.md) の「ValueFieldDesignBase」を参照。

| プロパティ | 型 | デフォルト | 説明 |
|---|---|---|---|
| `DbColumn` | string | `""` | HTML 文字列を保存する DB カラム名。 |
| `MentionListField` | string | `""` | メンションの候補の行を持つ一覧フィールド (同じモジュールの ListField) の名前。**空でなければメンションを使う** (空 = 使わない。有効・無効の設定は別に無い)。下の「メンション」。 |
| `MentionDisplayNameField` | string | `""` | 一覧が読むモジュールのフィールド名。候補の表示名として出す (メンションを使うなら必須)。 |
| `MentionDisplayNameSubField` | string | `""` | 一覧が読むモジュールのフィールド名。表示名の横に補助で小さく出す (メールアドレス・所属など)。絞り込みにも使い、表示名が空の人はこの値で出す。空なら出さない。 |
| `MentionMailField` | string | `""` | メンションされた人へ送るメールの文面にする MailField (同じモジュール) の名前。空 = 通知しない。下の「通知メール」。 |
| `MentionMailAddressField` | string | `""` | 一覧が読むモジュールのフィールド名。宛先のメールアドレス (通知メールを使うなら必須)。 |
| `MentionNotifiers` | object | `{ "Items": [] }` | メール以外の届け方 (Teams など) の一覧。`Items` の要素は `{ "Name": 届け方の名前, "AddressField": 宛先の項目 }`。空 = 使わない。下の「メール以外の届け方」。 |

### メンション

本文の中で `@` を打つと候補が出て、選んだ人を本文に埋め込める (「全員」も選べる)。`MentionMailField` を設定すれば、新しくメンションされた人へメールで通知する (下の「通知メール」)。ホストに届け方が入っていれば、メール以外 (Teams など) でも通知できる (下の「メール以外の届け方」)。アプリの中の通知のページ (メンションの記録) は無い。候補を出して本文に埋め込むまでは、メンション専用のサーバーの処理もホストの結線も無い。

候補は、同じモジュールに置いた ListField の検索条件で読める行。誰が候補になるかは、その一覧の検索条件と、一覧が読むモジュールの権限 (`@` を打っている人の権限) で決まる。

#### 一覧の置き方

1. RichTextField と同じモジュールの**全体設定の `Fields` に ListField を置く。レイアウトには置かない** (画面に一覧は出ない)。
2. 一覧の `SearchCondition.ModuleName` に、ユーザーのモジュール (`AppSettings.CurrentUserModuleDesignName`) か、下の「一般向けのユーザーモジュール」を指定する。
3. 一覧の検索条件に、候補を絞る条件を書く (同じ部署の人だけ・有効な人だけ、など。編集中のレコードの値も `CurrentUser.〜` も書ける)。停止中の人などを自動で外す処理は無いので、外すなら条件に書く。並び順が候補の並び順になる。
4. **一覧の行のレイアウト (`LayoutName` の ListLayout) に、表示名の項目 (とサブ表示名の項目) を置く。** 一覧は行のレイアウトに置いた項目だけを読む (一覧自体をレイアウトに置かなくても、行のレイアウトは要る)。
5. 一覧は全部の行を持つ設定にする (`SearchCondition.LimitCount` を付けないか、`IsInMemoryPaging`)。
6. 一覧は行を編集できない設定にする (`CanCreate` / `CanUpdate` / `CanDelete` / `DeleteTogether` をすべて false)。列モード (`DbColumn`) にしない。SearchField と結び付けない。
7. RichTextField の `MentionListField` に一覧の名前、`MentionDisplayNameField` に表示名の項目の名前を入れる。

> **手順 1 と 4 は設計チェックでは分からない。** 守らなくても指摘は出ず、「候補が出ない」だけになる。候補が出ないときは、まずこの 2 つを確かめる。

- 一覧は ListField (`ListFieldDesign`) だけ。DetailList と TileList は指定できない。
- 候補は 500 人程度までを目安にする (最初の `@` で全員分を読む)。それより多ければ一覧の検索条件で絞る。
- 編集中のレコードの Id を使う条件の一覧は、未保存 (新規作成) の画面では候補が出ない。`CurrentUser.〜` だけの条件なら出る。

#### 一覧が読むモジュール

本文に埋める Id はユーザーの Id なので、一覧が読むのは次のどちらか。

- ユーザーのモジュール (`AppSettings.CurrentUserModuleDesignName`)。`@` を打つ人がユーザーのモジュールを読める設計のとき。
- **一般向けのユーザーモジュール** (ユーザーのモジュールを一般の利用者が読めない設計のとき、別に作る)。次の 3 つを守る (守らないと設計チェックが指摘する)。
  - ユーザーのモジュールと同じデータソース・同じ表・同じ Id の列。
  - 書き込めない (`CanCreate` / `CanUpdate` / `CanDelete` が false)。
  - ユーザーのモジュールが論理削除なら、同じ論理削除のフィールド (同じ名前・型・列) を置く。

一般向けのユーザーモジュールに置く項目は、利用者に見せてよいものだけにする (表示名・メール・部署など)。役割のような項目は置かない。これは設計チェックでは見ないので、設計者が決める。

#### 通知メール

画面での保存で新しくメンションされた人 (新規作成 = 本文の全員、更新 = 増えた人だけ) に、サーバーがメールを送る (保存が成功した後に、画面がメンション用の API を呼ぶ)。`MentionMailField` が空なら何も送らない。ユーザーが通知を求めたときだけ設定する。

設定のしかた。

1. RichTextField と同じモジュールの `Fields` に MailField を足す。`Subject` と `Body` を書く。`To` / `ToVariable` / `Cc` / `Bcc` は空のままにする (使わない。この MailField は宛先が空でも設計チェックに掛からない)。レイアウトには置かない。
2. RichTextField の `MentionMailField` にその MailField の名前を入れる。
3. RichTextField の `MentionMailAddressField` に、**一覧が読むモジュール**のメールアドレスのフィールド名を入れる (このフィールドのモジュールの項目ではない)。一覧の行のレイアウトに置く必要は無い。

文面 (`Subject` / `Body`) に書けるもの。

- MailField と同じ `{変数}` (`{Title.Value}` など)。値は保存したレコードから入る。
- `{MentionSender}` = 保存した人の表示名 / `{MentionRecipient}` = 宛先の人の表示名 (この 2 つは `.Value` を付けない)。
- レコードを開くリンクは、アプリの URL と `{Id.Value}` を書く (例 `https://example.com/main/memo/{Id.Value}`)。アプリの URL はデザインからは分からないので、ユーザーに確かめる。分からなければリンクを書かない。

制約 (設計チェックに出ない)。

- **サーバーの結線が要る** (ホストの `ExtrasApiTable` に `MentionApi` の 1 行)。ホストに入っていなければ、設定してもメールは出ない。デザインからは分からないので、通知メールを設定したらユーザーに「サーバーの ExtrasApiTable に MentionApi が要る」と伝える。メールのセットアップ (送信インフラ) も先に要る。
- **通知が出るのは、画面のモジュールを通した保存だけ。** ジョブ (Job スクリプト)・ファイルでの取込・一括の保存・モジュールのデータを直接保存するスクリプトでは出ない。
- **一覧 (ListField など) の行のモジュールに置いた RichTextField では出ない** (親の保存で一緒に保存される行。自動保存 `AutoSubmitField` の画面でだけは出るので、当てにしない)。通知メールを使う RichTextField は、詳細画面で直接保存するモジュールに置く。
- **保存する人がそのモジュールを読めないと出ない** (書けるが読めない人が使う、投函専用のフォーム)。通知メールを使うモジュールは、メンションする人が読めるようにする。
- **承認フロー (ApprovalFlowField) の、新規レコードの申請では出ない** (申請はレコードの保存も一緒に行うが、その後に画面が作り直される)。通知が要る画面は、先に保存してから申請する流れにする (通知は、先の保存で出る)。
- デスクトップ (Wpf / WinForms) のテンプレートのホストでは出ない。
- **誰に通知が届き得るかは、候補の一覧 (検索条件と、一覧が読むモジュールの権限) で設計者が決める (設計者の責任)。** サーバーは宛先を一覧の条件で絞り直さない。このフィールドに書ける人が本文の HTML を書き換えれば、候補に出ない人 (ユーザーのモジュールにいる有効な人で、メールアドレスがある人) にも届く。通知を出させてよい人だけがこのフィールドに書けるようにする。
- 文面に書いた項目は、宛先の人の権限に関係なくそのまま届く。見せてよい項目だけを書く (本文そのもの `{Body.Value}` は、ユーザーが求めたときだけ)。
- 届かない人: 保存した本人・無効な人・メールアドレスが空の人。「全員」は、候補を読んだ画面 (その画面で `@` を打って候補を出した) での保存のときだけ届く。
- 自動保存 (`AutoSubmitField`) の画面では、候補を選んだ直後 (書き終える前) に届く。避けるなら RichTextField を `ExcludeFields` に入れる。

#### メール以外の届け方

メンションされた人に、メール以外の届け方 (Teams など) でも通知する。**届け方そのものはホスト (サーバー) に入れるもので、デザインだけでは動かない。ユーザーが「ホストに入っている届け方の名前」を伝えてきたときだけ設定する** (名前を推測して入れない)。通知メールとは別々の設定で、メールだけ・届け方だけ・両方のどれでもよい。

設定のしかた。

1. 一覧が読むモジュール (通知メールのアドレスの項目と同じ所) に、その届け方での宛先を持つ値フィールド (TextField など) があること。何を入れる項目か (Teams なら UPN かオブジェクト ID) は、ユーザーに確かめる。一覧の行のレイアウトに置く必要は無い。
2. RichTextField の `MentionNotifiers.Items` に 1 行足す。`Name` = ホストの対応表に登録された届け方の名前 (ユーザーに確かめる。大文字・小文字も合わせる)、`AddressField` = 1 の項目の名前。

```json
"MentionNotifiers": {
  "Items": [
    { "Name": "Teams", "AddressField": "TeamsUpn" }
  ]
}
```

制約 (設計チェックに出ない)。

- **`Name` がホストの対応表に無いと、何も送られない** (エラーにもならない。サーバーのログに出るだけ)。デザインからはホストの対応表が見えないので、設定したらユーザーに「サーバーの ExtrasApiTable の MentionApi に、届け方の対応表 (4 つ目の引数) が要る。名前は対応表と同じにする」と伝える。
- 通知が出る条件・出ない条件 (画面のモジュールを通した保存だけ・一覧の行のモジュールでは出ない、など) と、宛先を決める責任は、上の「通知メール」の制約と同じ。
- 届け方に渡るのは、宛先・宛先の人と保存した人のユーザー Id と表示名・モジュール名・レコードの Id・フィールド名だけ。本文と、通知メールの MailField の文面は渡らない (届け方の文面は、届け方が決める)。
- 宛先の項目が空の人には、その届け方では送らない。

#### 設計チェック

どれも `MentionListField` が空でないときだけ見る (空なら、ほかの設定に値が入っていても指摘しない)。

| コード | 内容 |
|---|---|
| `RichTextFieldDesign:1` | `MentionListField` の一覧が、同じモジュールの ListField でないか、列モード (`DbColumn` あり) か、SearchField と結び付いている |
| `RichTextFieldDesign:2` | 一覧が全部の行を持たない (件数の上限があり、メモリ内ページングでない) |
| `RichTextFieldDesign:3` | 一覧が行を編集できるか、親と一緒に消す設定 (`CanCreate` / `CanUpdate` / `CanDelete` / `DeleteTogether` のどれか) |
| `RichTextFieldDesign:4` | 一覧が読むモジュールが、ユーザーのモジュールでも、同じデータソース・表・Id の列のモジュールでもない (ユーザーのモジュールが無いときを含む) |
| `RichTextFieldDesign:5` | `MentionDisplayNameField` が空か、表示名・サブ表示名の項目が一覧の読むモジュールに無い (行のレイアウトに置かれているかは見ない) |
| `RichTextFieldDesign:6` | 一般向けのユーザーモジュールが書き込める |
| `RichTextFieldDesign:7` | ユーザーのモジュールが論理削除なのに、一般向けのユーザーモジュールに同じ論理削除の設定が無い |
| `RichTextFieldDesign:8` | `MentionMailField` が同じモジュールの MailField でない (`MentionMailField` が空でないときだけ) |
| `RichTextFieldDesign:9` | `MentionMailAddressField` が空か、一覧が読むモジュールに無い (`MentionMailField` が空でないときだけ) |
| `RichTextFieldDesign:10` | 表示名・サブ表示名・通知メールのアドレスの項目・届け方の宛先の項目 (`MentionNotifiers` の `AddressField`) が、値を持つフィールド (TextField など) でない。ListField・ModuleField・FileField・LabelField などは使えない (アドレスの項目は `MentionMailField` が空でないときだけ) |
| `RichTextFieldDesign:11` | `MentionNotifiers` の `Name` が空か、同じ `Name` が 2 つ以上ある (前後の空白は除いて比べる。`Name` には前後の空白を入れない) |
| `RichTextFieldDesign:12` | `MentionNotifiers` の `AddressField` が空か、一覧が読むモジュールに無い |

#### JSON例 (メンションあり)

同じモジュールの `Fields` に置く一覧と RichTextField (抜粋)。一覧 `MentionUsers` はどのレイアウトにも置かない。`AppUser` の ListLayout `""` に `Name` と `Email` を置いておく。

```json
{
  "SearchCondition": { "ModuleName": "AppUser", "LimitCount": null },
  "LayoutName": "",
  "CanCreate": false,
  "CanUpdate": false,
  "CanDelete": false,
  "DeleteTogether": false,
  "Name": "MentionUsers",
  "TypeFullName": "Codeer.LowCode.Blazor.Repository.Design.ListFieldDesign"
},
{
  "DbColumn": "content",
  "MentionListField": "MentionUsers",
  "MentionDisplayNameField": "Name",
  "MentionDisplayNameSubField": "Email",
  "Name": "Content",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.RichTextFieldDesign"
}
```

通知メールも使うときは、RichTextField に `"MentionMailField": "MentionMail"` と `"MentionMailAddressField": "Email"` を足し、同じ `Fields` に MailField を置く (抜粋)。

```json
{
  "To": "",
  "ToVariable": "",
  "Subject": "{MentionSender} さんが「{Title.Value}」であなたをメンションしました",
  "Body": "{MentionRecipient} さん\n\n{MentionSender} さんが「{Title.Value}」の本文であなたをメンションしました。",
  "IsBodyHtml": false,
  "Name": "MentionMail",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.MailFieldDesign"
}
```

### 必要な DB 構成

HTML 文字列はそれなりに長くなりうるため、長さ無制限のテキスト型カラムを用意する。

```sql
content TEXT NULL
```

### JSON例

```json
{
  "DbColumn": "content",
  "MentionListField": "",
  "MentionDisplayNameField": "",
  "MentionDisplayNameSubField": "",
  "MentionMailField": "",
  "MentionMailAddressField": "",
  "MentionNotifiers": { "Items": [] },
  "DisplayName": "本文",
  "IsRequired": false,
  "OnDataChanged": "",
  "Name": "Content",
  "IgnoreModification": false,
  "OnValidateInput": "",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.RichTextFieldDesign"
}
```

> 既定状態は [../../Defaults/RichTextFieldDesign.json](../../Defaults/RichTextFieldDesign.json) を参照。

### ランタイム動作

- 編集モードではリッチテキストエディタを表示し、入力結果を HTML 文字列として保持する。
- 表示するとき・エディタに入れるとき・貼り付けるときに HTML を消毒する。スクリプトが動くもの (script・イベント属性・javascript: の URL)・フォームの部品・class・位置や重なりを変える style (position・z-index 等) を落とす。文字の書式・色・揃え・表・画像・リンクは残る。
- `IsRequired: true` のとき値が空（または空白のみ）だとバリデーションエラーになる。

## Script

### プロパティ

| プロパティ | 型 | 読み書き | 説明 |
|---|---|---|---|
| `Value` | string | 読み書き | 入力された HTML 文字列。 |
| `MentionedIds` | string[] | 読み取り | 今の値に入っているメンションのユーザー Id (重複を除き、本文の順)。 |
| `MentionsAll` | bool | 読み取り | 今の値に「全員」のメンションが入っているか。 |

どちらも値 (`Value`) の HTML から取り出すので、保存済みかどうかに関係なく今の内容を返す。保存のときのスクリプトから自前の通知を作る、といった使い方ができる (Id はブラウザから送られた HTML の中身なので、通知に使うなら実在するユーザーか確かめる)。

> 共通スクリプトプロパティ（Color, BackgroundColor, IsEnabled, IsVisible, IsViewOnly 等）は [_FieldCommon.md](_FieldCommon.md) / [_ScriptApi.md](_ScriptApi.md) を参照。
