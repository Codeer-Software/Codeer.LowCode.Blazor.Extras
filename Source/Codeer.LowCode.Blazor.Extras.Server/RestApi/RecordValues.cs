using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>項目の値と JSON の対応。読んだ形のまま書き戻せるように、読む側 (<see cref="ToJson"/>) と書く側 (<see cref="FromJson"/>) を並べて持つ。</summary>
    internal static partial class RecordValues
    {
        /// <summary>応答と要求の JSON の書き方。ホストの設定によらない。</summary>
        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            //要求の JSON は読むところ (JsonDocument) が 64 段で断る。応答は、保存されている JSON の外側にレコードと一覧の段が付く
            MaxDepth = 256,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static object? RawValue(FieldDataBase? data) => ModuleDataConverter.RawValue(data);

        /// <summary>値を JSON に出す形に。</summary>
        public static object? ToJson(FieldDesignBase field, FieldDataBase? data)
        {
            if (data is FileFieldData file)
                return file.FileGuid == null && file.Content == null && string.IsNullOrEmpty(file.FileName) ? null : new Dictionary<string, object?> { ["fileName"] = file.FileName, ["fileSize"] = file.FileSize };
            if (FieldRules.IsMultiple(field)) return ModuleDataConverter.MemberValues(field, data, ToJson);
            var value = RawValue(data);
            return field is JsonFieldDesign ? ParseJson(value as string) : ToJson(value, FieldRules.IsUtc(field));
        }

        /// <summary>1 つの値を JSON に出す形に。</summary>
        public static object? ToJson(object? value, bool isUtc)
        {
            return value switch
            {
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                DateTime d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + (isUtc ? "Z" : string.Empty),
                DateTimeOffset d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
                //JSON の数に書けない値
                double d when !double.IsFinite(d) => null,
                float d when !float.IsFinite(d) => null,
                _ => value,
            };
        }

        static object? ParseJson(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                using var document = JsonDocument.Parse(text);
                return document.RootElement.ValueKind == JsonValueKind.Null ? null : document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return text;
            }
        }

        /// <summary>JSON の値を、項目に入る 1 つの値に。型が違えば <see cref="FormatException"/> (Message は利用者に返す文言)。</summary>
        /// <param name="type">値の型 (<see cref="FieldRules.ValueType"/> か、値を複数持つ項目の中の値の型)</param>
        public static object? FromJson(FieldDesignBase field, Type? type, JsonElement json)
        {
            if (type == null) throw new FormatException(string.Format(Resources.RestApi_ReadOnly, field.Name));
            return json.ValueKind == JsonValueKind.Null ? null : Convert(field, type, json);
        }

        /// <summary>値を入れた項目のデータを作る。</summary>
        public static FieldDataBase Create(FieldDesignBase field, object? value)
        {
            var data = field.CreateData()!;
            data.GetType().GetProperty("Value")!.SetValue(data, value);
            return data;
        }

        static object Convert(FieldDesignBase field, Type type, JsonElement json)
        {
            if (type == typeof(string)) return json.ValueKind == JsonValueKind.String ? json.GetString()! : throw Type(Resources.RestApi_TypeString);
            if (type == typeof(bool)) return json.ValueKind is JsonValueKind.True or JsonValueKind.False ? json.GetBoolean() : throw Type(Resources.RestApi_TypeBoolean);
            if (type == typeof(decimal)) return json.ValueKind == JsonValueKind.Number && json.TryGetDecimal(out var number) ? number : throw Type(Resources.RestApi_TypeNumber);
            if (FieldRules.IsNumber(type)) return (json.ValueKind == JsonValueKind.Number ? ParseNumber(type, json.GetRawText()) : null) ?? throw Type(FieldRules.IsInteger(type) ? Resources.RestApi_TypeInteger : Resources.RestApi_TypeNumber);

            var text = json.ValueKind == JsonValueKind.String ? json.GetString()! : string.Empty;
            return Parse(field, type, text);

            static FormatException Type(string expected) => new(string.Format(Resources.RestApi_InvalidType, expected));
        }

        /// <summary>文字で書かれた値を項目の値に (日付・日時の文字列と、URL に書いたキーの値)。</summary>
        public static object Parse(FieldDesignBase field, Type type, string text)
        {
            var culture = CultureInfo.InvariantCulture;
            if (type == typeof(string)) return text;
            if (type == typeof(bool)) return bool.TryParse(text, out var b) ? b : throw Error(Resources.RestApi_TypeBoolean);
            if (type == typeof(decimal)) return decimal.TryParse(text, NumberStyles.Number & ~NumberStyles.AllowThousands, culture, out var n) ? n : throw Error(Resources.RestApi_TypeNumber);
            if (FieldRules.IsNumber(type)) return ParseNumber(type, text) ?? throw Error(FieldRules.IsInteger(type) ? Resources.RestApi_TypeInteger : Resources.RestApi_TypeNumber);
            if (type == typeof(DateOnly)) return DateOnly.TryParseExact(text, "yyyy-MM-dd", culture, DateTimeStyles.None, out var d) ? d : throw Error("yyyy-MM-dd");
            if (type == typeof(TimeOnly))
                return TimeOnly.TryParseExact(text, ["HH:mm:ss", "HH:mm", "HH:mm:ss.FFFFFFF"], culture, DateTimeStyles.None, out var t) ? t : throw Error("HH:mm:ss");
            if (type == typeof(DateTime))
            {
                try
                {
                    if (DateTimePattern().IsMatch(text)) return ModuleDataConverter.ParseDateTime(text, FieldRules.IsUtc(field, type));
                }
                catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException) { }
                throw Error("yyyy-MM-ddTHH:mm:ss, yyyy-MM-ddTHH:mm:ssZ, yyyy-MM-ddTHH:mm:ss+09:00");
            }
            var match = DateTimePattern().Match(text);
            return match.Success && match.Groups[1].Success && DateTimeOffset.TryParse(text, culture, DateTimeStyles.None, out var offset) ? offset : throw Error("yyyy-MM-ddTHH:mm:ss+09:00");

            static FormatException Error(string expected) => new(string.Format(Resources.RestApi_InvalidType, expected));
        }

        //decimal でない数の型に。入りきらない数と、整数の型への小数は null (丸めて入れない)
        static object? ParseNumber(Type type, string text)
        {
            var culture = CultureInfo.InvariantCulture;
            if (type == typeof(double)) return double.TryParse(text, NumberStyles.Float, culture, out var d) && double.IsFinite(d) ? d : null;
            if (type == typeof(float)) return float.TryParse(text, NumberStyles.Float, culture, out var f) && float.IsFinite(f) ? f : null;
            if (!decimal.TryParse(text, NumberStyles.Float, culture, out var number) || decimal.Truncate(number) != number) return null;
            try { return System.Convert.ChangeType(number, type, culture); }
            catch (OverflowException) { return null; }
        }

        [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?$", RegexOptions.CultureInvariant)]
        private static partial Regex DateTimePattern();

        /// <summary>
        /// 読んだ行の版を、中身を約束しない文字列に。楽観ロックの無いモジュールは null。
        /// 列が空の行 (追加した直後など) にも、空であることを表す版を返す (空のときに読んだ人の更新も、ぶつかりを見つけられる)。
        /// </summary>
        /// <param name="data">楽観ロックの項目を読む列に入れて読んだ行 (空の値は行に載っていない)</param>
        public static string? Version(ModuleDesign module, ModuleData data)
        {
            if (FieldRules.Lock(module) == null) return null;
            var value = (data.Fields.GetValueOrDefault(SystemFieldNames.OptimisticLocking) as OptimisticLockingFieldData)?.GetValue();
            var culture = CultureInfo.InvariantCulture;
            var text = value switch
            {
                null => "0",
                decimal n => "n" + (n / 1.0000000000000000000000000000m).ToString(culture),
                string s => "s" + s,
                DateTime d => "d" + d.Ticks.ToString(culture),
                DateTimeOffset o => "o" + o.ToString("O", culture),
                byte[] b => "b" + System.Convert.ToBase64String(b),
                _ => "x" + System.Convert.ToString(value, culture),
            };
            return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(text));
        }
    }
}
