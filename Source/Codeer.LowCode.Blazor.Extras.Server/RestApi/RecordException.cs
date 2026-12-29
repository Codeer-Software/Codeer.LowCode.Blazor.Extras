using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore.Http;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>応答の code。利用者のプログラムが見分けに使うので変えない。</summary>
    internal static class RecordErrorCodes
    {
        public const string ValidationFailed = "validation_failed";
        public const string InvalidRequest = "invalid_request";
        public const string InvalidCursor = "invalid_cursor";
        public const string ModuleNotFound = "module_not_found";
        public const string RecordNotFound = "record_not_found";
        public const string NotFound = "not_found";
        public const string AccessDenied = "access_denied";
        public const string MethodNotAllowed = "method_not_allowed";
        public const string VersionRequired = "version_required";
        public const string VersionConflict = "version_conflict";
        public const string Duplicate = "duplicate";
        public const string TooLarge = "too_large";
        public const string Rejected = "rejected";
        public const string Unreverted = "unreverted";
        public const string ServerError = "server_error";

        //errors の code
        public const string UnknownField = "unknown_field";
        public const string UnknownProperty = "unknown_property";
        public const string ReadOnly = "read_only";
        public const string InvalidType = "invalid_type";
        public const string InvalidValue = "invalid_value";
        public const string Required = "required";
        public const string TooLong = "too_long";
        public const string OutOfRange = "out_of_range";
        public const string NotInCandidates = "not_in_candidates";
        public const string NotAllowed = "not_allowed";
        public const string UnknownRef = "unknown_ref";
        public const string InvalidFileToken = "invalid_file_token";
        public const string TooManyRecords = "too_many_records";
        public const string InvalidQuery = "invalid_query";
    }

    /// <summary>誤り 1 つ。Path は送った JSON の中の場所 (Items[0].Amount など)。</summary>
    internal sealed record RecordError(string Path, string Code, string Message);

    /// <summary>レコードの読み書きを断る理由。レコード API は problem+json に、MCP の道具は error の JSON にする。</summary>
    internal sealed class RecordException(int status, string code, string message, IReadOnlyList<RecordError>? errors = null) : Exception(message)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
        public IReadOnlyList<RecordError> Errors { get; } = errors ?? [];

        /// <summary>batch の何番目の操作か (0 始まり)。</summary>
        public int? Operation { get; set; }

        /// <summary>権限が無くて断ったか。監査ログの結果を拒否にする (項目の権限は 400 の read_only で返す)。</summary>
        public bool IsDenied { get; init; } = status == StatusCodes.Status403Forbidden;

        /// <summary>取り消されずに残った書き込み (コネクターのデータソース)。</summary>
        public IReadOnlyList<ChangedRecord> Unreverted { get; init; } = [];

        public static RecordException ModuleNotFound(string module)
            => new(StatusCodes.Status404NotFound, RecordErrorCodes.ModuleNotFound, string.Format(Resources.RestApi_ModuleNotFound, module));

        public static RecordException RecordNotFound(string module, string id)
            => new(StatusCodes.Status404NotFound, RecordErrorCodes.RecordNotFound, string.Format(Resources.RestApi_RecordNotFound, module, id));

        public static RecordException Conflict(string module, string id)
            => new(StatusCodes.Status409Conflict, RecordErrorCodes.VersionConflict, string.Format(Resources.RestApi_VersionConflict, module, id));

        public static RecordException MethodNotAllowed(string module)
            => new(StatusCodes.Status405MethodNotAllowed, RecordErrorCodes.MethodNotAllowed, string.Format(Resources.RestApi_MethodNotAllowed, module));

        public static RecordException Invalid(string path, string code, string message)
            => new(StatusCodes.Status400BadRequest, RecordErrorCodes.ValidationFailed, Resources.RestApi_ValidationFailed, [new RecordError(path, code, message)]);

        public static RecordException InvalidRequest(string message)
            => new(StatusCodes.Status400BadRequest, RecordErrorCodes.InvalidRequest, message);

        /// <summary>見つかった誤りの全部を 1 つの応答に。版が足りないだけなら 428。</summary>
        public static RecordException FromErrors(IReadOnlyList<RecordError> errors, bool isDenied)
            => errors.All(e => e.Code == RecordErrorCodes.VersionRequired)
                ? new(StatusCodes.Status428PreconditionRequired, RecordErrorCodes.VersionRequired, Resources.RestApi_VersionRequired, errors)
                : new(StatusCodes.Status400BadRequest, RecordErrorCodes.ValidationFailed, Resources.RestApi_ValidationFailed, errors) { IsDenied = isDenied };
    }
}
