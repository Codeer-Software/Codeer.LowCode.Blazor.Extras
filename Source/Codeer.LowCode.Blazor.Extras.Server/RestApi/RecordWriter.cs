using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataLogic;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// レコードの追加・更新・upsert・削除。操作の全部を画面の保存と同じ形の <see cref="ModuleSubmitData"/> に直し、
    /// <see cref="ModuleDataIO.SubmitWithTransactionAsync"/> へ 1 回で渡す (全部成功か全部取り消し)。
    /// 権限は本体が見る。ここで見るのは、書き方の誤りと、画面が入力のときに行う検査 (必須・長さ・範囲・候補・追加と更新と削除の可否)。
    /// </summary>
    /// <param name="findWholeLists">
    /// 書く側が、レコードの一覧の行の全部を読めるか (モジュール, Id → 一覧の名前 → 読めるか)。渡すと、読めない一覧の丸ごとの入れ替えを断る。
    /// 読み出しが行を切り詰める MCP の道具が渡す (REST は切り詰めを incomplete で知らせ、上限は maxChildRecords と同じ)
    /// </param>
    internal sealed class RecordWriter(ModuleDataIO io, DesignData design, RecordFiles files, int maxChildRecords, Func<Exception, bool>? isUniqueViolation, ILogger? logger,
        Func<ModuleDesign, string, Task<Func<string, bool>>>? findWholeLists = null)
    {
        readonly RecordReader _reader = new(io, design, 0);
        readonly Dictionary<string, Plan> _refs = [];
        readonly HashSet<string> _touched = [];
        ModuleData? _user;

        //操作 1 つの保存の内容
        sealed class Plan
        {
            public required ModuleDesign Module { get; init; }
            public required ModuleSubmitData Submit { get; init; }
            public string Status { get; set; } = RecordWriteResult.Updated;
            public List<RecordError> Errors { get; } = [];
            //追加するレコードのデータ (同じ batch の後の操作が ref で書き足す)
            public ModuleData? Added { get; set; }
            public ModuleData? Editing { get; set; }
            public bool AnyVersion { get; init; }
            //保存で版を確かめる行
            public List<(ModuleDesign Module, string Id, string Version)> Checked { get; } = [];
            public bool NeedsEditingData { get; set; }
            //誤りに、権限が無くて断ったものがある
            public bool IsDenied { get; set; }
            public bool HasChanges => Submit.Add.Count + Submit.Update.Count + Submit.Delete.Count > 0;
        }

        /// <summary>操作の全部を 1 つのトランザクションで行う。誤り・失敗は <see cref="RecordException"/>。</summary>
        /// <param name="isBatch">誤りに操作の番号を付ける</param>
        public async Task<List<RecordWriteResult>> ExecuteAsync(IReadOnlyList<RecordOperation> operations, bool isBatch)
        {
            _user = await io.AuthorizationChecker.GetCurrentUserAsync();
            var plans = new List<Plan>();
            var statuses = new List<string>();
            for (var i = 0; i < operations.Count; i++)
            {
                try
                {
                    var (plan, status) = await PlanAsync(operations[i]);
                    plans.Add(plan);
                    statuses.Add(status);
                    if (operations[i].Ref is { Length: > 0 } name && !_refs.TryAdd(name, plan))
                        throw RecordException.Invalid("ref", RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_DuplicateRef, name));
                }
                catch (RecordException e)
                {
                    if (isBatch) e.Operation = i;
                    foreach (var operation in operations) AuditContext.Current?.AddTarget(operation.Module, operation.Id, operation.Method.ToString());
                    throw;
                }
            }

            var submits = plans.Distinct().Where(e => e.HasChanges).ToList();
            foreach (var plan in submits.Where(e => e.NeedsEditingData)) plan.Submit.CurrentEditingData = plan.Editing;
            var ids = plans.Distinct().ToDictionary(e => e, e => e.Submit.Id);
            if (submits.Count > 0)
            {
                var results = await io.SubmitWithTransactionAsync(submits.Select(e => e.Submit).ToList());
                var failed = results.FirstOrDefault(e => !string.IsNullOrEmpty(e.ExceptionMessage));
                if (failed != null) throw await CreateFailureAsync(failed, plans, isBatch);
                for (var i = 0; i < submits.Count; i++) ids[submits[i]] = results[i].DestinationId;
            }

            var list = new List<RecordWriteResult>();
            for (var i = 0; i < plans.Count; i++)
            {
                list.Add(new RecordWriteResult(ids[plans[i]], statuses[i] == RecordWriteResult.Deleted ? null : await FindSavedVersionAsync(plans[i].Module, ids[plans[i]]), statuses[i]));
            }
            return list;
        }

        async Task<(Plan Plan, string Status)> PlanAsync(RecordOperation operation)
        {
            //追加には読む権限は要らない (本体の規則)
            var module = await _reader.OpenModuleAsync(operation.Module, forWrite: true);
            if (operation.Method != RecordMethod.Create) await _reader.OpenModuleAsync(operation.Module);
            if (operation.IdRef != null)
            {
                if (!_refs.TryGetValue(operation.IdRef, out var target) || target.Module != module || target.Status == RecordWriteResult.Deleted)
                    throw RecordException.Invalid("id", RecordErrorCodes.UnknownRef, string.Format(Resources.RestApi_UnknownRef, operation.IdRef));
                if (target.Added == null) return await PlanExistingAsync(module, operation, target.Submit.Id);
                //まだ保存していないレコードへの更新は、その追加に書き足す
                if (operation.Method != RecordMethod.Update)
                    throw RecordException.Invalid("id", RecordErrorCodes.NotAllowed, Resources.RestApi_DeleteAddedRecord);
                await ApplyAsync(target, module, target.Added, null, target.Editing!, operation.Fields, string.Empty);
                SetEditing(target.Editing!, target.Added);
                ThrowIfInvalid(target);
                return (target, RecordWriteResult.Updated);
            }

            switch (operation.Method)
            {
                case RecordMethod.Create:
                    return (await PlanAddAsync(module, operation), RecordWriteResult.Created);
                case RecordMethod.Upsert:
                    return await PlanUpsertAsync(module, operation);
                default:
                    return await PlanExistingAsync(module, operation, operation.Id);
            }
        }

        async Task<(Plan, string)> PlanExistingAsync(ModuleDesign module, RecordOperation operation, string id)
            => operation.Method == RecordMethod.Delete
                ? (await PlanDeleteAsync(module, operation, id), RecordWriteResult.Deleted)
                : (await PlanUpdateAsync(module, operation, id, await ReadCurrentAsync(module, id, LinkedNames(module, [operation.Fields]), operation.Fields)), RecordWriteResult.Updated);

        static void ThrowIfInvalid(Plan plan)
        {
            if (plan.Errors.Count > 0) throw RecordException.FromErrors(plan.Errors, plan.IsDenied);
        }

        //同じレコードへの操作を 1 つの batch に 2 つ書くと、後の操作の版が必ず食い違う
        void CheckOnce(ModuleDesign module, string key)
        {
            if (!_touched.Add(module.Name + "\n" + key)) throw RecordException.Invalid("id", RecordErrorCodes.NotAllowed, Resources.RestApi_SameRecordTwice);
        }

        async Task<Plan> PlanAddAsync(ModuleDesign module, RecordOperation operation, string? keyField = null, JsonElement? keyValue = null)
        {
            if (!FieldRules.CanCreate(module)) throw RecordException.MethodNotAllowed(module.Name);
            var plan = new Plan { Module = module, Submit = new ModuleSubmitData { ModuleName = module.Name }, AnyVersion = operation.Version == RecordOperation.AnyVersion };
            var data = await AddRowAsync(plan, module, operation.Fields, string.Empty, null, keyField, keyValue);
            ThrowIfInvalid(plan);
            plan.Status = RecordWriteResult.Created;
            plan.Added = data;
            plan.Submit.Id = ModuleDataValues.GetId(data);
            return plan;
        }

        async Task<Plan> PlanUpdateAsync(ModuleDesign module, RecordOperation operation, string id, ModuleData current)
        {
            if (!module.CanUpdate || !FieldRules.HasWritableTable(module)) throw RecordException.MethodNotAllowed(module.Name);
            CheckOnce(module, id);
            var plan = new Plan { Module = module, Submit = new ModuleSubmitData { ModuleName = module.Name, Id = id }, AnyVersion = operation.Version == RecordOperation.AnyVersion };
            plan.Editing = await UpdateRowAsync(plan, module, current, operation.Fields, operation.Version, string.Empty, null);
            ThrowIfInvalid(plan);
            return plan;
        }

        async Task<(Plan, string)> PlanUpsertAsync(ModuleDesign module, RecordOperation operation)
        {
            var field = operation.KeyField.Contains('.') ? null : module.Fields.FirstOrDefault(e => e.Name == operation.KeyField);
            var type = field == null ? null : FieldRules.ValueType(field);
            if (field == null || type == null || FieldRules.IsMultiple(field) || !FieldRules.HasColumn(field) || field is JsonFieldDesign or PasswordFieldDesign || FieldRules.IsOpaque(field) || FieldRules.IsSystem(field.Name) && field is not IdFieldDesign)
                throw RecordException.Invalid("key.field", RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_InvalidKey, module.Name, operation.KeyField));

            //読む権限の無い項目は、値の型を見る前に断る
            if (module.Fields.OfType<PermissionFieldDesign>().Any()) await io.AuthorizationChecker.CheckFieldUserReadAsync(module.Name, field.Name);

            object? value;
            try
            {
                value = operation.KeyText != null ? RecordValues.Parse(field, type, operation.KeyText) : RecordValues.RawValue(ConvertValue(field, operation.KeyValue));
            }
            catch (FormatException e)
            {
                throw RecordException.Invalid("key.value", RecordErrorCodes.InvalidType, e.Message);
            }
            if (value is null or "") throw RecordException.Invalid("key.value", RecordErrorCodes.Required, Resources.RestApi_Required);
            CheckOnce(module, field.Name + "=" + Convert.ToString(value, CultureInfo.InvariantCulture));

            var condition = field is IdFieldDesign && field.Name == SystemFieldNames.Id
                ? RecordReader.IdCondition(module, (string)value)
                : new FieldValueMatchCondition { SearchTargetVariable = field.Name + ".Value", Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create(value) };
            var linked = LinkedNames(module, [operation.Fields]);
            var unreadFiles = UnreadFiles(module, [operation.Fields]);
            List<ModuleData> rows = condition == null ? [] : (await io.GetListAsync(new SearchCondition(module.Name) { Condition = condition, SelectFields = CurrentFields(module, linked, unreadFiles), LimitCount = module.MaxReadCount == 1 ? 1 : 2 }, 0)).Items;
            if (rows.Count > 1) throw new RecordException(StatusCodes.Status409Conflict, RecordErrorCodes.Duplicate, string.Format(Resources.RestApi_KeyNotUnique, module.Name, field.Name));
            //id も書かれていたら、キーで見つかったレコードのものであること
            if (operation.Id.Length > 0 && (rows.Count == 0 || ModuleDataValues.GetId(rows[0]) != operation.Id)) throw RecordException.Invalid("id", RecordErrorCodes.InvalidValue, Resources.RestApi_IdMismatch);
            var key = JsonSerializer.SerializeToElement(RecordValues.ToJson(field, RecordValues.Create(field, value)), RecordValues.JsonOptions);
            if (rows.Count == 1)
            {
                //キーと違う値を書くと、次の同じ要求が別のレコードを足してしまう
                if (operation.Fields.TryGetProperty(field.Name, out var sent) && !SameJson(sent, key)) throw RecordException.Invalid(field.Name, RecordErrorCodes.InvalidValue, Resources.RestApi_KeyMismatch);
                await FillEmptyAsync(module, rows[0], linked, unreadFiles);
                return (await PlanUpdateAsync(module, operation, ModuleDataValues.GetId(rows[0]), rows[0]), RecordWriteResult.Updated);
            }
            if (field.Name == SystemFieldNames.Id && field is not IdFieldDesign { IsManualInput: true, CompositeIdVariables.Count: 0 }) throw RecordException.RecordNotFound(module.Name, (string)value);
            //版を指定した = あるはずのレコードが無い
            if (!string.IsNullOrEmpty(operation.Version) && operation.Version != RecordOperation.AnyVersion) throw RecordException.Conflict(module.Name, Convert.ToString(value, CultureInfo.InvariantCulture)!);
            return (await PlanAddAsync(module, operation, field.Name, key), RecordWriteResult.Created);
        }

        async Task<Plan> PlanDeleteAsync(ModuleDesign module, RecordOperation operation, string id)
        {
            if (!module.CanDelete || !FieldRules.HasWritableTable(module)) throw RecordException.MethodNotAllowed(module.Name);
            CheckOnce(module, id);
            var current = await ReadCurrentAsync(module, id);
            var plan = new Plan
            {
                Module = module, Submit = new ModuleSubmitData { ModuleName = module.Name, Id = id }, Status = RecordWriteResult.Deleted,
                Editing = current, AnyVersion = operation.Version == RecordOperation.AnyVersion,
            };
            DeleteRow(plan, module, current, operation.Version, string.Empty);
            ThrowIfInvalid(plan);
            return plan;
        }

        //ExecuteSql はパラメータの値を、JSON の列は書かないノードの値を、編集中のレコードから取る
        static bool UsesEditingData(ModuleDesign module) => module.Fields.Any(e => e is ExecuteSqlFieldDesign or JsonFieldDesign);

        #region 行の追加・更新・削除

        //行を 1 つ足す。fixedValues = 一覧の条件が決める値 (親への結び付きと固定値)
        async Task<ModuleData> AddRowAsync(Plan plan, ModuleDesign module, JsonElement fields, string path, FixedValues? fixedValues, string? keyField = null, JsonElement? keyValue = null)
        {
            var data = new ModuleData { Name = module.Name };
            var idField = FieldRules.IdField(module);
            var isComposite = idField?.CompositeIdVariables.Count > 0;
            if (idField != null && !isComposite && !idField.IsManualInput) data.Fields[SystemFieldNames.Id] = IdFieldData.NewId();
            if (FieldRules.Lock(module) != null) data.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData();

            var editing = new ModuleData { Name = module.Name };
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.')))
                if (field.CreateData() is { } empty) editing.Fields[field.Name] = empty;

            //キーの項目は、書かれていなければ足す。違う値が書かれていれば誤り
            if (keyField != null && fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty(keyField, out var sent) && !SameJson(sent, keyValue!.Value))
                plan.Errors.Add(new RecordError(Join(path, keyField), RecordErrorCodes.InvalidValue, Resources.RestApi_KeyMismatch));
            if (keyField != null) ApplyValue(plan, module, module.Fields.First(e => e.Name == keyField), data, null, keyValue!.Value, Join(path, keyField));

            if (isComposite)
            {
                //複合キーの Id は、構成する項目の値をつないだもの。子の行の結び付きに使うので、一覧より先に値だけ入れる
                await ApplyAsync(plan, module, data, null, editing, fields, path, fixedValues, onlyValues: true);
                data.Fields[SystemFieldNames.Id] = CompositeId(idField!, data);
                await ApplyAsync(plan, module, data, null, editing, fields, path, fixedValues, onlyRecords: true);
            }
            else
            {
                await ApplyAsync(plan, module, data, null, editing, fields, path, fixedValues);
            }

            foreach (var field in module.Fields.Where(e => FieldRules.IsRequired(e) && (FieldRules.IsWritable(module, e) || FieldRules.EmbeddedModule(design, e) != null)))
                if (IsMissing(field, data.Fields.GetValueOrDefault(field.Name)) && !HasError(plan, field, Join(path, field.Name))) AddRequired(plan, Join(path, field.Name));
            await HideNamesAsync(plan, module, data, fields, path, keyField);

            plan.Submit.Add.Insert(path.Length == 0 ? 0 : plan.Submit.Add.Count, data);
            plan.NeedsEditingData |= UsesEditingData(module);
            if (path.Length == 0) plan.Editing = editing;
            SetEditing(editing, data);
            _editing[data] = editing;
            return data;
        }

        //書かれていない項目 (必須・一覧の条件で入る値) のうち、現在のユーザーに見えないものは、保存すると本体が名前つきで断る。名前を出さない誤りにして先に断る
        async Task HideNamesAsync(Plan plan, ModuleDesign module, ModuleData data, JsonElement fields, string path, string? keyField)
        {
            //列に JSON で持つ行のモジュールはレコードを持たないことがあるので、画面だけのモジュールも含めて判定する
            var metadata = new AppMetadataBuilder(design, design.PageFrames, new MetadataAccess(io.AuthorizationChecker), includesScreens: true);
            foreach (var field in module.Fields.Where(e => !FieldRules.IsSystem(e.Name) && e.Name != keyField && !IsWritten(fields, e.Name)))
            {
                var at = Join(path, field.Name);
                if (!data.Fields.ContainsKey(field.Name) && !HasError(plan, field, at) || JsonNodes.Parent(module, field) is { } json && IsWritten(fields, json.Name)) continue;
                if (await metadata.CanShowAsync(module, field.Name)) continue;
                plan.IsDenied = true;
                plan.Errors.RemoveAll(e => IsErrorOf(e, field, at));
                var row = path.Length == 0 ? "fields" : path;
                if (plan.Errors.All(e => e.Path != row)) plan.Errors.Add(new RecordError(row, RecordErrorCodes.NotAllowed, Resources.RestApi_HiddenFieldNeeded));
            }
        }

        static IdFieldData CompositeId(IdFieldDesign field, ModuleData data) => new(string.Join(field.CompositeIdSeparator, field.CompositeIdVariables.Select(e =>
            data.TryGetVariableValue(e, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : string.Empty)));

        //書く内容を編集中の内容に重ねる (埋め込みと子の一覧は、行を組み立てたところで入れてある)
        static void SetEditing(ModuleData editing, ModuleData data)
        {
            foreach (var (name, value) in data.Fields)
                if (value is not (ModuleFieldData or ListFieldData { IsReplaceAll: true })) editing.Fields[name] = value;
        }

        //行 → 編集中の内容 (親の編集中の内容に入れるため)
        readonly Dictionary<ModuleData, ModuleData> _editing = new(ReferenceEqualityComparer.Instance);

        //今の行を更新する。変わる項目が無ければ何も足さない。戻り値は編集中の内容
        async Task<ModuleData> UpdateRowAsync(Plan plan, ModuleDesign module, ModuleData current, JsonElement fields, string? version, string path, FixedValues? fixedValues)
        {
            //読んだ後に変わっていれば、書いた値の誤りより先に伝える (UpdatedAt なども変わっているので、送り返された古い値を誤りと言わない)
            if (!string.IsNullOrEmpty(version) && version != RecordOperation.AnyVersion && RecordValues.Version(module, current) is { } currentVersion && currentVersion != version)
                throw RecordException.Conflict(module.Name, ModuleDataValues.GetId(current));

            var update = new ModuleData { Name = module.Name };
            var editing = current.JsonClone();
            var errors = plan.Errors.Count;
            var submitted = plan.Submit.Add.Count + plan.Submit.Update.Count + plan.Submit.Delete.Count;
            await ApplyAsync(plan, module, update, current, editing, fields, path, fixedValues);
            var isChanged = update.Fields.Count > 0 || submitted != plan.Submit.Add.Count + plan.Submit.Update.Count + plan.Submit.Delete.Count;
            if (!isChanged || plan.Errors.Count != errors)
            {
                //古い版を指定した要求は、変わる項目が無くても古いと伝える
                if (isChanged || !string.IsNullOrEmpty(version)) CheckVersion(plan, module, current, version, path);
                return editing;
            }

            CheckVersion(plan, module, current, version, path);
            SetEditing(editing, update);
            var id = ModuleDataValues.GetId(current);
            if (update.Fields.GetValueOrDefault(SystemFieldNames.Id) is IdFieldData { Value: { } newId }) update.Fields[SystemFieldNames.Id] = new IdFieldData($"@replace:{id}->{newId}");
            else update.Fields[SystemFieldNames.Id] = new IdFieldData(id);
            if (current.Fields.TryGetValue(SystemFieldNames.OptimisticLocking, out var locking)) update.Fields[SystemFieldNames.OptimisticLocking] = locking;
            editing.Fields[SystemFieldNames.Id] = update.Fields[SystemFieldNames.Id];

            plan.Submit.Update.Insert(path.Length == 0 ? 0 : plan.Submit.Update.Count, update);
            plan.NeedsEditingData |= UsesEditingData(module);
            return editing;
        }

        void DeleteRow(Plan plan, ModuleDesign module, ModuleData current, string? version, string path)
        {
            //物理削除は版が無くてもよい (指定されたら比べる)
            if (module.UsesLogicalDelete() || !string.IsNullOrEmpty(version)) CheckVersion(plan, module, current, version, path);
            plan.Submit.Delete.Add(new ModuleDeleteInfo
            {
                ModuleName = module.Name, Id = ModuleDataValues.GetId(current),
                OptimisticLockingFieldData = current.Fields.GetValueOrDefault(SystemFieldNames.OptimisticLocking) as OptimisticLockingFieldData,
            });
            plan.NeedsEditingData |= UsesEditingData(module);
        }

        //渡された版が今の版か。違えば保存を試さずに断る。同じなら、保存の間に変わったかを本体が今の版で確かめる
        static void CheckVersion(Plan plan, ModuleDesign module, ModuleData current, string? version, string path)
        {
            if (FieldRules.Lock(module) == null) return;
            var id = ModuleDataValues.GetId(current);
            var currentVersion = RecordValues.Version(module, current)!;
            if (string.IsNullOrEmpty(version) && !plan.AnyVersion)
            {
                plan.Errors.Add(new RecordError(Join(path, "version"), RecordErrorCodes.VersionRequired, Resources.RestApi_VersionRequired));
                return;
            }
            if (!string.IsNullOrEmpty(version) && version != RecordOperation.AnyVersion && version != currentVersion) throw RecordException.Conflict(module.Name, id);
            plan.Checked.Add((module, id, currentVersion));
        }

        #endregion

        #region 項目の値

        //書かれた項目を data に入れる。current = 今の内容 (追加なら null)。今と同じ値は入れない (画面と同じく、変えた項目だけを書く)
        async Task ApplyAsync(Plan plan, ModuleDesign module, ModuleData data, ModuleData? current, ModuleData editing, JsonElement fields, string path, FixedValues? fixedValues = null,
            bool onlyValues = false, bool onlyRecords = false)
        {
            if (fields.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            {
                if (!onlyRecords) plan.Errors.Add(new RecordError(path.Length == 0 ? "fields" : path, RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeObject)));
                return;
            }
            var records = new List<(FieldDesignBase Field, JsonElement Value)>();
            foreach (var property in fields.ValueKind == JsonValueKind.Undefined ? [] : fields.EnumerateObject().ToList())
            {
                var at = Join(path, property.Name);
                var field = module.Fields.FirstOrDefault(e => e.Name == property.Name);
                if (field == null && ModuleDataConverter.FindPath(design, module, property.Name) is { Member: not null } inner)
                {
                    if (!onlyRecords) plan.Errors.Add(new RecordError(at, RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_MemberOnly, property.Name, inner.Name)));
                    continue;
                }
                if (property.Name.Contains('.') ? ModuleDataConverter.FindPath(design, module, property.Name) == null : field == null)
                {
                    if (!onlyRecords) plan.Errors.Add(new RecordError(at, RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, module.Name, property.Name)));
                    continue;
                }
                if (field != null && (FieldRules.EmbeddedModule(design, field) ?? ChildRecords.Of(design, field)?.Module) != null) records.Add((field, property.Value));
                else if (!onlyRecords) await ApplyFieldAsync(plan, module, field, property.Name, data, current, property.Value, at);
            }
            if (!onlyRecords) fixedValues?.ApplyTo(plan, module, data, current, fields, path);
            if (onlyValues) return;

            //子の行は、変更を重ねた親の値で結び付ける
            var parent = current == null ? data : current.JsonClone();
            if (current != null) foreach (var (name, value) in data.Fields) parent.Fields[name] = value;
            foreach (var (field, value) in records)
            {
                var at = Join(path, field.Name);
                var submitted = plan.Submit.Add.Count + plan.Submit.Update.Count + plan.Submit.Delete.Count;
                var errors = plan.Errors.Count;
                if (field is ModuleFieldDesign embedded) await ApplyEmbeddedAsync(plan, embedded, data, current, editing, value, at);
                else await ApplyListAsync(plan, module, ChildRecords.Of(design, field)!, data, current, parent, editing, value, at);
                //子の行の書き込みには一覧の項目が載らず、保存では項目の書き込み権限が当たらないので、ここで本体に判定させる
                //(行の誤りがあるときも。誤りの文言から行の設計が分かるため)
                if ((submitted != plan.Submit.Add.Count + plan.Submit.Update.Count + plan.Submit.Delete.Count || errors != plan.Errors.Count || data.Fields.ContainsKey(field.Name)) && module.Fields.OfType<PermissionFieldDesign>().Any())
                    await io.AuthorizationChecker.CheckFieldUserWriteAsync(module.Name, field.Name);
            }
        }

        async Task ApplyFieldAsync(Plan plan, ModuleDesign module, FieldDesignBase? field, string name, ModuleData data, ModuleData? current, JsonElement json, string path)
        {
            //読んだ値の送り返しは変更なし (書けない項目が混ざっていても、読んだレコードをそのまま送れる)
            if (current != null && IsSameAsRead(module, current, name, json)) return;
            //書く権限の無い項目は、値を見る前に断る (値の検査の文言から、候補や範囲が分かるため)
            var isWritable = field != null && FieldRules.IsWritable(module, field);
            if (field == null || !isWritable || !await CanWriteAsync(module, field))
            {
                if (field is JsonFieldDesign && current != null && IsSameNodes(module, current, field, json)) return;
                plan.IsDenied |= isWritable;
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, path)));
                return;
            }
            switch (field)
            {
                case JsonFieldDesign jsonField:
                    await ApplyJsonAsync(plan, module, jsonField, data, current, json, path);
                    return;
                case FileFieldDesign file:
                    await ApplyFileAsync(plan, module, file, data, current, json, path);
                    return;
                default:
                    ApplyValue(plan, module, field, data, current, json, path);
                    return;
            }
        }

        //今の値と同じか。読む権限の無い項目は false (同じかどうかを、書いた人に区別させない)
        bool IsSameAsRead(ModuleDesign module, ModuleData current, string name, JsonElement json)
        {
            if (name.Contains('.')) return _linked.TryGetValue(current, out var linked) && linked.TryGetValue(name, out var value) && SameJson(json, value);
            var field = module.Fields.First(e => e.Name == name);
            if (!FieldRules.IsReadable(module, field) || !current.Fields.TryGetValue(name, out var data)) return false;
            if (SameJson(json, ToElement(field, data))) return true;
            try
            {
                //値を複数持つ項目は、書かれた値だけを比べる
                if (FieldRules.IsMultiple(field))
                    return json.ValueKind == JsonValueKind.Object && FieldRules.Members(field) is var members && json.EnumerateObject().All(e => members.FirstOrDefault(m => m.Name == e.Name) is { } member
                        && Equals(RecordValues.FromJson(field, member.Type, e.Value), member.Get(data)));
                if (FieldRules.ValueType(field) is not { } type || field is JsonFieldDesign) return false;
                return Equals(RecordValues.FromJson(field, type, json), RecordValues.RawValue(data));
            }
            catch (FormatException) { return false; }
        }

        //JSON の項目に書かれたキーが、どれも今の値と同じか。読む権限の無い項目は false
        static bool IsSameNodes(ModuleDesign module, ModuleData current, FieldDesignBase field, JsonElement json)
            => json.ValueKind == JsonValueKind.Object && FieldRules.IsReadable(module, field) && current.Fields.TryGetValue(field.Name, out var data) && ToElement(field, data) is { ValueKind: JsonValueKind.Object } before
                && json.EnumerateObject().All(e => before.TryGetProperty(e.Name, out var value) && SameJson(e.Value, value));

        static JsonElement ToElement(FieldDesignBase field, FieldDataBase? data) => JsonSerializer.SerializeToElement(RecordValues.ToJson(field, data), RecordValues.JsonOptions);

        //読んだ行 → 書かれたリンク越しの項目の今の値 (読めるものだけ)
        readonly Dictionary<ModuleData, Dictionary<string, JsonElement>> _linked = new(ReferenceEqualityComparer.Instance);

        //書かれたリンク越しの項目のうち、読み出しに出るもの
        List<string> LinkedNames(ModuleDesign module, IEnumerable<JsonElement> fields)
            => fields.Where(e => e.ValueKind == JsonValueKind.Object).SelectMany(e => e.EnumerateObject()).Select(e => e.Name).Where(e => e.Contains('.') && !RecordSelection.IsTooLong(e))
                .Distinct().Where(e => ModuleDataConverter.FindPath(design, module, e) is { ThroughRecords: false, Member: null } path && FieldRules.IsReadable(module, path.Field)).Take(RecordSelection.MaxFields).ToList();

        void ApplyValue(Plan plan, ModuleDesign module, FieldDesignBase field, ModuleData data, ModuleData? current, JsonElement json, string path)
        {
            if (FieldRules.IsMultiple(field))
            {
                if (json.ValueKind == JsonValueKind.Null) ApplyMembers(plan, module, field, data, current, FieldRules.Members(field).Select(e => (e.Name, json, path)).ToList(), path);
                else if (json.ValueKind == JsonValueKind.Object) ApplyMembers(plan, module, field, data, current, json.EnumerateObject().Select(e => (e.Name, e.Value, Join(path, e.Name))).ToList(), path);
                else plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeObject)));
                return;
            }
            FieldDataBase value;
            try
            {
                value = ConvertValue(field, json);
            }
            catch (FormatException e)
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, e.Message));
                return;
            }
            catch (RecordException e)
            {
                plan.Errors.AddRange(e.Errors.Select(x => x with { Path = path }));
                return;
            }
            Set(plan, module, field, data, current, value, path);
        }

        //値を複数持つ項目に、書かれた値だけを入れる。書かれていない値は、更新なら今の値のまま、追加なら項目の最初の値になる (保存は、項目の列の全部を書く)
        void ApplyMembers(Plan plan, ModuleDesign module, FieldDesignBase field, ModuleData data, ModuleData? current, List<(string Name, JsonElement Json, string Path)> values, string path)
        {
            if (values.Count == 0) return;
            var members = FieldRules.Members(field);
            var written = new List<(FieldMember Member, object? Value, string Path)>();
            var errors = plan.Errors.Count;
            foreach (var (name, json, at) in values)
            {
                try
                {
                    if (members.FirstOrDefault(e => e.Name == name) is not { } member) plan.Errors.Add(new RecordError(at, RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, path, name)));
                    else written.Add((member, ConvertContent(field, member.Type, member.CanRefer, json), at));
                }
                catch (FormatException e)
                {
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidType, e.Message));
                }
                catch (RecordException e)
                {
                    plan.Errors.AddRange(e.Errors.Select(x => x with { Path = at }));
                }
            }
            if (errors != plan.Errors.Count) return;

            var before = current?.Fields.GetValueOrDefault(field.Name);
            //JSON の項目のキーから、先に入った値
            var pending = data.Fields.GetValueOrDefault(field.Name);
            if (pending == null && current != null && before == null && (FieldRules.HasUnknownMember(field) || members.Any(e => written.All(w => w.Member != e))))
            {
                //今の値を読めないレコードでは、書かれていない値を残せない (読めない項目は書けない。行を見て決まる権限なので、ここまで来る)
                plan.IsDenied = true;
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, path)));
                return;
            }
            var value = (pending ?? before) is { } known ? FieldRules.Copy(field, known) : current == null ? field.CreateData()! : FieldRules.EmptyData(field);
            var names = new HashSet<string>(pending != null && _writtenMembers.TryGetValue(pending, out var earlier) ? earlier : []);
            foreach (var (member, content, at) in written)
            {
                if (pending != null && names.Contains(member.Name) && !Equals(member.Get(pending), content))
                {
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidValue, Resources.RestApi_JsonNodeMismatch));
                    return;
                }
                member.Set(value, content);
            }
            if (before != null && pending == null && FieldRules.HasSameMembers(field, before, value)) return;
            if (current != null && FieldRules.IsUpdateProtected(module, field))
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_UpdateProtected, field.Name)));
                return;
            }
            if (Validate(module, field, value, before) is { } error
                //追加で書かれていない値は、一覧の条件で入ることがある。必須かは、行の全部が決まってから見る
                && !(current == null && error.Code == RecordErrorCodes.Required && written.All(e => e.Member.Name != "Value")))
            {
                plan.Errors.Add(error with { Path = error.Path.Length == 0 ? path : written.FirstOrDefault(e => e.Member.Name == error.Path).Path ?? Join(path, error.Path) });
                return;
            }
            names.UnionWith(written.Select(e => e.Member.Name));
            _writtenMembers[value] = names;
            data.Fields[field.Name] = value;
        }

        //値を複数持つ項目に入れたデータ → 要求に書かれていた値の名前
        readonly Dictionary<FieldDataBase, HashSet<string>> _writtenMembers = new(ReferenceEqualityComparer.Instance);

        //値を入れる。変わらない値は入れず、変わる値は検査する
        void Set(Plan plan, ModuleDesign module, FieldDesignBase field, ModuleData data, ModuleData? current, FieldDataBase value, string path)
        {
            if (current != null && current.Fields.TryGetValue(field.Name, out var before) && Equals(RecordValues.RawValue(before), RecordValues.RawValue(value))) return;
            //JSON の項目と、そのノードの項目の両方に、違う値が書かれた
            if (data.Fields.TryGetValue(field.Name, out var other) && _jsonNodes.Contains(other) && !Equals(RecordValues.RawValue(other), RecordValues.RawValue(value)))
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidValue, Resources.RestApi_JsonNodeMismatch));
                return;
            }
            if (current != null && FieldRules.IsUpdateProtected(module, field))
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_UpdateProtected, field.Name)));
                return;
            }
            if (Validate(module, field, value, null) is { } error)
            {
                plan.Errors.Add(error with { Path = path });
                return;
            }
            data.Fields[field.Name] = value;
        }

        //JSON の項目から入れたノードの値
        readonly HashSet<FieldDataBase> _jsonNodes = new(ReferenceEqualityComparer.Instance);

        FieldDataBase ConvertValue(FieldDesignBase field, JsonElement json) => RecordValues.Create(field, ConvertContent(field, FieldRules.ValueType(field), FieldRules.CanRefer(field), json));

        object? ConvertContent(FieldDesignBase field, Type? type, bool canRefer, JsonElement json)
        {
            if (canRefer && json.ValueKind == JsonValueKind.Object && json.TryGetProperty("ref", out var name))
            {
                if (name.ValueKind != JsonValueKind.String || !_refs.TryGetValue(name.GetString()!, out var plan) || plan.Status == RecordWriteResult.Deleted)
                    throw RecordException.Invalid(string.Empty, RecordErrorCodes.UnknownRef, string.Format(Resources.RestApi_UnknownRef, name.ToString()));
                return plan.Submit.Id;
            }
            var value = RecordValues.FromJson(field, type, json);
            //仮の Id と Id の付け替えの書き方は、要求に書かせない
            if (value is string text && (text.StartsWith("@temporary:", StringComparison.Ordinal) || text.StartsWith("@replace:", StringComparison.Ordinal)))
                throw RecordException.Invalid(string.Empty, RecordErrorCodes.InvalidValue, Resources.RestApi_InvalidValue);
            return value;
        }

        //必須の項目が空か
        static bool IsMissing(FieldDesignBase field, FieldDataBase? data) => data != null && FieldRules.IsMultiple(field) ? FieldRules.IsMissing(field, data) : IsEmpty(data);

        //その項目か、その中の値の誤りがもう出ているか
        static bool HasError(Plan plan, FieldDesignBase field, string path) => plan.Errors.Any(e => IsErrorOf(e, field, path));

        static bool IsErrorOf(RecordError error, FieldDesignBase field, string path) => error.Path == path || FieldRules.IsMultiple(field) && error.Path.StartsWith(path + ".", StringComparison.Ordinal);

        static bool IsEmpty(FieldDataBase? data) => data switch
        {
            null => true,
            FileFieldData file => file.FileGuid == null && file.Content == null,
            ModuleFieldData embedded => string.IsNullOrEmpty(embedded.Id),
            _ => RecordValues.RawValue(data) is null or "",
        };

        static void AddRequired(Plan plan, string path) => plan.Errors.Add(new RecordError(path, RecordErrorCodes.Required, Resources.RestApi_Required));

        //画面の入力の検査と同じもの
        //before = 値を複数持つ項目の今の値。項目の設定 (候補・文字数など) は中心の値 (Value) に効くので、それを変えないなら見ない。誤りの Path は中の値の名前
        RecordError? Validate(ModuleDesign module, FieldDesignBase field, FieldDataBase data, FieldDataBase? before)
        {
            if (FieldRules.IsMultiple(field))
            {
                var main = FieldRules.Members(field).FirstOrDefault(e => e.Name == "Value");
                if (main == null) return FieldRules.IsRequired(field) && FieldRules.IsMissing(field, data) ? new RecordError(string.Empty, RecordErrorCodes.Required, Resources.RestApi_Required) : null;
                if (before != null && Equals(main.Get(before), main.Get(data))) return null;
                return ValidateContent(module, field, main.Get(data)) is { } error ? error with { Path = main.Name } : null;
            }
            return ValidateContent(module, field, RecordValues.RawValue(data));
        }

        RecordError? ValidateContent(ModuleDesign module, FieldDesignBase field, object? value)
        {
            if (value is null or "") return FieldRules.IsRequired(field) || field is PasswordFieldDesign ? new RecordError(string.Empty, RecordErrorCodes.Required, Resources.RestApi_Required) : null;

            if (value is string text && FieldRules.MaxLength(field) is { } maxLength && text.Length > maxLength) return new RecordError(string.Empty, RecordErrorCodes.TooLong, string.Format(Resources.RestApi_TooLong, maxLength));
            if (field is NumberFieldDesign number && value is decimal n && (n < number.Min || n > number.Max))
                return new RecordError(string.Empty, RecordErrorCodes.OutOfRange, string.Format(Resources.RestApi_OutOfRange, number.Min?.ToString(CultureInfo.InvariantCulture), number.Max?.ToString(CultureInfo.InvariantCulture)));

            if (field is NumberFieldDesign { MaxFractionDigits: { } digits } && value is decimal d && decimal.Round(d, Math.Clamp(digits, 0, 28)) != d)
                return new RecordError(string.Empty, RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_FractionDigits, digits));

            var candidates = FieldRules.Candidates(design, module, field);
            if (candidates.Count > 0 && candidates.All(e => e.Value != (string)value))
                return new RecordError(string.Empty, RecordErrorCodes.NotInCandidates, string.Format(Resources.RestApi_NotInCandidates, value, string.Join(", ", candidates.Select(e => e.Value))));
            return field is IdFieldDesign { Name: SystemFieldNames.Id } && ((string)value).Contains("->", StringComparison.Ordinal) ? new RecordError(string.Empty, RecordErrorCodes.InvalidValue, Resources.RestApi_InvalidValue) : null;
        }

        //JSON の項目: 書かれたキーを、そのノードの項目に入れる。書かれていないキーは変えない
        async Task ApplyJsonAsync(Plan plan, ModuleDesign module, JsonFieldDesign jsonField, ModuleData data, ModuleData? current, JsonElement json, string path)
        {
            var nodes = jsonField.JsonFieldSettings.JsonNodes.ToDictionary(e => e.Key, e => JsonNodes.Find(module, jsonField, e.Key));
            //値を複数持つ項目の値になるキー。項目ごとにまとめて入れる
            var members = new List<(FieldDesignBase Field, string Name, JsonElement Json, string Path)>();
            await ApplyNodesAsync();
            foreach (var group in members.GroupBy(e => e.Field)) ApplyMembers(plan, module, group.Key, data, current, group.Select(e => (e.Name, e.Json, e.Path)).ToList(), path);

            async Task ApplyNodesAsync()
            {
                if (jsonField.UseNodeValueAsJson)
                {
                    var node = nodes.Values.FirstOrDefault();
                    if (node != null) await SetNodeAsync(node, json, path);
                    return;
                }
                var before = current == null ? null : RecordValues.ToJson(jsonField, current.Fields.GetValueOrDefault(jsonField.Name)) as JsonElement?;
                if (json.ValueKind == JsonValueKind.Null)
                {
                    foreach (var node in nodes.Values.Where(e => e != null)) await SetNodeAsync(node!, json, path);
                    return;
                }
                if (json.ValueKind != JsonValueKind.Object)
                {
                    plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeObject)));
                    return;
                }
                foreach (var property in json.EnumerateObject())
                {
                    var at = Join(path, property.Name);
                    //読んだ値の送り返しは変更なし
                    if (before is { ValueKind: JsonValueKind.Object } && before.Value.TryGetProperty(property.Name, out var same) && SameJson(same, property.Value)) continue;
                    if (nodes.GetValueOrDefault(property.Name) is { } node)
                    {
                        await SetNodeAsync(node, property.Value, at);
                        continue;
                    }
                    //項目の無いキーは保存されない
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, path, property.Name)));
                }
            }

            async Task SetNodeAsync(JsonNodeField nodeField, JsonElement value, string at)
            {
                var node = nodeField.Field;
                //書くと壊れる値を持つ項目
                if (FieldRules.IsOpaque(node) || FieldRules.HasHiddenColumn(node) || JsonNodes.HasUnreadableNode(module, node))
                {
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, at)));
                    return;
                }
                if (nodeField.Member != null)
                {
                    members.Add((node, nodeField.Member.Name, value, at));
                    return;
                }
                if (ChildRecords.Of(design, node) is { } list)
                {
                    await ApplyOwnedRowsAsync(plan, list, data, current, value, at);
                    return;
                }
                FieldDataBase nodeData;
                if (current != null && SameJson(value, JsonSerializer.SerializeToElement(RecordValues.ToJson(node, current.Fields.GetValueOrDefault(node.Name)), RecordValues.JsonOptions))) return;
                try
                {
                    nodeData = ConvertValue(node, value);
                }
                catch (FormatException e)
                {
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidType, e.Message));
                    return;
                }
                catch (RecordException e)
                {
                    plan.Errors.AddRange(e.Errors.Select(x => x with { Path = at }));
                    return;
                }
                //同じ要求のノードの項目が先に入っている
                if (data.Fields.TryGetValue(node.Name, out var other))
                {
                    if (!Equals(RecordValues.RawValue(other), RecordValues.RawValue(nodeData))) plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidValue, Resources.RestApi_JsonNodeMismatch));
                    return;
                }
                _jsonNodes.Add(nodeData);
                Set(plan, module, node, data, current, nodeData, at);
            }
        }

        async Task ApplyFileAsync(Plan plan, ModuleDesign module, FileFieldDesign field, ModuleData data, ModuleData? current, JsonElement json, string path)
        {
            var before = current?.Fields.GetValueOrDefault(field.Name) as FileFieldData;
            FileFieldData? file;
            if (json.ValueKind == JsonValueKind.Null)
            {
                if (IsEmpty(before)) return;
                file = new FileFieldData();
            }
            else if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("content", out var content))
            {
                file = await ReadContentAsync(plan, module, field, json, content, path);
                if (file == null) return;
            }
            else if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("fileToken", out var token) && token.ValueKind == JsonValueKind.String)
            {
                if (!string.IsNullOrEmpty(field.DbColumnFileContent))
                {
                    plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, Resources.RestApi_FileUseContent));
                    return;
                }
                file = await files.FindAsync(module.Name, field, token.GetString()!);
                if (file == null || !field.IsAllowedFileName(file.FileName))
                {
                    plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidFileToken, Resources.RestApi_InvalidFileToken));
                    return;
                }
            }
            else
            {
                //読んだ値 ({ fileName, fileSize }) の送り返しは変更なし
                if (!IsEmpty(before) && SameJson(json, JsonSerializer.SerializeToElement(RecordValues.ToJson(field, before), RecordValues.JsonOptions))) return;
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, string.IsNullOrEmpty(field.DbColumnFileContent) ? Resources.RestApi_FileUseToken : Resources.RestApi_FileUseContent));
                return;
            }
            if (current != null && field.IsUpdateProtected) plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_UpdateProtected, field.Name)));
            else data.Fields[field.Name] = file;
        }

        //DB の列に入れる添付: 本文に書かれた中身 ({ fileName, content })。権限・拡張子・大きさの規則はアップロードの口と同じ
        async Task<FileFieldData?> ReadContentAsync(Plan plan, ModuleDesign module, FileFieldDesign field, JsonElement json, JsonElement content, string path)
        {
            if (string.IsNullOrEmpty(field.DbColumnFileContent)) return Error(path, RecordErrorCodes.NotAllowed, Resources.RestApi_FileUseToken);
            var info = await io.FileFieldDataIO.GetFileSaveInfoAsync(module.Name, field.Name);
            var name = json.TryGetProperty("fileName", out var sent) && sent.ValueKind == JsonValueKind.String ? Path.GetFileName(sent.GetString()!.Trim()) : string.Empty;
            if (name.Length == 0) return Error(Join(path, "fileName"), RecordErrorCodes.Required, Resources.RestApi_Required);
            if (!field.IsAllowedFileName(name)) return Error(Join(path, "fileName"), RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_FileExtension, field.AllowedExtensions));
            if (content.ValueKind != JsonValueKind.String || !content.TryGetBytesFromBase64(out var bytes)) return Error(Join(path, "content"), RecordErrorCodes.InvalidType, Resources.RestApi_InvalidBase64);
            if (bytes.Length > info.MaxAllowedSize) return Error(Join(path, "content"), RecordErrorCodes.TooLarge, string.Format(Resources.RestApi_TooLarge, info.MaxAllowedSize));
            return new FileFieldData { FileName = name, FileSize = bytes.Length, FileGuid = Guid.NewGuid(), Content = bytes };

            FileFieldData? Error(string at, string code, string message)
            {
                plan.Errors.Add(new RecordError(at, code, message));
                return null;
            }
        }

        #endregion

        #region 埋め込みと子の一覧

        //埋め込み: 子の行があれば更新、無ければ追加して親から指す
        async Task ApplyEmbeddedAsync(Plan plan, ModuleFieldDesign field, ModuleData data, ModuleData? current, ModuleData editing, JsonElement json, string path)
        {
            var module = _reader.FindModule(field.ModuleName);
            var id = (data.Fields.GetValueOrDefault(field.Name) as ModuleFieldData ?? current?.Fields.GetValueOrDefault(field.Name) as ModuleFieldData)?.Id ?? string.Empty;
            if (json.ValueKind == JsonValueKind.Null)
            {
                if (id.Length > 0) plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, Resources.RestApi_EmbeddedRemove));
                return;
            }
            var row = ParseRow(plan, json, path);
            if (row == null) return;
            if (row.Delete || (row.Id != null && row.Id != id))
            {
                plan.Errors.Add(new RecordError(Join(path, row.Delete ? "delete" : "id"), RecordErrorCodes.NotAllowed, Resources.RestApi_EmbeddedRemove));
                return;
            }

            if (id.Length > 0 && !IdFieldData.IsTemporaryId(id))
            {
                var child = await FindCurrentAsync(module, id, LinkedNames(module, [row.Fields]), row.Fields);
                if (child == null)
                {
                    plan.Errors.Add(new RecordError(path, RecordErrorCodes.RecordNotFound, string.Format(Resources.RestApi_RecordNotFound, module.Name, id)));
                    return;
                }
                var updated = await UpdateRowAsync(plan, module, child, row.Fields, row.Version, path, null);
                if (!module.CanUpdate && plan.Submit.Update.Any(e => e.Name == module.Name && ModuleDataValues.GetId(e) == id)) AddNotAllowed(plan, path);
                editing.Fields[field.Name] = new ModuleFieldData { Id = id, Data = updated };
                return;
            }
            if (id.Length > 0)
            {
                //同じ batch で足した埋め込みへの書き足し
                var added = plan.Submit.Add.First(e => e.Name == module.Name && ModuleDataValues.GetId(e) == id);
                await ApplyAsync(plan, module, added, null, _editing[added], row.Fields, path);
                return;
            }
            if (!module.CanCreate) AddNotAllowed(plan, path);
            if (current != null && field.IsUpdateProtected) plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_UpdateProtected, field.Name)));
            var addedRow = await AddRowAsync(plan, module, row.Fields, path, null);
            data.Fields[field.Name] = new ModuleFieldData { Id = ModuleDataValues.GetId(addedRow) };
            editing.Fields[field.Name] = new ModuleFieldData { Id = ModuleDataValues.GetId(addedRow), Data = _editing[addedRow] };
        }

        static void AddNotAllowed(Plan plan, string path) => plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, string.Format(Resources.RestApi_NotAllowed, path)));

        sealed record Row(string? Id, string? Version, bool Delete, JsonElement Fields);

        //子の行 { id, version, delete, fields }
        static Row? ParseRow(Plan plan, JsonElement json, string path)
        {
            if (json.ValueKind != JsonValueKind.Object)
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, "{ \"id\", \"version\", \"fields\" }")));
                return null;
            }
            string? id = null, version = null;
            var delete = false;
            JsonElement fields = default;
            var errors = plan.Errors.Count;
            foreach (var property in json.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "id" when property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: id = property.Value.GetString() is { Length: > 0 } text ? text : null; break;
                    case "version" when property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: version = property.Value.GetString(); break;
                    case "delete" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False: delete = property.Value.GetBoolean(); break;
                    case "fields" when property.Value.ValueKind == JsonValueKind.Object: fields = property.Value; break;
                    //読んだときに付く印
                    case "incomplete": break;
                    case "id" or "version" or "delete" or "fields":
                        plan.Errors.Add(new RecordError(Join(path, property.Name), RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType,
                            property.Name == "fields" ? Resources.RestApi_TypeObject : property.Name == "delete" ? Resources.RestApi_TypeBoolean : Resources.RestApi_TypeString)));
                        break;
                    default:
                        plan.Errors.Add(new RecordError(Join(path, property.Name), RecordErrorCodes.UnknownProperty, string.Format(Resources.RestApi_UnknownProperty, property.Name)));
                        break;
                }
            }
            return plan.Errors.Count == errors ? new Row(id, version, delete, fields) : null;
        }

        static List<(Row Row, string Path)> ParseRows(Plan plan, JsonElement json, string path)
        {
            var rows = new List<(Row, string)>();
            if (json.ValueKind != JsonValueKind.Array)
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeArray)));
                return rows;
            }
            var index = 0;
            foreach (var element in json.EnumerateArray())
            {
                var at = $"{path}[{index++}]";
                if (ParseRow(plan, element, at) is { } row) rows.Add((row, at));
            }
            return rows;
        }

        async Task ApplyListAsync(Plan plan, ModuleDesign module, ChildRecords list, ModuleData data, ModuleData? current, ModuleData parent, ModuleData editing, JsonElement json, string path)
        {
            if (list.IsDataOwner)
            {
                await ApplyOwnedRowsAsync(plan, list, data, current, json, path);
                return;
            }
            if (list.ReplaceMode == ListReplaceMode.All && !await CheckWholeAsync(plan, current, list, path)) return;

            var rows = ParseRows(plan, json, path);
            var bound = list.Bind(module, parent, design.Modules.Find(_user?.Name ?? string.Empty), _user);
            var fixedValues = new FixedValues(bound);
            var editingRows = (editing.Fields.GetValueOrDefault(list.Field.Name) as ListFieldData)?.Children ?? [];
            var isReplaceAll = list.ReplaceMode == ListReplaceMode.All;
            var linked = LinkedNames(list.Module, rows.Select(e => e.Row.Fields));
            Dictionary<string, ModuleData>? existing = current == null ? [] : isReplaceAll ? await ReadAllRowsAsync(module, current, list, linked)
                : await ReadRowsAsync(module, current, list, rows.Where(e => e.Row.Id != null).Select(e => e.Row.Id!).Distinct().ToList(), linked, rows.Select(e => e.Row.Fields));
            if (existing == null)
            {
                //今の行の全部を読めない・見分けられないと、読まなかった行を知らせずに消すことになる
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, string.Format(Resources.RestApi_ReplaceTooMany, ReplaceLimit(list))));
                return;
            }
            if (existing.ContainsKey(string.Empty))
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, Resources.RestApi_RecreateLosesValue));
                return;
            }

            //完全洗い替えで行う追加 (行の全部が今と同じなら行わない)
            var replacing = new List<Func<Task>>();
            var isReplaced = current == null && isReplaceAll;
            var written = new HashSet<string>();
            foreach (var (row, at) in rows)
            {
                if (row.Id == null)
                {
                    if (row.Delete)
                    {
                        plan.Errors.Add(new RecordError(Join(at, "id"), RecordErrorCodes.Required, Resources.RestApi_Required));
                        continue;
                    }
                    if (!list.CanCreate || !list.Module.CanCreate) AddNotAllowed(plan, at);
                    isReplaced |= isReplaceAll;
                    if (isReplaceAll) replacing.Add(AddAsync);
                    else await AddAsync();
                    async Task AddAsync() => editingRows.Add(_editing[await AddRowAsync(plan, list.Module, row.Fields, at, fixedValues)]);
                    continue;
                }
                //この親の行だけ (ほかの親の行・読めない行は、無いものとして扱う)
                if (!existing.TryGetValue(row.Id, out var before))
                {
                    plan.Errors.Add(new RecordError(Join(at, "id"), RecordErrorCodes.RecordNotFound, string.Format(Resources.RestApi_RecordNotFound, list.Module.Name, row.Id)));
                    continue;
                }
                if (!written.Add(row.Id))
                {
                    plan.Errors.Add(new RecordError(Join(at, "id"), RecordErrorCodes.NotAllowed, Resources.RestApi_SameRecordTwice));
                    continue;
                }
                if (row.Delete)
                {
                    if (!list.CanDelete || !list.Module.CanDelete) AddNotAllowed(plan, at);
                    if (isReplaceAll)
                    {
                        //書かれていない行と同じく消える
                        if (!string.IsNullOrEmpty(row.Version)) CheckVersion(plan, list.Module, before, row.Version, at);
                        isReplaced = true;
                        continue;
                    }
                    DeleteRow(plan, list.Module, before, row.Version, at);
                    editingRows.Add(before);
                    continue;
                }

                var errors = plan.Errors.Count;
                var updates = plan.Submit.Update.Count;
                //完全洗い替えの行は、書かなければ版なしで消えるので、版が無くてもよい
                var updated = await UpdateRowAsync(plan, list.Module, before, row.Fields, isReplaceAll && string.IsNullOrEmpty(row.Version) ? RecordOperation.AnyVersion : row.Version, at, fixedValues);
                if (plan.Errors.Count != errors) continue;
                var isChanged = plan.Submit.Update.Count != updates;
                if (isChanged && (!list.CanUpdate || !list.Module.CanUpdate)) AddNotAllowed(plan, at);
                var update = isChanged ? plan.Submit.Update[^1] : null;
                if (isReplaceAll)
                {
                    isReplaced |= isChanged;
                    if (update != null) plan.Submit.Update.Remove(update);
                    replacing.Add(() => RecreateRowAsync(before, updated, row.Fields, at));
                    continue;
                }
                if (update == null) continue;
                //行の値が変わらず、その下の行だけが変わるなら、行は作り直さない
                if (list.ReplaceMode != ListReplaceMode.UpdateAsDeleteInsert || update.Fields.Keys.All(e => e is SystemFieldNames.Id or SystemFieldNames.OptimisticLocking))
                {
                    editingRows.Add(updated);
                    continue;
                }
                //更新する行を削除 + 追加にする一覧
                plan.Submit.Update.Remove(update);
                DeleteRow(plan, list.Module, before, row.Version, at);
                editingRows.Add(before);
                await RecreateRowAsync(before, updated, row.Fields, at);
            }

            if (isReplaceAll)
            {
                if (existing.Keys.Any(e => !written.Contains(e)))
                {
                    if (!list.CanDelete) AddNotAllowed(plan, path);
                    isReplaced = true;
                }
                if (!isReplaced) return;
                data.Fields[list.Field.Name] = new ListFieldData { IsReplaceAll = true };
                foreach (var add in replacing) await add();
            }
            editing.Fields[list.Field.Name] = new ListFieldData { Children = editingRows };

            //今ある行を、変更を重ねた内容で足し直す (元の行は削除される)
            async Task RecreateRowAsync(ModuleData before, ModuleData updated, JsonElement fields, string at)
            {
                //下の一覧の行は付いてこない: 編集する一覧・元の行と一緒に消える一覧 (DeleteTogether)・参照だけでも、採番で変わる行の Id に結び付いた一覧 (結び付きが切れる)
                var isIdRenewed = FieldRules.IdField(list.Module) is { IsManualInput: false, CompositeIdVariables.Count: 0 };
                foreach (var inner in list.Module.Fields.Select(e => ChildRecords.Of(design, e)).Where(e => e is { IsDataOwner: false }
                    && (e.CanCreate || e.CanUpdate || e.CanDelete || e.Field is ListFieldDesignBase { DeleteTogether: true } || isIdRenewed && e.ParentFields().Contains(SystemFieldNames.Id))))
                {
                    var isWritten = IsWritten(fields, inner!.Field.Name) && fields.GetProperty(inner.Field.Name) is { ValueKind: JsonValueKind.Array } value && value.GetArrayLength() > 0;
                    if (!isWritten && !await HasRowsAsync(list.Module, before, inner)) continue;
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.NotAllowed, Resources.RestApi_RecreateWithChildren));
                    return;
                }

                var added = new ModuleData { Name = list.Module.Name };
                foreach (var (name, value) in updated.Fields)
                {
                    if (FieldRules.IsSystem(name) || name.Contains('.')) continue;
                    added.Fields[name] = value is ModuleFieldData embedded ? new ModuleFieldData { Id = embedded.Id } : value;
                }
                //論理削除のモジュールは、消した行が添付を持ち続ける。新しい行には複製を持たせる (同じ実体を 2 つの行で使うことは本体が断る)
                foreach (var file in list.Module.Fields.OfType<FileFieldDesign>().Where(e => list.Module.UsesLogicalDelete() && !FieldRules.IsDbContent(e)))
                {
                    if (added.Fields.GetValueOrDefault(file.Name) is not FileFieldData { FileGuid: { } guid } || (before.Fields.GetValueOrDefault(file.Name) as FileFieldData)?.FileGuid != guid) continue;
                    var copy = await io.FileFieldDataIO.CopyFileAsync(list.Module.Name, ModuleDataValues.GetId(before), file.Name);
                    added.Fields[file.Name] = new FileFieldData { FileName = copy.FileName, FileSize = copy.FileSize, FileGuid = copy.FileGuid };
                }
                fixedValues.ApplyTo(plan, list.Module, added, null, default, at, onlyEqual: true);
                if (await LosesValueAsync(list.Module, before, added))
                {
                    plan.Errors.Add(new RecordError(at, RecordErrorCodes.NotAllowed, Resources.RestApi_RecreateLosesValue));
                    return;
                }
                var idField = FieldRules.IdField(list.Module);
                if (idField?.CompositeIdVariables.Count > 0) added.Fields[SystemFieldNames.Id] = CompositeId(idField, added);
                else if (idField is { IsManualInput: true })
                {
                    var id = ModuleDataValues.GetId(updated);
                    added.Fields[SystemFieldNames.Id] = new IdFieldData(id[(id.IndexOf("->", StringComparison.Ordinal) is >= 0 and var i ? i + 2 : 0)..]); //Id も変える行は "@replace:前->後" になっている
                }
                else if (idField != null) added.Fields[SystemFieldNames.Id] = IdFieldData.NewId();
                if (FieldRules.Lock(list.Module) != null) added.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData();

                plan.Submit.Add.Add(added);
                plan.NeedsEditingData |= UsesEditingData(list.Module);
                var addedEditing = updated.JsonClone();
                SetEditing(addedEditing, added);
                _editing[added] = addedEditing;
                editingRows.Add(addedEditing);
            }
        }

        //行を足し直すと、保存されている値が失われるか: 書く人に読めない項目・読み出しに出ない項目 (パスワードのハッシュなど)・書けない項目の値は、新しい行に入れられない。
        //システムの項目は、本体の方式どおり入れ直される
        async Task<bool> LosesValueAsync(ModuleDesign module, ModuleData before, ModuleData added)
        {
            var unread = new List<string>();
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.') && !FieldRules.IsSystem(e.Name)))
            {
                if (IsCurrentField(field) && !FieldRules.IsOpaque(field))
                {
                    //読めなくて落とされた項目 (空の項目は FillEmptyAsync が足してある)
                    if (!before.Fields.ContainsKey(field.Name) || FieldRules.HasHiddenColumn(field)) return true;
                }
                //意味検索の索引は、行を足したときに作り直される
                else if (field is not SemanticSearchFieldDesign && DbColumns(field) is { Count: > 0 } columns)
                {
                    if (columns.Any(e => e.IsWriteOnly)) return true;
                    unread.Add(field.Name);
                }
                if (!added.Fields.TryGetValue(field.Name, out var value) || await CanWriteAsync(module, field)) continue;
                if (value is ModuleFieldData or FileFieldData or ListFieldData ? !IsEmpty(value) : FieldRules.IsMultiple(field) ? !FieldRules.HasSameMembers(field, value, FieldRules.EmptyData(field)) : RecordValues.RawValue(value) != null) return true;
                added.Fields.Remove(field.Name);
            }
            if (unread.Count == 0) return false;

            //ここで値を扱えない型の項目: 空と確かめられたときだけ足し直せる
            var row = (await io.GetListAsync(new SearchCondition(module.Name)
            {
                Condition = RecordReader.IdCondition(module, ModuleDataValues.GetId(before)), SelectFields = [SystemFieldNames.Id, .. unread], LimitCount = 1,
            }, 0)).Items.FirstOrDefault();
            return row == null || unread.Any(row.Fields.ContainsKey) || (await _reader.FindDeniedAsync(module, row, unread)).Count > 0;
        }

        static List<DbColumnAttribute> DbColumns(FieldDesignBase field)
            => field.GetType().GetProperties().Where(e => e.GetValue(field) is string { Length: > 0 }).Select(e => e.GetCustomAttribute<DbColumnAttribute>()).Where(e => e != null).Select(e => e!).ToList();

        readonly Dictionary<(string Module, string Field), bool> _canWrite = [];

        //行によらず書けるか (足す行は、本体もこれだけを見る)
        async Task<bool> CanWriteAsync(ModuleDesign module, FieldDesignBase field)
        {
            if (!module.Fields.OfType<PermissionFieldDesign>().Any()) return true;
            if (_canWrite.TryGetValue((module.Name, field.Name), out var canWrite)) return canWrite;
            try
            {
                await io.AuthorizationChecker.CheckFieldUserWriteAsync(module.Name, field.Name);
                canWrite = true;
            }
            catch (LowCodeAccessDeniedException) { }
            return _canWrite[(module.Name, field.Name)] = canWrite;
        }

        //列に JSON で持つ行 (その中の行も) に、書く人が読めなくて落とされた項目か、ここでは扱えない値があるか
        async Task<bool> HasHiddenAsync(ModuleDesign module, List<ModuleData> rows)
        {
            if (rows.Count == 0) return false;
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.') && JsonNodes.Parent(module, e) != null))
                if (FieldRules.HasHiddenColumn(field) || rows.Any(e => e.Fields.GetValueOrDefault(field.Name) is { } value && FieldRules.HasUnknownValue(field, value))) return true;
            if (module.Fields.OfType<PermissionFieldDesign>().Any())
            {
                var stored = module.Fields.Where(e => !e.Name.Contains('.') && (e is JsonFieldDesign || JsonNodes.Parent(module, e) != null)).Select(e => e.Name).ToList();
                foreach (var row in rows)
                    if ((await _reader.FindDeniedAsync(module, row, stored.Where(e => !row.Fields.ContainsKey(e)).ToList())).Count > 0) return true;
            }
            foreach (var inner in module.Fields.Select(e => ChildRecords.Of(design, e)).Where(e => e is { IsDataOwner: true }))
                if (await HasHiddenAsync(inner!.Module, rows.SelectMany(e => (e.Fields.GetValueOrDefault(inner.Field.Name) as ListFieldData)?.Children ?? []).ToList())) return true;
            return false;
        }

        static bool IsWritten(JsonElement fields, string name) => fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty(name, out _);

        //値を複数持つ項目の、中の値が書かれているか (null は全部を空にする)
        static bool IsWritten(JsonElement fields, string name, string member)
            => fields.ValueKind == JsonValueKind.Object && fields.TryGetProperty(name, out var value) && (value.ValueKind != JsonValueKind.Object || value.TryGetProperty(member, out _));

        readonly Dictionary<(string Module, string Id), Func<string, bool>> _wholeLists = [];

        //行を丸ごと入れ替える一覧を、書く側が行の全部を読めないまま書いていないか
        async Task<bool> CheckWholeAsync(Plan plan, ModuleData? current, ChildRecords list, string path)
        {
            if (findWholeLists == null || current == null) return true;
            var key = (current.Name, ModuleDataValues.GetId(current));
            if (!_wholeLists.TryGetValue(key, out var isWhole)) _wholeLists[key] = isWhole = await findWholeLists(design.Modules.Find(key.Item1)!, key.Item2);
            if (isWhole(list.Field.Name)) return true;
            plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, Resources.Mcp_ReplaceTruncated));
            return false;
        }

        //列に JSON で持つ一覧: 書かれた配列で丸ごと置き換える
        async Task ApplyOwnedRowsAsync(Plan plan, ChildRecords list, ModuleData data, ModuleData? current, JsonElement json, string path)
        {
            if (!await CheckWholeAsync(plan, current, list, path)) return;
            var before = current?.Fields.GetValueOrDefault(list.Field.Name) as ListFieldData;
            var fieldsOfRow = list.Module.Fields.Where(e => !e.Name.Contains('.') && FieldRules.IsReadable(list.Module, e, isOwnedRow: true)).ToList();
            //今の行 (読んだ形)。同じ形のまま書かれた行は、検査せずに今の内容をそのまま使う
            var unused = (before?.Children ?? []).Select(e => (Row: e, Json: JsonSerializer.SerializeToElement(fieldsOfRow.ToDictionary(f => f.Name, f => RecordValues.ToJson(f, e.Fields.GetValueOrDefault(f.Name))), RecordValues.JsonOptions))).ToList();
            var rows = new ListFieldData();
            foreach (var (row, at) in json.ValueKind == JsonValueKind.Null ? [] : ParseRows(plan, json, path))
            {
                if (row.Delete) continue;
                var index = unused.FindIndex(e => SameJson(e.Json, row.Fields));
                if (index >= 0)
                {
                    rows.Children.Add(unused[index].Row);
                    unused.RemoveAt(index);
                    continue;
                }
                var child = new ModuleData { Name = list.Module.Name };
                if (row.Id != null) child.Fields[SystemFieldNames.Id] = new IdFieldData(row.Id);
                //行の JSON の項目に書かれた、値を複数持つ項目の値
                var members = new List<(FieldDesignBase Field, string Name, JsonElement Json, string Path)>();
                foreach (var property in row.Fields.ValueKind == JsonValueKind.Undefined ? [] : row.Fields.EnumerateObject().ToList())
                {
                    var field = list.Module.Fields.FirstOrDefault(e => e.Name == property.Name);
                    if (field == null || !FieldRules.IsReadable(list.Module, field, isOwnedRow: true) || field is FileFieldDesign)
                    {
                        plan.Errors.Add(new RecordError(Join(at, property.Name), RecordErrorCodes.UnknownField, string.Format(Resources.RestApi_UnknownField, list.Module.Name, property.Name)));
                        continue;
                    }
                    if (JsonNodes.HasUnreadableNode(list.Module, field))
                    {
                        plan.Errors.Add(new RecordError(Join(at, property.Name), RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, Join(at, property.Name))));
                        continue;
                    }
                    if (!await CanWriteAsync(list.Module, field))
                    {
                        plan.IsDenied = true;
                        plan.Errors.Add(new RecordError(Join(at, property.Name), RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, Join(at, property.Name))));
                        continue;
                    }
                    //行の JSON の項目は行の全部の元の値 (結線の無いキーも残る)。ノードの項目が書かれていれば、本体がその値で上書きする
                    if (field is not JsonFieldDesign) ApplyValue(plan, list.Module, field, child, null, property.Value, Join(at, property.Name));
                    else if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        child.Fields[field.Name] = new JsonFieldData { Value = property.Value.GetRawText() };
                        foreach (var key in property.Value.EnumerateObject())
                        {
                            //項目のあるキーは、その項目が書かれていなければ、項目の値として検査して入れる
                            if (JsonNodes.Find(list.Module, (JsonFieldDesign)field, key.Name) is not { } node) continue;
                            var keyPath = Join(Join(at, property.Name), key.Name);
                            if (JsonNodes.HasUnreadableNode(list.Module, node.Field))
                            {
                                if (key.Value.ValueKind != JsonValueKind.Null) plan.Errors.Add(new RecordError(keyPath, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_ReadOnly, keyPath)));
                            }
                            else if (node.Member != null)
                            {
                                if (!IsWritten(row.Fields, node.Field.Name, node.Member.Name)) members.Add((node.Field, node.Member.Name, key.Value, keyPath));
                            }
                            else if (FieldRules.ValueType(node.Field) != null && !IsWritten(row.Fields, node.Field.Name))
                                ApplyValue(plan, list.Module, node.Field, child, null, key.Value, keyPath);
                        }
                    }
                    else if (property.Value.ValueKind != JsonValueKind.Null)
                        plan.Errors.Add(new RecordError(Join(at, property.Name), RecordErrorCodes.InvalidType, string.Format(Resources.RestApi_InvalidType, Resources.RestApi_TypeObject)));
                }
                foreach (var group in members.GroupBy(e => e.Field)) ApplyMembers(plan, list.Module, group.Key, child, null, group.Select(e => (e.Name, e.Json, e.Path)).ToList(), Join(at, group.Key.Name));
                foreach (var field in list.Module.Fields.Where(e => !e.Name.Contains('.') && FieldRules.IsRequired(e) && FieldRules.IsReadable(list.Module, e, isOwnedRow: true) && IsMissing(e, child.Fields.GetValueOrDefault(e.Name))))
                {
                    if (HasError(plan, field, Join(at, field.Name))) continue;
                    if (await CanWriteAsync(list.Module, field)) AddRequired(plan, Join(at, field.Name));
                    else if (plan.Errors.All(e => e.Path != at)) plan.Errors.Add(new RecordError(at, RecordErrorCodes.NotAllowed, Resources.RestApi_HiddenFieldNeeded));
                }
                rows.Children.Add(child);
            }
            if (before != null && Text(before) == Text(rows)) return;
            //列を丸ごと書き直すので、読めなくて落とされた値は失われる (行の全部を消すのは、消す操作)
            if (current != null && (before == null || rows.Children.Count > 0 && await HasHiddenAsync(list.Module, before.Children)))
            {
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.NotAllowed, Resources.RestApi_RecreateLosesValue));
                return;
            }
            if (current != null && JsonNodes.Parent(design.Modules.Find(current.Name)!, list.Field) is { IsUpdateProtected: true })
                plan.Errors.Add(new RecordError(path, RecordErrorCodes.ReadOnly, string.Format(Resources.RestApi_UpdateProtected, list.Field.Name)));
            data.Fields[list.Field.Name] = rows;

            string Text(ListFieldData value) => JsonSerializer.Serialize(value.Children.Select(e => fieldsOfRow
                .Select(f => RecordValues.ToJson(f, e.Fields.GetValueOrDefault(f.Name)))), RecordValues.JsonOptions);
        }

        /// <summary>一覧の条件が決める行の値 (親への結び付きと固定値)。画面が一覧に足した行と同じ値を入れる。</summary>
        sealed class FixedValues(ModuleMatchCondition bound)
        {
            public void ApplyTo(Plan plan, ModuleDesign module, ModuleData data, ModuleData? current, JsonElement fields, string path, bool onlyEqual = false)
            {
                foreach (var condition in bound.GetFieldValueConditions())
                {
                    if (condition.Comparison is not (MatchComparison.Equal or MatchComparison.GreaterThanOrEqual) || (onlyEqual && condition.Comparison != MatchComparison.Equal)) continue;
                    var name = new VariableName(condition.SearchTargetVariable);
                    var field = module.Fields.FirstOrDefault(e => e.Name == name.FieldName.FullName);
                    if (field == null || field.Name.Contains('.') || !FieldRules.HasColumn(field)) continue;
                    var member = FieldRules.Members(field).FirstOrDefault(e => e.Name == name.MemberName);
                    if (member == null && (FieldRules.IsMultiple(field) || name.MemberName != "Value")) continue;
                    if ((member != null ? member.Type : FieldRules.ValueType(field)) is not { } type) continue;
                    var at = member == null ? Join(path, field.Name) : Join(Join(path, field.Name), member.Name);
                    object? value;
                    try
                    {
                        value = ConvertTo(condition.Value.GetValue(), type);
                    }
                    //これから採番される Id は、文字の値の項目にしか入れられない (数値の項目で親に結び付けた一覧に、親と一緒には足せない)
                    catch (Exception e) when (e is FormatException or OverflowException or InvalidCastException)
                    {
                        plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_InvalidBinding, field.Name)));
                        continue;
                    }
                    var written = member == null ? IsWritten(fields, field.Name) : IsWritten(fields, field.Name, member.Name);
                    if (condition.Comparison == MatchComparison.GreaterThanOrEqual)
                    {
                        if (!written && current == null) Put();
                        continue;
                    }
                    if (written && data.Fields.TryGetValue(field.Name, out var sent) && !Equals(member == null ? RecordValues.RawValue(sent) : member.Get(sent), value))
                    {
                        plan.Errors.Add(new RecordError(at, RecordErrorCodes.InvalidValue, string.Format(Resources.RestApi_FixedValue, field.Name)));
                        continue;
                    }
                    if (current == null) Put();

                    void Put()
                    {
                        if (member == null)
                        {
                            data.Fields[field.Name] = RecordValues.Create(field, value);
                            return;
                        }
                        var whole = data.Fields.GetValueOrDefault(field.Name) is { } known ? FieldRules.Copy(field, known) : field.CreateData()!;
                        member.Set(whole, value);
                        data.Fields[field.Name] = whole;
                    }
                }
            }

            static object? ConvertTo(object? value, Type type)
            {
                if (value == null || value.GetType() == type) return value;
                var culture = CultureInfo.InvariantCulture;
                var text = Convert.ToString(value, culture)!;
                if (type == typeof(string)) return text;
                if (type == typeof(DateOnly)) return value is DateTime date ? DateOnly.FromDateTime(date) : DateOnly.Parse(text, culture);
                if (type == typeof(TimeOnly)) return value is DateTime time ? TimeOnly.FromDateTime(time) : TimeOnly.Parse(text, culture);
                if (type == typeof(DateTime)) return value is DateOnly day ? day.ToDateTime(TimeOnly.MinValue) : DateTime.Parse(text, culture);
                if (type == typeof(DateTimeOffset)) return value is DateTime local ? new DateTimeOffset(local) : DateTimeOffset.Parse(text, culture);
                return Convert.ChangeType(value, type, culture);
            }
        }

        #endregion

        #region 今の内容を読む

        //更新・削除の元にする、レコードの今の内容 (API が値を扱える項目の全部)
        /// <param name="fields">要求に書かれた fields (削除では無い)</param>
        async Task<ModuleData> ReadCurrentAsync(ModuleDesign module, string id, List<string>? linked = null, JsonElement fields = default)
            => await FindCurrentAsync(module, id, linked ?? [], fields) ?? throw RecordException.RecordNotFound(module.Name, id);

        async Task<ModuleData?> FindCurrentAsync(ModuleDesign module, string id, List<string> linked, JsonElement fields)
        {
            var condition = RecordReader.IdCondition(module, id);
            if (condition == null) return null;
            var unreadFiles = UnreadFiles(module, [fields]);
            ModuleData? row;
            try
            {
                row = (await io.GetListAsync(new SearchCondition(module.Name) { Condition = condition, SelectFields = CurrentFields(module, linked, unreadFiles), LimitCount = 1 }, 0)).Items.FirstOrDefault();
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                return null;
            }
            if (row != null) await FillEmptyAsync(module, row, linked, unreadFiles);
            return row;
        }

        /// <param name="unreadFiles">今の値を読まない添付 (<see cref="UnreadFiles"/>)</param>
        List<string> CurrentFields(ModuleDesign module, List<string> linked, HashSet<string> unreadFiles)
            => module.Fields.Where(e => !e.Name.Contains('.') && IsCurrentField(e) && !unreadFiles.Contains(e.Name)).Select(e => e.Name).Concat(_reader.ConditionFields(module)).Concat(linked).Distinct().ToList();

        /// <summary>
        /// 中身を DB の列に入れる添付のうち、今の値を読まないもの。読むと中身までメモリに読むので、要るときだけ読む:
        /// 要求に書かれた (今の値と比べる)・行を作り直す (新しい行に写す)・編集中の内容を保存に渡すモジュール。
        /// </summary>
        /// <param name="written">要求に書かれた fields (行ごと)</param>
        /// <param name="recreates">読んだ行を作り直すことがある</param>
        static HashSet<string> UnreadFiles(ModuleDesign module, IEnumerable<JsonElement> written, bool recreates = false)
        {
            if (recreates || UsesEditingData(module)) return [];
            var sent = written.Where(e => e.ValueKind == JsonValueKind.Object).ToList();
            return module.Fields.OfType<FileFieldDesign>().Where(e => FieldRules.IsDbContent(e) && !sent.Any(x => x.TryGetProperty(e.Name, out _))).Select(e => e.Name).ToHashSet();
        }

        bool IsCurrentField(FieldDesignBase field)
            => field is not PasswordFieldDesign && (field is OptimisticLockingFieldDesign { DbColumn.Length: > 0 }
                || field.Name == SystemFieldNames.Id && field is IdFieldDesign
                || FieldRules.HasColumn(field) && (FieldRules.ValueType(field) != null || FieldRules.IsMultiple(field) || field is FileFieldDesign or ModuleFieldDesign)
                || ChildRecords.Of(design, field) is { IsDataOwner: true });

        //値が空の項目は行に載っていないので、空の値を足す (読む権限が無くて落とされた項目には足さない)
        async Task FillEmptyAsync(ModuleDesign module, ModuleData row, List<string> linked, HashSet<string> unreadFiles)
        {
            if (linked.Count > 0)
            {
                var hidden = await _reader.FindDeniedAsync(module, row, linked.Where(e => !row.Fields.ContainsKey(e)).ToList());
                _linked[row] = linked.Where(e => !hidden.Contains(e)).ToDictionary(e => e, e => ToElement(ModuleDataConverter.FindField(design, module, e)!, row.Fields.GetValueOrDefault(e)));
                //編集中の内容には入れない (比べるためだけに読んだ)
                foreach (var name in linked.Except(_reader.ConditionFields(module)).ToList()) row.Fields.Remove(name);
            }

            //読まなかった添付には足さない (空の添付として扱わせない)
            var missing = module.Fields.Where(e => !e.Name.Contains('.') && IsCurrentField(e) && !unreadFiles.Contains(e.Name) && !row.Fields.ContainsKey(e.Name)).ToList();
            var denied = await _reader.FindDeniedAsync(module, row, missing.Select(e => e.Name).ToList());
            foreach (var field in missing.Where(e => !denied.Contains(e.Name))) row.Fields[field.Name] = FieldRules.EmptyData(field);
        }

        //一覧の行のうち、この親の行を Id で読む
        async Task<Dictionary<string, ModuleData>> ReadRowsAsync(ModuleDesign module, ModuleData parent, ChildRecords list, List<string> ids, List<string> linked, IEnumerable<JsonElement> written)
        {
            var rows = new Dictionary<string, ModuleData>();
            var unreadFiles = UnreadFiles(list.Module, written, recreates: list.ReplaceMode != ListReplaceMode.None);
            var limit = Math.Min(100, list.Module.MaxReadCount ?? 100);
            foreach (var chunk in ids.Chunk(limit))
            {
                var idConditions = chunk.Select(e => RecordReader.IdCondition(list.Module, e)).Where(e => e != null).Select(e => e!).ToList();
                if (idConditions.Count == 0) continue;
                var condition = await _reader.CreateChildConditionAsync(module, parent, list);
                var byId = idConditions.Count == 1 ? idConditions[0] : MultiMatchCondition.Or(idConditions.ToArray());
                condition.Condition = condition.Condition == null ? byId : MultiMatchCondition.And(condition.Condition, byId);
                condition.SelectFields = CurrentFields(list.Module, linked, unreadFiles);
                condition.LimitCount = limit;
                try
                {
                    foreach (var row in (await io.GetListAsync(condition, 0)).Items)
                    {
                        await FillEmptyAsync(list.Module, row, linked, unreadFiles);
                        rows[ModuleDataValues.GetId(row)] = row;
                    }
                }
                //数値の Id の列に数値でない文字を渡した
                catch (Exception e) when (e is FormatException or OverflowException) { }
            }
            return rows;
        }

        int ReplaceLimit(ChildRecords list) => Math.Min(maxChildRecords, list.Module.MaxReadCount ?? int.MaxValue);

        //一覧のこの親の行の全部 (完全洗い替えの前に、今の行と比べる)。読み出しで全部を返せない件数なら null
        async Task<Dictionary<string, ModuleData>?> ReadAllRowsAsync(ModuleDesign module, ModuleData parent, ChildRecords list, List<string> linked)
        {
            var condition = await _reader.CreateChildConditionAsync(module, parent, list);
            //行を作り直すので、添付の中身も読む
            condition.SelectFields = CurrentFields(list.Module, linked, []);
            condition.LimitCount = ReplaceLimit(list);
            var page = await io.GetListAsync(condition, 0);
            if (page.TotalCount > page.Items.Count) return null;
            foreach (var row in page.Items) await FillEmptyAsync(list.Module, row, linked, []);
            //Id の無い行は、キーが空の 1 つにまとまる
            return page.Items.GroupBy(ModuleDataValues.GetId).ToDictionary(e => e.Key, e => e.First());
        }

        async Task<bool> HasRowsAsync(ModuleDesign module, ModuleData parent, ChildRecords list)
        {
            var condition = await _reader.CreateChildConditionAsync(module, parent, list);
            condition.SelectFields = CurrentFields(list.Module, [], UnreadFiles(list.Module, []));
            condition.LimitCount = 1;
            try
            {
                return (await io.GetListAsync(condition, 0)).Items.Count > 0;
            }
            //参照だけの一覧のために、そのモジュールを読めない人の保存を断らない
            catch (LowCodeAccessDeniedException) when (list is { CanCreate: false, CanUpdate: false, CanDelete: false, Field: not ListFieldDesignBase { DeleteTogether: true } })
            {
                return false;
            }
        }

        //保存した後の版。書いた人が読めないレコード・楽観ロックの無いモジュールは null (保存は済んでいるので、読めなくても失敗にしない)
        async Task<string?> FindSavedVersionAsync(ModuleDesign module, string id)
        {
            if (FieldRules.Lock(module) == null) return null;
            try
            {
                return await FindVersionAsync(module, id);
            }
            catch (Exception e)
            {
                if (e is not LowCodeAccessDeniedException) logger?.LogWarning(e, "The version of the saved record could not be read: {Module} {Id}", module.Name, id);
                return null;
            }
        }

        async Task<string?> FindVersionAsync(ModuleDesign module, string id)
        {
            var condition = RecordReader.IdCondition(module, id);
            if (condition == null) return null;
            var page = await io.GetListAsync(new SearchCondition(module.Name) { Condition = condition, SelectFields = [SystemFieldNames.Id, SystemFieldNames.OptimisticLocking], LimitCount = 1 }, 0);
            return page.Items.Count == 0 ? null : RecordValues.Version(module, page.Items[0]);
        }

        #endregion

        //保存の失敗を、返すエラーに。版の食い違いは本体の例外では見分けられないので、読み直して比べる
        async Task<RecordException> CreateFailureAsync(ModuleSubmitResult failed, List<Plan> plans, bool isBatch)
        {
            var exception = failed.Exception ?? new LowCodeException(failed.ExceptionMessage);
            if (exception is LowCodeException and not LowCodeAccessDeniedException)
            {
                for (var i = 0; i < plans.Count; i++)
                {
                    foreach (var (module, id, version) in plans[i].Checked)
                    {
                        string? now;
                        try { now = await FindVersionAsync(module, id); }
                        catch (LowCodeException) { continue; }
                        if (now == version) continue;
                        var conflict = RecordException.Conflict(module.Name, id);
                        return new RecordException(conflict.Status, conflict.Code, conflict.Message) { Operation = isBatch ? i : null, Unreverted = failed.UnrevertedRecords };
                    }
                }
            }
            return FromException(exception, isUniqueViolation, failed.UnrevertedRecords) ?? throw new RecordSubmitException(exception, failed.UnrevertedRecords);
        }

        /// <summary>利用者に伝えられる例外を <see cref="RecordException"/> に。伝えられない (サーバーの失敗) なら null。</summary>
        public static RecordException? FromException(Exception exception, Func<Exception, bool>? isUniqueViolation, IReadOnlyList<ChangedRecord>? unreverted = null) => exception switch
        {
            RecordException e => e,
            LowCodeAccessDeniedException => new(StatusCodes.Status403Forbidden, RecordErrorCodes.AccessDenied, exception.Message) { Unreverted = unreverted ?? [] },
            _ when isUniqueViolation?.Invoke(exception) == true => new(StatusCodes.Status409Conflict, RecordErrorCodes.Duplicate, Resources.RestApi_Duplicate) { Unreverted = unreverted ?? [] },
            LowCodeException => new(StatusCodes.Status400BadRequest, RecordErrorCodes.Rejected, exception.Message) { Unreverted = unreverted ?? [] },
            //数値の列に数値でない文字を渡した等 (値を列の型に直せない)
            FormatException or OverflowException => new(StatusCodes.Status400BadRequest, RecordErrorCodes.Rejected, Resources.RestApi_InvalidValue) { Unreverted = unreverted ?? [] },
            _ => null,
        };

        static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;

        static bool SameJson(JsonElement a, JsonElement b) => JsonElement.DeepEquals(a, b);
    }

    /// <summary>保存がサーバーの側の理由で失敗した (原文は利用者に出さない)。</summary>
    internal sealed class RecordSubmitException(Exception inner, IReadOnlyList<ChangedRecord> unreverted) : Exception(inner.Message, inner)
    {
        public IReadOnlyList<ChangedRecord> Unreverted { get; } = unreverted;
    }
}
