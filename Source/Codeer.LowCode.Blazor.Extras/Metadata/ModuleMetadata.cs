using System.Text.Json.Serialization;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    //メタデータの JSON の形 (camelCase)。利用者のプログラムが読むので、名前と意味は変えない。
    //false と null は書かない (できる・できないだけは、どちらでも書く)

    /// <summary>モジュールの説明。レコードの fields に出る項目・書ける項目と、その制約。</summary>
    internal sealed class ModuleMetadata
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>画面での呼び名。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Title { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PageUrlMetadata? Url { get; init; }

        /// <summary>レコードを持つか (false = 画面だけのモジュール)。レコードを読み書きする口への説明では、どれも持つので書かない。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? HasRecords { get; init; }

        public bool CanRead { get; init; }
        public bool CanCreate { get; init; }
        public bool CanUpdate { get; init; }
        public bool CanDelete { get; init; }

        /// <summary>更新・削除できるかが、レコードの内容でも変わる。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Conditional { get; init; }

        /// <summary>Id の決まり方: auto (採番) / manual (追加するときに fields の Id に書く) / composite (idFields の値をつないだもの) / none (Id が無い)。</summary>
        public string IdInput { get; init; } = IdInputs.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? IdFields { get; init; }

        /// <summary>楽観ロックがあるか (更新に、読んだときの version が要る)。</summary>
        public bool Versioned { get; init; }

        /// <summary>1 回に読める最大件数。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxReadCount { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<FieldMetadata>? Fields { get; init; }
    }

    internal static class IdInputs
    {
        public const string Auto = "auto";
        public const string Manual = "manual";
        public const string Composite = "composite";
        public const string None = "none";
    }

    /// <summary>画面の URL (アプリのルートから)。開ける画面の無いモジュールには無い。List / Detail は、一覧 / 1 件の画面が開けるときだけ。Detail の {Id} にレコードの Id を入れる (Id の無いモジュールの画面には {Id} が無い)。</summary>
    internal sealed record PageUrlMetadata(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? List,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail);

    /// <summary>項目の説明。</summary>
    internal sealed class FieldMetadata
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>画面での名前。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Label { get; init; }

        /// <summary><see cref="FieldTypes"/> のどれか。</summary>
        public string Type { get; init; } = string.Empty;

        /// <summary>空にできない (追加するときは必ず書く)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Required { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ReadOnly { get; init; }

        /// <summary>書けるのは追加するときだけ。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CreateOnly { get; init; }

        /// <summary>false = 値は読めない (書くだけ・条件に使うだけ)。読めるなら書かない。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Readable { get; init; }

        /// <summary>読める・書けるかが、レコードの内容でも変わる。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Conditional { get; init; }

        /// <summary>条件と並びに使える (textSearch は条件の like だけ)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Search { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxLength { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Multiline { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? Min { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? Max { get; init; }

        /// <summary>小数の桁数の上限。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Decimals { get; init; }

        /// <summary>日時・時刻を UTC で持つ。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Utc { get; init; }

        /// <summary>入れられる値の全部。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<CandidateMetadata>? Candidates { get; init; }

        /// <summary>値を複数持つ項目 (<see cref="FieldTypes.Object"/>) の、中の値。値は { 名前: 値 } で、条件・並び・集計では「項目名.名前」と書く。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<FieldMetadata>? Members { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public LinkMetadata? Link { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ListMetadata? List { get; init; }

        /// <summary>埋め込んだレコードのモジュール。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Module { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FileMetadata? File { get; init; }

        /// <summary>JSON の項目に書けるキーと、同じ値を持つ項目。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<JsonKeyMetadata>? Keys { get; init; }
    }

    internal sealed record CandidateMetadata(string Value, string Text);

    /// <summary>リンク: 値は、相手のモジュールの ValueField の値。DisplayField = 画面に出る項目。どちらも、読めない項目なら null。</summary>
    internal sealed record LinkMetadata(string Module, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ValueField, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayField);

    /// <summary>添付。Content = 中身をレコードと一緒に送る (false なら先にアップロードする)。</summary>
    internal sealed record FileMetadata(long MaxSize, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? Extensions, bool Content);

    internal sealed record JsonKeyMetadata(string Key, string Field);

    /// <summary>子の一覧。</summary>
    internal sealed class ListMetadata
    {
        /// <summary>行のモジュール。行の項目は、そのモジュールの説明を見る (<see cref="Fields"/> があればそれ)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Module { get; init; }

        public bool CanCreate { get; init; }
        public bool CanUpdate { get; init; }
        public bool CanDelete { get; init; }

        /// <summary>画面ではページごとに読む一覧 (画面を使う相手への説明だけ)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Paged { get; init; }

        /// <summary>書いた行が、一覧の全部になる (書かない行は消える)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool WholeReplace { get; init; }

        /// <summary>書かなければ、一覧の条件が決める値 (親への結び付きなど) が入る行の項目。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? PresetFields { get; init; }

        /// <summary>行の項目 (行を、親の列に JSON で持つ一覧だけ)。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<FieldMetadata>? Fields { get; init; }
    }

    /// <summary>項目の型の名前。</summary>
    internal static class FieldTypes
    {
        public const string Id = "id";
        public const string Text = "text";
        public const string Number = "number";
        public const string Boolean = "boolean";
        public const string Date = "date";
        public const string Time = "time";
        public const string DateTime = "datetime";
        public const string DateTimeOffset = "datetimeoffset";
        public const string Select = "select";
        public const string Radio = "radio";
        public const string Link = "link";
        public const string Html = "html";
        public const string Markdown = "markdown";
        public const string Color = "color";
        public const string Json = "json";
        public const string Password = "password";
        public const string File = "file";
        public const string Module = "module";
        public const string List = "list";
        public const string TextSearch = "textsearch";

        /// <summary>値を複数持つ項目 (<see cref="FieldRules.IsMultiple"/>)。</summary>
        public const string Object = "object";

        /// <summary>値の書き方が決まっていない項目 (<see cref="FieldRules.IsOpaque"/>)。</summary>
        public const string Other = "other";
    }
}
