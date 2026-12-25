using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    internal enum RecordMethod { Create, Update, Upsert, Delete }

    /// <summary>レコードへの操作 1 つ (REST の 1 要求・batch の 1 要素・MCP の書き込みの道具 1 回)。</summary>
    internal sealed class RecordOperation
    {
        /// <summary>「今の版で」を表す version の値 (If-Match: * と同じ)。</summary>
        public const string AnyVersion = "*";

        public RecordMethod Method { get; init; }
        public string Module { get; init; } = string.Empty;
        public string Id { get; init; } = string.Empty;

        /// <summary>id を ref で書いたとき (同じ batch の前の操作のレコード)。</summary>
        public string? IdRef { get; init; }

        /// <summary>upsert のキーの項目と値。</summary>
        public string KeyField { get; init; } = string.Empty;
        public JsonElement KeyValue { get; init; }

        /// <summary>キーの値を文字で受けた (URL に書かれた) とき。</summary>
        public string? KeyText { get; init; }

        public string? Version { get; init; }
        public JsonElement Fields { get; init; }

        /// <summary>後の操作がこのレコードを指すための名前。</summary>
        public string? Ref { get; init; }
    }

    /// <summary>操作の結果。Version は保存後に読んだ版 (楽観ロックの無いモジュール・読めないレコードは null)。</summary>
    internal sealed record RecordWriteResult(string Id, string? Version, string Status)
    {
        public const string Created = "created";
        public const string Updated = "updated";
        public const string Deleted = "deleted";
    }
}
