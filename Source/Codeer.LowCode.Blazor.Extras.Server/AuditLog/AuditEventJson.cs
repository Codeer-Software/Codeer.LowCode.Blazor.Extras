using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codeer.LowCode.Blazor.Extras.Server.AuditLog
{
    //監査レコードの JSON 1 行。ファイル出力 (FileAuditSink) と、書けなかったときのアプリのログ (AuditLogger の Critical) が同じ形で残す
    static class AuditEventJson
    {
        //日本語のモジュール名・Id を \uXXXX にせずそのまま残す (読める・部分一致で探せる)。引用符・\・制御文字 (改行) はエスケープされるので 1 行の JSON は崩れない
        public static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

        static readonly JsonSerializerOptions Options = new()
        {
            Encoder = Encoder,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        };

        public static string Serialize(AuditEvent e) => JsonSerializer.Serialize(e, Options);
    }
}
