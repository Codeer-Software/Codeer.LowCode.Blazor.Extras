using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Collections.Concurrent;
using System.Reflection;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>候補 1 つ。Text = 画面に出る名前 (値だけの候補は null)。</summary>
    internal sealed record FieldCandidate(string Value, string? Text);

    /// <summary>
    /// 項目の設計から決まる区分と制約。レコード API (値の変換・検査) とメタデータ (<see cref="AppMetadataBuilder"/>) が同じものを使う。
    /// DB の名前が伏せてある設計 (画面へ送られるもの) でも同じ答えになる: 名前そのものは見ず、設定されているかだけを見る。
    /// </summary>
    internal static class FieldRules
    {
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

        //型ごとに 1 度だけ調べる (レコードの読み書きのたびに項目の数だけ聞かれる)
        static readonly ConcurrentDictionary<Type, Type?> _valueTypes = new();
        static readonly ConcurrentDictionary<Type, PropertyInfo?> _valueColumns = new();
        static readonly ConcurrentDictionary<Type, PropertyInfo?> _maxLengths = new();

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

        /// <summary>値を入れる列の指定。</summary>
        public static string ValueColumn(FieldDesignBase field) => field switch
        {
            DbValueFieldDesignBase value => value.DbColumn,
            //列を自分で宣言する値の項目 (RichTextField・MarkdownField・ColorPickerField など)
            ValueFieldDesignBase value => _valueColumns.GetOrAdd(value.GetType(), type => type.GetProperties().FirstOrDefault(e => e.GetCustomAttribute<DbColumnAttribute>()?.DataMember == nameof(TextFieldData.Value)))
                ?.GetValue(value) as string ?? string.Empty,
            _ => string.Empty,
        };

        /// <summary>DB の列に入る項目か。</summary>
        public static bool HasColumn(FieldDesignBase field) => field switch
        {
            FileFieldDesign file => !string.IsNullOrEmpty(file.DbColumnFileGuid) || !string.IsNullOrEmpty(file.DbColumnFileContent) || !string.IsNullOrEmpty(file.DbColumnFileName),
            ModuleFieldDesign embedded => !string.IsNullOrEmpty(embedded.DbColumn) && !string.IsNullOrEmpty(embedded.ModuleName),
            _ => !string.IsNullOrEmpty(ValueColumn(field)),
        };

        /// <summary>
        /// 書いた値が保存される項目か。パスワードの項目は自分の列を持たず、ハッシュを持つ項目 (PasswordHashField・LoginAccountContractField) が指しているときだけ保存される。
        /// </summary>
        public static bool IsStored(ModuleDesign module, FieldDesignBase field)
            => field is not PasswordFieldDesign ? HasColumn(field)
                : module.Fields.Any(e => e is PasswordHashFieldDesign hash && hash.PasswordFieldName == field.Name || e is LoginAccountContractFieldDesign contract && contract.PasswordField == field.Name);

        /// <summary>レコードの fields に値として出す項目か (一覧と埋め込みは別に扱う)。</summary>
        /// <param name="isOwnedRow">列に JSON で持つ一覧の行。値が入るのは、行のモジュールの JSON の項目と、そのノードの項目だけ</param>
        public static bool IsReadable(ModuleDesign module, FieldDesignBase field, bool isOwnedRow = false)
            => !HiddenNames.Contains(field.Name.Split('.')[^1]) && field is not PasswordFieldDesign
                && (field is FileFieldDesign || ValueType(field) != null) && (isOwnedRow ? field is JsonFieldDesign || JsonNodes.Parent(module, field) != null : HasColumn(field));

        /// <summary>
        /// 値の書き方をこちらで決められない項目か: 値の項目なのに、レコードのコピーで値を写さないと宣言しているもの (コネクターの添付など。値は、そのレコードに付いたものを指す内部の形)。
        /// 値は読めるだけにする (普通の文字として書かせると、添付が壊れる)。
        /// </summary>
        public static bool IsOpaque(FieldDesignBase field) => field is ValueFieldDesignBase and IConfirmCopyFieldDesign { NeedCopy: false };

        /// <summary>値を書ける項目か (権限は別。一覧と埋め込みは別に扱う)。</summary>
        public static bool IsWritable(ModuleDesign module, FieldDesignBase field)
            => !field.Name.Contains('.') && !IsOpaque(field) && IsStored(module, field) && (!IsSystem(field.Name) || IsManualId(field))
                //JSON の項目に書いたキーは、同じ値を持つ項目に入れて保存する。その項目が 1 つも無ければ、書いても保存されない
                && (field is not JsonFieldDesign json || json.JsonFieldSettings.JsonNodes.Any(e => JsonNodes.Find(module, json, e.Key) != null));

        /// <summary>利用者が決める Id の項目か (採番も、ほかの項目からの組み立てもしない)。</summary>
        public static bool IsManualId(FieldDesignBase field) => field is IdFieldDesign { Name: SystemFieldNames.Id, IsManualInput: true, CompositeIdVariables.Count: 0 };

        /// <summary>追加した後は変えられない項目か。JSON の項目のノードは、JSON の項目の設定に従う。</summary>
        public static bool IsUpdateProtected(ModuleDesign module, FieldDesignBase field)
            => field is IUpdateProtected { IsUpdateProtected: true } || JsonNodes.Parent(module, field) is { IsUpdateProtected: true };

        /// <summary>空にできない項目か (画面の必須に加え、入力する Id。空のパスワードは保存しない)。</summary>
        public static bool IsRequired(FieldDesignBase field) => field is IRequired { IsRequired: true } || IsManualId(field);

        /// <summary>埋め込みの項目の、レコードのモジュール。保存されない・レコードを持たない埋め込みと、ほかの項目は null。</summary>
        public static ModuleDesign? EmbeddedModule(DesignData design, FieldDesignBase field)
            => field is ModuleFieldDesign embedded && HasColumn(field) && design.Modules.Find(embedded.ModuleName) is { } module && HasRecords(module) ? module : null;

        public static int? MaxLength(FieldDesignBase field)
            => _maxLengths.GetOrAdd(field.GetType(), type => type.GetProperty("MaxLength"))?.GetValue(field) is int and > 0 and var length ? length : null;

        /// <summary>決まった候補 (画面と同じく Enum が先)。候補を持たない項目・ほかのモジュールから選ぶ項目は空。</summary>
        public static List<FieldCandidate> Candidates(DesignData? design, ModuleDesign? module, FieldDesignBase field)
        {
            if (field is RadioGroupFieldDesign)
                return (module?.Fields ?? []).OfType<RadioButtonFieldDesign>().Where(e => e.GroupField == field.Name).Select(e => new FieldCandidate(e.Value, e.Text)).ToList();
            if (field is not SelectFieldDesign select) return [];
            if (!string.IsNullOrEmpty(select.EnumName) && design?.Enums.FirstOrDefault(e => e.Name == select.EnumName) is { } definition)
                return definition.Members.Select(e => new FieldCandidate(e.GetValue(), e.GetDisplayText(definition.ValueType))).ToList();
            //「表示,値」(値が無ければ表示 = 値)
            return select.Candidates.Select(e => e.Split(',').Select(x => x.Trim()).ToArray()).Where(e => e.Length <= 2)
                .Select(e => e.Length == 2 ? new FieldCandidate(e[1], e[0]) : new FieldCandidate(e[0], null)).ToList();
        }

        /// <summary>中身を DB の列に入れる添付か (レコードと一緒に送る)。違えば置き場所に保存する (先にアップロードする)。</summary>
        public static bool IsDbContent(FileFieldDesign file) => !string.IsNullOrEmpty(file.DbColumnFileContent);

        public static long MaxFileSize(FileFieldDesign file)
            => file.MaxAllowedSize ?? (IsDbContent(file) ? FileFieldDesign.DefaultMaxAllowedSizeDbContent : FileFieldDesign.DefaultMaxAllowedSize);

        /// <summary>値を UTC で持つ項目か。</summary>
        public static bool IsUtc(FieldDesignBase field) => field is DateTimeFieldDesign { SaveAsUtc: true } or TimeFieldDesign { SaveAsUtc: true };

        /// <summary>楽観ロックの項目 (列のあるもの)。無ければ null。</summary>
        public static OptimisticLockingFieldDesign? Lock(ModuleDesign module)
            => module.Fields.OfType<OptimisticLockingFieldDesign>().FirstOrDefault(e => e.Name == SystemFieldNames.OptimisticLocking && !string.IsNullOrEmpty(e.DbColumn));

        /// <summary>レコードの Id の項目 (無いモジュールは null)。</summary>
        public static IdFieldDesign? IdField(ModuleDesign module) => module.Fields.OfType<IdFieldDesign>().FirstOrDefault(e => e.Name == SystemFieldNames.Id);

        /// <summary>レコードを書けるモジュールか (表の無いモジュール・クエリのモジュールは書けない)。</summary>
        public static bool HasWritableTable(ModuleDesign module) => !string.IsNullOrEmpty(module.DataSourceName) && !string.IsNullOrEmpty(module.DbTable) && !HasQuery(module);

        /// <summary>レコードを読めるモジュールか (表かクエリがある)。</summary>
        public static bool HasRecords(ModuleDesign module) => !string.IsNullOrEmpty(module.DataSourceName) && (!string.IsNullOrEmpty(module.DbTable) || HasQuery(module));

        static bool HasQuery(ModuleDesign module) => module.Fields.OfType<QueryFieldDesign>().Any();

        /// <summary>レコードを追加・更新・削除できるモジュールか (設計だけ。更新と削除は、レコードを指す Id が要る)。</summary>
        public static bool CanCreate(ModuleDesign module) => module.CanCreate && HasWritableTable(module);
        public static bool CanUpdate(ModuleDesign module) => module.CanUpdate && HasWritableTable(module) && IdField(module) != null;
        public static bool CanDelete(ModuleDesign module) => module.CanDelete && HasWritableTable(module) && IdField(module) != null;
    }
}
