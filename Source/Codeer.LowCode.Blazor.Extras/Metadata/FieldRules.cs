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

    /// <summary>項目の中の値 1 つ (設計の [DbColumn] が指す、データのプロパティ)。Column = 列の指定 (設計のプロパティ)、Data = 値の入るプロパティ、Type = 値の型 (扱えない型は null)。</summary>
    internal sealed record FieldMember(string Name, PropertyInfo Column, PropertyInfo Data, Type? Type, bool IsWriteOnly)
    {
        public object? Get(FieldDataBase data) => Data.GetValue(data);

        /// <summary>null を許さない型の値は、null を入れると型の既定値になる。</summary>
        public void Set(FieldDataBase data, object? value) => Data.SetValue(data, value);

        /// <summary>保存する前の仮の Id を入れられるか (保存のときに、本体が決まった Id に直す)。</summary>
        public bool CanRefer => Type == typeof(string) && Data.GetCustomAttribute<TemporaryIdStorableAttribute>() != null;
    }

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
        static readonly ConcurrentDictionary<Type, List<FieldMember>> _members = new();
        static readonly ConcurrentDictionary<Type, PropertyInfo?> _maxLengths = new();

        public static bool IsSystem(string name) => SystemNames.Contains(name);

        /// <summary>1 つの値を持つ項目の値の型 (<see cref="Simple"/> の型)。値の項目でなければ null。</summary>
        public static Type? ValueType(FieldDesignBase field) => HasHiddenColumn(field) ? null : _valueTypes.GetOrAdd(field.GetType(), _ =>
        {
            for (var type = field.CreateData()?.GetType(); type != null; type = type.BaseType)
            {
                if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(ValueFieldDataBase<>)) continue;
                return Simple(type.GetGenericArguments()[0]);
            }
            //データの型を自分で作った項目
            return Declared(field) is [{ Name: nameof(TextFieldData.Value), IsWriteOnly: false } value] ? value.Type : null;
        });

        //JSON の 1 つの値にできる型 (文字・数・真偽・日付と時刻)。違えば null
        static Type? Simple(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type == typeof(string) || type == typeof(bool) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || IsNumber(type) ? type : null;
        }

        public static bool IsNumber(Type? type) => type == typeof(decimal) || type == typeof(double) || type == typeof(float) || IsInteger(type);

        public static bool IsInteger(Type? type)
            => type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

        /// <summary>列を自分で宣言する項目か。添付・一覧・埋め込み・楽観ロックは別に扱い、サーバーだけが値を書く項目 (承認フローの参照など) は扱わない。</summary>
        static bool DeclaresValues(FieldDesignBase field)
            => field is not (FileFieldDesign or IOwnedRecordsFieldDesign or IChildRecordsFieldDesign or OptimisticLockingFieldDesign or IEditHistoryExcludedFieldDesign);

        //設計が宣言している値の全部 (列が設定されていないものも)
        static List<FieldMember> Declared(FieldDesignBase field) => !DeclaresValues(field) ? [] : _members.GetOrAdd(field.GetType(), type =>
        {
            var data = field.CreateData()?.GetType();
            var list = new List<FieldMember>();
            foreach (var column in type.GetProperties())
                if (column.GetCustomAttribute<DbColumnAttribute>() is { } declared && data?.GetProperties().FirstOrDefault(e => e.Name == declared.DataMember) is { CanRead: true, CanWrite: true } value)
                    list.Add(new FieldMember(value.Name, column, value, Simple(value.PropertyType), declared.IsWriteOnly));
            //派生した型で足した値は先に並ぶので、中心の値を前に出す
            return list.DistinctBy(e => e.Name).OrderBy(e => e.Name != nameof(TextFieldData.Value)).ToList();
        });

        /// <summary>
        /// 値を複数持つ項目か (期間の開始と終了・金額と通貨のように、2 つ以上の列に分けて入れる項目)。値は { 名前: 値 } の形で読み書きし、条件と並びでは「項目名.名前」で指す。
        /// 列の設定によらず、項目の型だけで決まる (設定を変えても、値の形は変わらない)。
        /// </summary>
        public static bool IsMultiple(FieldDesignBase field) => !HasHiddenColumn(field) && Declared(field).Where(e => !e.IsWriteOnly).ToList() is { Count: > 0 } members && members is not [{ Name: nameof(TextFieldData.Value) }];

        /// <summary>値を複数持つ項目の、読み書きできる値 (列が設定されていて、JSON の値にできる型のもの)。値が 1 つの項目は空。</summary>
        public static List<FieldMember> Members(FieldDesignBase field) => !IsMultiple(field) ? [] : Declared(field).Where(e => !e.IsWriteOnly && e.Type != null && ColumnOf(field, e).Length > 0).ToList();

        static readonly (string Name, string Data)[] _fileMembers = [("fileName", nameof(FileFieldData.FileName)), ("fileSize", nameof(FileFieldData.FileSize))];

        /// <summary>条件と並びで「項目名.名前」と指せる中の値。値を複数持つ項目の値と、添付の名前と大きさ (列が設定されているもの。名前は、読んだときに出る名前と同じ)。</summary>
        public static List<FieldMember> ConditionMembers(FieldDesignBase field)
        {
            if (field is not FileFieldDesign) return Members(field);
            var list = new List<FieldMember>();
            foreach (var column in typeof(FileFieldDesign).GetProperties())
                if (column.GetCustomAttribute<DbColumnAttribute>() is { } declared && _fileMembers.FirstOrDefault(e => e.Data == declared.DataMember) is { Name: { } name }
                    && column.GetValue(field) is string { Length: > 0 } && typeof(FileFieldData).GetProperty(declared.DataMember) is { } value)
                    list.Add(new FieldMember(name, column, value, Simple(value.PropertyType), false));
            return list;
        }

        /// <summary>値を入れる列の指定 (値を複数持つ項目は、その全部)。</summary>
        public static IEnumerable<(string Column, FieldMember? Member)> Columns(FieldDesignBase field)
            => IsMultiple(field) ? Members(field).Select(e => (ColumnOf(field, e), (FieldMember?)e)) : ValueColumn(field) is { Length: > 0 } column ? [(column, null)] : [];

        static string ColumnOf(FieldDesignBase field, FieldMember member) => member.Column.GetValue(field) as string ?? string.Empty;

        /// <summary>
        /// 書き込み専用の列を持つ項目か。本体は、その項目を丸ごと読み出さず、保存では列の全部を書く (今の値が分からないまま書くと、書かなかった値が空になる)。
        /// 値を読み書きできる項目としては扱わない。
        /// </summary>
        public static bool HasHiddenColumn(FieldDesignBase field) => Declared(field).Any(e => e.IsWriteOnly && ColumnOf(field, e).Length > 0);

        /// <summary>今の値を読めたとしても、ここでは扱えない値があるか (JSON の値にできない型)。書くときは今の値を残す。</summary>
        public static bool HasUnknownMember(FieldDesignBase field) => Declared(field).Any(e => !e.IsWriteOnly && e.Type == null && ColumnOf(field, e).Length > 0);

        /// <summary>値を複数持つ項目のデータに、ここでは扱えない型の値が入っているか。</summary>
        public static bool HasUnknownValue(FieldDesignBase field, FieldDataBase data) => IsMultiple(field) && Declared(field).Any(e => !e.IsWriteOnly && e.Type == null && e.Get(data) != null);

        /// <summary>保存する前の仮の Id を値に入れられる項目か (値を複数持つ項目は <see cref="FieldMember.CanRefer"/>)。</summary>
        public static bool CanRefer(FieldDesignBase field) => field is not JsonFieldDesign && Declared(field).Any(e => e is { Name: nameof(TextFieldData.Value), CanRefer: true });

        /// <summary>空の値のデータ。</summary>
        public static FieldDataBase EmptyData(FieldDesignBase field)
        {
            var data = field.CreateData()!;
            if (IsMultiple(field)) foreach (var member in Declared(field)) member.Set(data, null);
            return data;
        }

        /// <summary>値を複数持つ項目のデータの写し。</summary>
        public static FieldDataBase Copy(FieldDesignBase field, FieldDataBase data)
        {
            var copy = EmptyData(field);
            foreach (var member in Declared(field)) member.Set(copy, member.Get(data));
            return copy;
        }

        /// <summary>値を複数持つ項目の、2 つのデータの値が全部同じか。</summary>
        public static bool HasSameMembers(FieldDesignBase field, FieldDataBase x, FieldDataBase y) => Declared(field).All(e => Equals(e.Get(x), e.Get(y)));

        /// <summary>値を複数持つ項目が、必須なのに空か。中心の値 (Value) があればそれが空、無ければ全部が空。</summary>
        public static bool IsMissing(FieldDesignBase field, FieldDataBase data)
            => Members(field) is var members && members.FirstOrDefault(e => e.Name == nameof(TextFieldData.Value)) is { } value ? value.Get(data) is null or "" : members.All(e => e.Get(data) is null or "");

        /// <summary>値を入れる列の指定。</summary>
        public static string ValueColumn(FieldDesignBase field) => field switch
        {
            DbValueFieldDesignBase value => value.DbColumn,
            //列を自分で宣言する項目 (RichTextField・MarkdownField・ColorPickerField・アプリやほかのライブラリの項目)
            _ => Declared(field).FirstOrDefault(e => e is { Name: nameof(TextFieldData.Value), IsWriteOnly: false }) is { } value ? ColumnOf(field, value) : string.Empty,
        };

        /// <summary>DB の列に入る項目か。</summary>
        public static bool HasColumn(FieldDesignBase field) => field switch
        {
            FileFieldDesign file => !string.IsNullOrEmpty(file.DbColumnFileGuid) || !string.IsNullOrEmpty(file.DbColumnFileContent) || !string.IsNullOrEmpty(file.DbColumnFileName),
            ModuleFieldDesign embedded => !string.IsNullOrEmpty(embedded.DbColumn) && !string.IsNullOrEmpty(embedded.ModuleName),
            _ => Columns(field).Any(),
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
                && (field is FileFieldDesign || ValueType(field) != null || IsMultiple(field)) && (isOwnedRow ? field is JsonFieldDesign || JsonNodes.Parent(module, field) != null : HasColumn(field));

        /// <summary>
        /// 値の書き方をこちらで決められない項目か: 列に値を入れる項目なのに、レコードのコピーで値を写さないと宣言しているもの (コネクターの添付など。値は、そのレコードに付いたものを指す内部の形)。
        /// 値は読めるだけにする (普通の文字として書かせると、添付が壊れる)。
        /// </summary>
        public static bool IsOpaque(FieldDesignBase field) => field is IConfirmCopyFieldDesign { NeedCopy: false } && DeclaresValues(field);

        /// <summary>値を書ける項目か (権限は別。一覧と埋め込みは別に扱う)。</summary>
        public static bool IsWritable(ModuleDesign module, FieldDesignBase field)
            => !field.Name.Contains('.') && !IsOpaque(field) && !HasHiddenColumn(field) && !JsonNodes.HasUnreadableNode(module, field) && IsStored(module, field) && (!IsSystem(field.Name) || IsManualId(field))
                //JSON の項目に書いたキーは、同じ値を持つ項目に入れて保存する。その項目が 1 つも無ければ、書いても保存されない
                && (field is not JsonFieldDesign json || json.JsonFieldSettings.JsonNodes.Any(e => JsonNodes.Find(module, json, e.Key) is { } node && !JsonNodes.HasUnreadableNode(module, node.Field)));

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
        public static bool IsUtc(FieldDesignBase field) => IsUtc(field, ValueType(field));

        /// <summary>その型の値を UTC で持つ項目か (項目の型から派生して列を足した項目では、足した日時も項目の設定に従う)。</summary>
        public static bool IsUtc(FieldDesignBase field, Type? type) => field is DateTimeFieldDesign { SaveAsUtc: true } && type == typeof(DateTime) || field is TimeFieldDesign { SaveAsUtc: true } && type == typeof(TimeOnly);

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
