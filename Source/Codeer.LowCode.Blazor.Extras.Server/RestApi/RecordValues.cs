using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Microsoft.AspNetCore.WebUtilities;
using System.Collections.Concurrent;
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

        //サーバーが入れる項目。書けない
        static readonly HashSet<string> SystemNames =
        [
            SystemFieldNames.Id, SystemFieldNames.LogicalDelete, SystemFieldNames.CreatedAt, SystemFieldNames.UpdatedAt, SystemFieldNames.DeletedAt,
            SystemFieldNames.Creator, SystemFieldNames.Updater, SystemFieldNames.Deleter, SystemFieldNames.OptimisticLocking, SystemFieldNames.DeleteArchive,
        ];

        //読み出しに出さないサーバーの項目 (Id と版は fields の外に出す。削除の項目は、削除済みの行が出ないので意味を持たない)
        static readonly HashSet<string> HiddenNames =
        [
            SystemFieldNames.Id, SystemFieldNames.OptimisticLocking, SystemFieldNames.LogicalDelete, SystemFieldNames.DeletedAt, SystemFieldNames.Deleter, SystemFieldNames.DeleteArchive,
        ];

        static readonly ConcurrentDictionary<Type, Type?> _valueTypes = new();

        public static bool IsSystem(string name) => SystemNames.Contains(name);

        /// <summary>1 つの値を持つ項目の値の型 (string / decimal / bool / DateOnly / TimeOnly / DateTime / DateTimeOffset)。値の項目でなければ null。</summary>
        public static Type? ValueType(FieldDesignBase field) => _valueTypes.GetOrAdd(field.GetType(), _ =>
        {
            for (var type = field.CreateData()?.GetType(); type != null; type = type.BaseType)
            {
                if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(ValueFieldDataBase<>)) continue;
                var value = type.GetGenericArguments()[0];
                value = Nullable.GetUnderlyingType(value) ?? value;
                return value == typeof(string) || value == typeof(decimal) || value == typeof(bool) || value == typeof(DateOnly)
                    || value == typeof(TimeOnly) || value == typeof(DateTime) || value == typeof(DateTimeOffset) ? value : null;
            }
            return null;
        });

        /// <summary>DB の列に入る項目か。</summary>
        public static bool HasColumn(FieldDesignBase field) => field switch
        {
            FileFieldDesign file => !string.IsNullOrEmpty(file.DbColumnFileGuid) || !string.IsNullOrEmpty(file.DbColumnFileContent) || !string.IsNullOrEmpty(file.DbColumnFileName),
            ModuleFieldDesign embedded => !string.IsNullOrEmpty(embedded.DbColumn) && !string.IsNullOrEmpty(embedded.ModuleName),
            DbValueFieldDesignBase value => !string.IsNullOrEmpty(value.DbColumn),
            _ => false,
        };

        /// <summary>
        /// 書いた値が保存される項目か。パスワードの項目は自分の列を持たず、ハッシュを持つ項目 (PasswordHashField・LoginAccountContractField) が指しているときだけ保存される。
        /// </summary>
        public static bool IsStored(ModuleDesign module, FieldDesignBase field)
            => field is not PasswordFieldDesign ? HasColumn(field)
                : module.Fields.Any(e => e is PasswordHashFieldDesign hash && hash.PasswordFieldName == field.Name || e is LoginAccountContractFieldDesign contract && contract.PasswordField == field.Name);

        /// <summary>fields に値として出す項目か (一覧と埋め込みは別に扱う)。</summary>
        /// <param name="isOwnedRow">列に JSON で持つ一覧の行。値が入るのは、行のモジュールの JSON の項目と、そのノードの項目だけ</param>
        public static bool IsReadable(ModuleDesign module, FieldDesignBase field, bool isOwnedRow = false)
            => !HiddenNames.Contains(field.Name.Split('.')[^1]) && field is not PasswordFieldDesign
                && (field is FileFieldDesign || ValueType(field) != null) && (isOwnedRow ? field is JsonFieldDesign || JsonNodes.Parent(module, field) != null : HasColumn(field));

        public static object? RawValue(FieldDataBase? data) => ModuleDataConverter.RawValue(data);

        /// <summary>値を JSON に出す形に。</summary>
        public static object? ToJson(FieldDesignBase field, FieldDataBase? data)
        {
            if (data is FileFieldData file)
                return file.FileGuid == null && file.Content == null && string.IsNullOrEmpty(file.FileName) ? null : new Dictionary<string, object?> { ["fileName"] = file.FileName, ["fileSize"] = file.FileSize };
            var value = RawValue(data);
            if (field is JsonFieldDesign) return ParseJson(value as string);
            return value switch
            {
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                DateTime d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + (IsUtc(field) ? "Z" : string.Empty),
                DateTimeOffset d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
                _ => value,
            };
        }

        public static bool IsUtc(FieldDesignBase field) => field is DateTimeFieldDesign { SaveAsUtc: true };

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

        /// <summary>JSON の値を項目のデータに。型が違えば <see cref="FormatException"/> (Message は利用者に返す文言)。</summary>
        public static FieldDataBase FromJson(FieldDesignBase field, JsonElement json)
        {
            var type = ValueType(field) ?? throw new FormatException(string.Format(Resources.RestApi_ReadOnly, field.Name));
            return Create(field, json.ValueKind == JsonValueKind.Null ? null : Convert(field, type, json));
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
            if (type == typeof(DateOnly)) return DateOnly.TryParseExact(text, "yyyy-MM-dd", culture, DateTimeStyles.None, out var d) ? d : throw Error("yyyy-MM-dd");
            if (type == typeof(TimeOnly))
                return TimeOnly.TryParseExact(text, ["HH:mm:ss", "HH:mm", "HH:mm:ss.FFFFFFF"], culture, DateTimeStyles.None, out var t) ? t : throw Error("HH:mm:ss");
            if (type == typeof(DateTime))
            {
                try
                {
                    if (DateTimePattern().IsMatch(text)) return ModuleDataConverter.ParseDateTime(text, IsUtc(field));
                }
                catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException) { }
                throw Error("yyyy-MM-ddTHH:mm:ss, yyyy-MM-ddTHH:mm:ssZ, yyyy-MM-ddTHH:mm:ss+09:00");
            }
            var match = DateTimePattern().Match(text);
            return match.Success && match.Groups[1].Success && DateTimeOffset.TryParse(text, culture, DateTimeStyles.None, out var offset) ? offset : throw Error("yyyy-MM-ddTHH:mm:ss+09:00");

            static FormatException Error(string expected) => new(string.Format(Resources.RestApi_InvalidType, expected));
        }

        [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?$", RegexOptions.CultureInvariant)]
        private static partial Regex DateTimePattern();

        /// <summary>楽観ロックの項目 (列のあるもの)。無ければ null。</summary>
        public static OptimisticLockingFieldDesign? Lock(ModuleDesign module)
            => module.Fields.OfType<OptimisticLockingFieldDesign>().FirstOrDefault(e => e.Name == SystemFieldNames.OptimisticLocking && !string.IsNullOrEmpty(e.DbColumn));

        /// <summary>
        /// 読んだ行の版を、中身を約束しない文字列に。楽観ロックの無いモジュールは null。
        /// 列が空の行 (追加した直後など) にも、空であることを表す版を返す (空のときに読んだ人の更新も、ぶつかりを見つけられる)。
        /// </summary>
        /// <param name="data">楽観ロックの項目を読む列に入れて読んだ行 (空の値は行に載っていない)</param>
        public static string? Version(ModuleDesign module, ModuleData data)
        {
            if (Lock(module) == null) return null;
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

        /// <summary>レコードの Id の項目 (無いモジュールは null)。</summary>
        public static IdFieldDesign? IdField(ModuleDesign module) => module.Fields.OfType<IdFieldDesign>().FirstOrDefault(e => e.Name == SystemFieldNames.Id);
    }
}
