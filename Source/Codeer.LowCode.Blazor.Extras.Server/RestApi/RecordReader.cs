using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.Utils;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>読む項目。Values = 値の項目 (リンク越しを含む)、Records = 子の一覧と埋め込み (その先で読む項目)。</summary>
    internal sealed class RecordSelection
    {
        /// <summary>fields で一覧と埋め込みを辿れる段の上限 (自分の行を持つ一覧をいくらでも重ねさせない)。</summary>
        public const int MaxRecordDepth = 5;

        /// <summary>fields に書ける名前の数の上限。</summary>
        public const int MaxFields = 1000;

        //1 つの名前の区切りの上限 (リンクを辿る段を含む)
        const int MaxSegments = 20;

        public List<string> Values { get; } = [];
        public Dictionary<string, RecordSelection> Records { get; } = [];

        /// <summary>値の項目の全部。withRecords なら子の一覧と埋め込みも (その先は値の項目だけ)。</summary>
        /// <param name="withFileContent">
        /// 中身を DB の列に入れる添付も入れる。この添付は、読むと行ごとに中身までメモリに読む (応答に出すのは名前と大きさだけ) ので、
        /// 1 件の読み出しのレコード自身でだけ入れる。一覧・子の行・埋め込みでは、fields に書かれたときだけ読む
        /// </param>
        public static RecordSelection All(DesignData design, ModuleDesign module, bool withRecords, bool isOwnedRow = false, bool withFileContent = false)
        {
            var selection = new RecordSelection();
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.')))
            {
                if (FieldRules.IsReadable(module, field, isOwnedRow))
                {
                    if (withFileContent || field is not FileFieldDesign file || !FieldRules.IsDbContent(file)) selection.Values.Add(field.Name);
                }
                else if (withRecords && RecordModule(design, field) is { } target) selection.Records[field.Name] = All(design, target.Module, withRecords: false, target.IsOwned);
            }
            return selection;
        }

        /// <summary>
        /// fields の指定から作る。「項目名」「リンクの項目名.項目名」、子の一覧と埋め込みは「一覧の項目名」(値の項目の全部) か「一覧の項目名.項目名」。
        /// </summary>
        public static RecordSelection Parse(DesignData design, ModuleDesign module, IReadOnlyCollection<string> fields)
        {
            if (fields.Count > MaxFields || fields.Any(IsTooLong))
                throw RecordException.Invalid("fields", RecordErrorCodes.InvalidQuery, string.Format(Resources.RestApi_TooManyFields, MaxFields, MaxSegments));
            return Parse(design, module, fields, isOwnedRow: false, depth: 0);
        }

        /// <summary>名前の区切りが多すぎるか。</summary>
        public static bool IsTooLong(string name) => name.AsSpan().Count('.') >= MaxSegments;

        static RecordSelection Parse(DesignData design, ModuleDesign module, IEnumerable<string> fields, bool isOwnedRow, int depth)
        {
            var selection = new RecordSelection();
            foreach (var group in fields.Select(e => e.Trim()).Distinct().GroupBy(e => e.Split('.')[0]))
            {
                var field = module.Fields.FirstOrDefault(e => e.Name == group.Key);
                if (field != null && RecordModule(design, field) is { } target)
                {
                    if (depth >= MaxRecordDepth) throw RecordException.Invalid("fields", RecordErrorCodes.InvalidQuery, string.Format(Resources.RestApi_FieldsTooDeep, MaxRecordDepth));
                    var inner = group.Where(e => e != group.Key).Select(e => e[(group.Key.Length + 1)..]).ToList();
                    selection.Records[group.Key] = group.Contains(group.Key) && inner.Count == 0
                        ? All(design, target.Module, withRecords: false, target.IsOwned)
                        : Parse(design, target.Module, group.Contains(group.Key) ? inner.Concat(All(design, target.Module, false, target.IsOwned).Values) : inner, target.IsOwned, depth + 1);
                    continue;
                }
                foreach (var name in group)
                {
                    //Id と版は fields の外に必ず出す
                    if (name is SystemFieldNames.Id or SystemFieldNames.OptimisticLocking) continue;
                    var path = ModuleDataConverter.FindPath(design, module, name);
                    if (path?.Member != null) throw RecordException.Invalid("fields", RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_MemberOnly, name, path.Name));
                    if (path == null || path.ThroughRecords || !FieldRules.IsReadable(module, path.Field, isOwnedRow))
                        throw RecordException.Invalid("fields", RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, module.Name, name));
                    selection.Values.Add(name);
                }
            }
            return selection;
        }

        //子の一覧か埋め込みの行のモジュール
        static (ModuleDesign Module, bool IsOwned)? RecordModule(DesignData design, FieldDesignBase field)
        {
            if (FieldRules.EmbeddedModule(design, field) is { } embedded) return (embedded, false);
            return ChildRecords.Of(design, field) is { } child ? (child.Module, child.IsDataOwner) : null;
        }
    }

    /// <summary>
    /// 現在のユーザーの権限でレコードを読み、API の形にする。読むのは全部 <see cref="ModuleDataIO.GetListAsync(SearchCondition, int)"/> (権限・削除済みの除外・最大件数は本体が掛ける)。
    /// </summary>
    internal sealed class RecordReader(ModuleDataIO io, DesignData design, int maxChildRecords, int maxTotalChildRecords = int.MaxValue)
    {
        //この要求で読んだ子の行の数
        long _childRecords;

        readonly Dictionary<string, bool> _linkedReadable = [];

        public ModuleDesign FindModule(string module) => design.Modules.Find(module) ?? throw RecordException.ModuleNotFound(module);

        /// <summary>
        /// モジュールを探し、現在のユーザーが読める (forWrite なら書ける) かを先に確かめる。
        /// 読み書きそのものは後で本体が判定する。ここで見るのは、使えないモジュールの項目名や候補値を、書き方の誤りの応答から知られないようにするため。
        /// </summary>
        public async Task<ModuleDesign> OpenModuleAsync(string module, bool forWrite = false)
        {
            var design = FindModule(module);
            try
            {
                //無い項目の名前で聞くと、モジュールの判定 (通らなければ LowCodeAccessDeniedException) だけが行われる
                if (forWrite) await io.AuthorizationChecker.CheckFieldUserWriteAsync(module, string.Empty);
                else await io.AuthorizationChecker.CheckFieldUserReadAsync(module, string.Empty);
            }
            catch (LowCodeException e) when (e is not LowCodeAccessDeniedException) { }
            return design;
        }

        /// <summary>Id の一致の条件。複合キーは項目ごとに分ける。形が合わない Id は null (そのレコードは無い)。</summary>
        public static MatchConditionBase? IdCondition(ModuleDesign module, string id)
        {
            var field = FieldRules.IdField(module);
            if (field == null || string.IsNullOrEmpty(id)) return null;
            if (field.CompositeIdVariables.Count == 0) return Equal(SystemFieldNames.Id + ".Value", id);
            var parts = id.Split(field.CompositeIdSeparator);
            if (parts.Length != field.CompositeIdVariables.Count) return null;
            return MultiMatchCondition.And(field.CompositeIdVariables.Select((e, i) => Equal(e, parts[i])).ToArray());

            static MatchConditionBase Equal(string variable, string value)
                => new FieldValueMatchCondition { SearchTargetVariable = variable, Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create(value) };
        }

        /// <summary>Id の変数 (並びの最後に足す。複合キーは構成する項目の全部)。</summary>
        public static List<string> IdVariables(ModuleDesign module)
        {
            var field = FieldRules.IdField(module);
            if (field == null) return [];
            return field.CompositeIdVariables.Count == 0 ? [SystemFieldNames.Id + ".Value"] : field.CompositeIdVariables.ToList();
        }

        /// <summary>1 件を読む。無い・読めないなら null。</summary>
        public async Task<Dictionary<string, object?>?> ReadAsync(ModuleDesign module, string id, RecordSelection selection)
        {
            var condition = IdCondition(module, id);
            if (condition == null) return null;
            var search = new SearchCondition(module.Name) { Condition = condition, LimitCount = 1 };
            Paging<ModuleData> page;
            try
            {
                page = await ReadPageAsync(module, search, 0, selection);
            }
            //数値の Id の列に数値でない文字を渡した
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                return null;
            }
            return page.Items.Count == 0 ? null : await ToRecordAsync(module, page.Items[0], selection);
        }

        /// <summary>条件に合う行を、API の形にするのに要る列を足して読む。</summary>
        public Task<Paging<ModuleData>> ReadPageAsync(ModuleDesign module, SearchCondition condition, int pageIndex, RecordSelection selection)
        {
            condition.SelectFields = SelectFields(module, selection);
            return io.GetListAsync(condition, pageIndex);
        }

        List<string> SelectFields(ModuleDesign module, RecordSelection selection)
        {
            var names = new List<string>();
            if (FieldRules.IdField(module) != null) names.Add(SystemFieldNames.Id);
            names.AddRange(IdVariables(module).Select(e => new VariableName(e).FieldName.FullName));
            if (FieldRules.Lock(module) != null) names.Add(SystemFieldNames.OptimisticLocking);
            names.AddRange(selection.Values);
            names.AddRange(ConditionFields(module));
            foreach (var name in selection.Records.Keys)
            {
                var child = ChildRecords.Of(design, module.Fields.First(e => e.Name == name));
                if (child == null || child.IsDataOwner) names.Add(name);
                else names.AddRange(child.ParentFields().Where(e => module.Fields.Any(f => f.Name == e)));
            }
            return names.Distinct().ToList();
        }

        /// <summary>
        /// 項目の権限のあるモジュールで、権限の条件 (行の閲覧条件・PermissionField の読み取り条件) が見る項目。
        /// <see cref="FindDeniedAsync"/> の判定に値が要るので一緒に読む (応答には出さない)。
        /// </summary>
        public IEnumerable<string> ConditionFields(ModuleDesign module)
        {
            var permissions = module.Fields.OfType<PermissionFieldDesign>().ToList();
            if (permissions.Count == 0) return [];
            return permissions.Select(e => (ModuleMatchCondition)e.ReadCondition).Append(module.DataReadCondition)
                .SelectMany(e => e.GetFieldValueConditions().Select(c => c.SearchTargetVariable)
                    .Concat(e.GetFieldVariableConditions().SelectMany(c => new[] { c.SearchTargetVariable, c.Variable })))
                .Select(e => new VariableName(e).FieldName.FullName)
                .Where(e => ModuleDataConverter.FindPath(design, module, e) is { ThroughRecords: false }).Distinct();
        }

        /// <summary>読んだ行を API の形に。</summary>
        public async Task<Dictionary<string, object?>> ToRecordAsync(ModuleDesign module, ModuleData row, RecordSelection selection, bool withModule = true, bool isOwnedRow = false)
        {
            var record = new Dictionary<string, object?>();
            if (withModule) record["module"] = module.Name;
            var id = ModuleDataValues.GetId(row);
            if (id.Length > 0) record["id"] = id;
            if (RecordValues.Version(module, row) is { } version) record["version"] = version;

            var fields = new Dictionary<string, object?>();
            record["fields"] = fields;
            var missing = selection.Values.Where(e => !row.Fields.ContainsKey(e)).ToList();
            var denied = isOwnedRow ? [] : await FindDeniedAsync(module, row, missing);
            foreach (var name in selection.Values.Where(e => !denied.Contains(e)))
            {
                fields[name] = RecordValues.ToJson(ModuleDataConverter.FindField(design, module, name)!, row.Fields.GetValueOrDefault(name));
            }

            var incomplete = new List<string>();
            foreach (var (name, inner) in selection.Records)
            {
                var field = module.Fields.First(e => e.Name == name);
                try
                {
                    if (field is ModuleFieldDesign embedded)
                    {
                        var reference = row.Fields.GetValueOrDefault(name) as ModuleFieldData;
                        if (reference == null && (await FindDeniedAsync(module, row, [name])).Contains(name)) continue;
                        //指すレコードが無くても、埋め込みのモジュールを読めない人には出さない
                        var target = await OpenModuleAsync(embedded.ModuleName);
                        if (string.IsNullOrEmpty(reference?.Id)) { fields[name] = null; continue; }
                        CountChildRecords(1);
                        var record1 = await ReadAsync(target, reference.Id, inner);
                        record1?.Remove("module");
                        if (record1 != null) fields[name] = record1;
                        continue;
                    }

                    var child = ChildRecords.Of(design, field)!;
                    if (child.IsDataOwner)
                    {
                        if (!row.Fields.ContainsKey(name) && (await FindDeniedAsync(module, row, [name])).Contains(name)) continue;
                        var owned = new List<object?>();
                        foreach (var e in (row.Fields.GetValueOrDefault(name) as ListFieldData)?.Children ?? []) owned.Add(await ToRecordAsync(child.Module, e, inner, withModule: false, isOwnedRow: true));
                        fields[name] = owned;
                        continue;
                    }

                    if ((await FindDeniedAsync(module, row, [name])).Contains(name)) continue;
                    var condition = await CreateChildConditionAsync(module, row, child);
                    condition.LimitCount = Math.Min(maxChildRecords, child.Module.MaxReadCount ?? int.MaxValue);
                    var page = await ReadPageAsync(child.Module, condition, 0, inner);
                    CountChildRecords(Math.Max(1, page.Items.Count));
                    var rows = new List<object?>();
                    foreach (var e in page.Items) rows.Add(await ToRecordAsync(child.Module, e, inner, withModule: false));
                    fields[name] = rows;
                    if (rows.Count < page.TotalCount) incomplete.Add(name);
                }
                //子のモジュールを読めない人には、項目ごと出さない
                catch (LowCodeAccessDeniedException) { }
            }
            if (incomplete.Count > 0) record["incomplete"] = incomplete;
            return record;
        }

        void CountChildRecords(int count)
        {
            if ((_childRecords += count) > maxTotalChildRecords)
                throw RecordException.Invalid("fields", RecordErrorCodes.TooManyRecords, string.Format(Resources.RestApi_TooManyChildRecords, maxTotalChildRecords));
        }

        /// <summary>子の一覧の行を読む条件 (親の値を入れたもの + 一覧の並び + Id)。</summary>
        public async Task<SearchCondition> CreateChildConditionAsync(ModuleDesign parentDesign, ModuleData parent, ChildRecords child)
        {
            var user = await io.AuthorizationChecker.GetCurrentUserAsync();
            var bound = child.Bind(parentDesign, parent, design.Modules.Find(user?.Name ?? string.Empty), user);
            var condition = new SearchCondition(child.Module.Name) { Condition = bound.Condition, SortConditions = child.Condition.SortConditions.JsonClone() };
            AddIdSort(child.Module, condition);
            return condition;
        }

        public static void AddIdSort(ModuleDesign module, SearchCondition condition)
        {
            foreach (var variable in IdVariables(module).Where(e => condition.SortConditions.All(s => s.Variable != e))) condition.SortConditions.Add(new SortCondition { Variable = variable });
        }

        /// <summary>
        /// 読んだ行に無い項目のうち、値が空なのではなく読む権限が無くて落とされたもの。
        /// 自分の項目は、空の値を足した写しに本体の判定 (RestrictToReadableAsync) を当てて、消えるかで見分ける。
        /// </summary>
        public async Task<HashSet<string>> FindDeniedAsync(ModuleDesign module, ModuleData row, IReadOnlyCollection<string> names)
        {
            var denied = new HashSet<string>();
            foreach (var name in names.Where(e => e.Contains('.')))
                if (!await IsLinkedReadableAsync(module, name)) denied.Add(name);

            var own = names.Where(e => !e.Contains('.')).ToList();
            if (own.Count == 0 || !module.Fields.OfType<PermissionFieldDesign>().Any()) return denied;

            var absent = module.Fields.Where(e => !e.Name.Contains('.') && !row.Fields.ContainsKey(e.Name) && e.CreateData() != null).ToList();
            while (true)
            {
                var copy = row.JsonClone();
                foreach (var field in absent) copy.Fields[field.Name] = FieldRules.EmptyData(field);
                if (!await io.AuthorizationChecker.RestrictToReadableAsync(copy)) return [.. denied, .. own];
                //落ちた項目は、ほかの項目の条件に空の値として使われないように外して、もう一度見る
                if (absent.RemoveAll(e => !copy.Fields.ContainsKey(e.Name)) == 0) break;
            }
            foreach (var name in own.Where(e => !row.Fields.ContainsKey(e) && absent.All(f => f.Name != e))) denied.Add(name);
            return denied;
        }

        //リンク越しの項目は、辿るモジュールと項目を現在のユーザーが読めるかで決める
        async Task<bool> IsLinkedReadableAsync(ModuleDesign module, string name)
        {
            var key = module.Name + "/" + name;
            if (_linkedReadable.TryGetValue(key, out var readable)) return readable;
            try
            {
                var current = module;
                foreach (var segment in name.Split('.'))
                {
                    if (current == null) break;
                    var field = await io.AuthorizationChecker.CheckFieldUserReadAsync(current.Name, segment);
                    current = design.Modules.Find(ModuleDataConverter.TargetModuleName(design, field));
                }
                readable = true;
            }
            catch (LowCodeException)
            {
                readable = false;
            }
            return _linkedReadable[key] = readable;
        }
    }
}
