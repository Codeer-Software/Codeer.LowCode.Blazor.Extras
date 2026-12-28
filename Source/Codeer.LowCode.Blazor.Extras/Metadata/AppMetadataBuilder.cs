using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.Utils;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// 設計から、現在のユーザーが使えるものの説明 (<see cref="ModuleMetadata"/>) を作る。サーバー (レコード API・MCP) とブラウザが同じものを使う。
    /// DB の名前・スクリプトは出さない (画面へ送られる設計から作っても、サーバーが持つ設計から作っても同じになる)。
    /// 使えないモジュールは、相手 (リンク先・一覧・埋め込み) としても出さない。行によらず読めない項目は出さない。
    /// 使えるものだけを説明するためで、秘密を守る仕組みではない (設計そのものは、画面を動かすために利用者のブラウザへ送られている)。守るのは、レコードを読み書きするときの権限の判定。
    /// </summary>
    /// <param name="pageFrames">呼び名と URL の元 (現在のユーザーに解決したもの)</param>
    /// <param name="includesScreens">画面を使う相手への説明か。true なら、レコードを持たない画面だけのモジュールと、画面での一覧の読み方も載せる。false なら、レコードを読み書きする口で扱えるものだけになる</param>
    internal sealed class AppMetadataBuilder(DesignData design, IPageFrameDesigns pageFrames, IMetadataAccess access, bool includesScreens)
    {
        sealed record Access(bool CanRead, bool CanCreate, bool CanUpdate, bool CanDelete)
        {
            public bool IsVisible => CanRead || CanCreate;
        }

        readonly Dictionary<string, Access> _access = [];

        /// <summary>使えるモジュールの一覧 (項目は除く)。</summary>
        public async Task<List<ModuleMetadata>> ListAsync()
        {
            var list = new List<ModuleMetadata>();
            foreach (var name in design.Modules.GetModuleNames())
                if (await DescribeAsync(name, withFields: false) is { } module) list.Add(module);
            return list;
        }

        /// <summary>モジュールの説明。無い・使えないなら null。</summary>
        public async Task<ModuleMetadata?> DescribeAsync(string name, bool withFields = true)
        {
            //$ で始まるのは、本体が一覧ページを出すために画面の中で作るモジュール
            var module = name.StartsWith('$') ? null : design.Modules.Find(name);
            if (module == null) return null;
            var can = await GetAccessAsync(module);
            if (!can.IsVisible) return null;
            var id = FieldRules.IdField(module);
            return new ModuleMetadata
            {
                Name = module.Name,
                Title = ModulePages.Title(pageFrames, module),
                Url = ModulePages.Urls(pageFrames, module) is { } url ? new PageUrlMetadata(url.List, url.Detail) : null,
                HasRecords = includesScreens ? FieldRules.HasRecords(module) : null,
                CanRead = can.CanRead,
                CanCreate = can.CanCreate,
                CanUpdate = can.CanUpdate,
                CanDelete = can.CanDelete,
                Conditional = (can.CanUpdate || can.CanDelete) && module.DataWriteCondition?.Condition != null,
                IdInput = id == null ? IdInputs.None : id.CompositeIdVariables.Count > 0 ? IdInputs.Composite : id.IsManualInput ? IdInputs.Manual : IdInputs.Auto,
                IdFields = await NamesAsync(module, (id?.CompositeIdVariables ?? []).Select(e => new VariableName(e).FieldName.FullName)),
                Versioned = FieldRules.Lock(module) != null,
                MaxReadCount = module.MaxReadCount,
                Fields = withFields ? await DescribeFieldsAsync(module, can) : null,
            };
        }

        /// <summary>現在のユーザーが使えるモジュールか。</summary>
        public async Task<bool> IsVisibleAsync(ModuleDesign module) => (await GetAccessAsync(module)).IsVisible;

        async Task<Access> GetAccessAsync(ModuleDesign module)
        {
            if (_access.TryGetValue(module.Name, out var value)) return value;
            var canRead = (includesScreens || FieldRules.HasRecords(module)) && await access.CanReadAsync(module);
            var canWrite = FieldRules.HasWritableTable(module) && await access.CanWriteAsync(module);
            //今あるレコードの更新・削除には、読む権限も要る (本体の規則)
            return _access[module.Name] = new Access(canRead, canWrite && FieldRules.CanCreate(module), canRead && canWrite && FieldRules.CanUpdate(module), canRead && canWrite && FieldRules.CanDelete(module));
        }

        /// <summary>現在のユーザーに説明する項目か (モジュールは使えるもの)。読めるもの。追加だけできるモジュールでは、書けるもの。</summary>
        public async Task<bool> CanShowAsync(ModuleDesign module, string name)
        {
            if (!module.Fields.OfType<PermissionFieldDesign>().Any() || (module.Fields.FirstOrDefault(e => e.Name == name) ?? module.Fields.FirstOrDefault(e => FieldRules.IsMultiple(e) && name.StartsWith(e.Name + ".", StringComparison.Ordinal))) is not { } field) return true;
            return (await GetAccessAsync(module)).CanRead ? await access.CanReadAsync(module, field) : await access.CanWriteAsync(module, field);
        }

        /// <summary>画面に置いた項目 (リンク越しの項目は、リンクを辿った先の項目) と、それを持つモジュール。無い・現在のユーザーに説明しない項目なら null。</summary>
        public async Task<(ModuleDesign Module, FieldDesignBase Field)?> FindPlacedAsync(ModuleDesign module, string name)
        {
            //リンク越しの項目も、置いたモジュールの権限の設定は名前の全体で効く
            if (!await CanShowAsync(module, name)) return null;
            var path = name.Split('.');
            for (var i = 0; ; i++)
            {
                if (module.Fields.FirstOrDefault(e => e.Name == path[i]) is not { } field || !await CanShowAsync(module, field.Name)) return null;
                if (i == path.Length - 1) return (module, field);
                var target = field switch
                {
                    LinkFieldDesign link => link.SearchCondition.ModuleName,
                    SelectFieldDesign select => select.SearchCondition.ModuleName,
                    ModuleFieldDesign embedded => embedded.ModuleName,
                    _ => ChildRecords.Of(design, field)?.Module.Name,
                };
                if (await FindVisibleAsync(target) is not { } next || !(await GetAccessAsync(next)).CanRead) return null;
                module = next;
            }
        }

        //説明する項目の名前だけ。1 つも無ければ null
        async Task<List<string>?> NamesAsync(ModuleDesign module, IEnumerable<string> names)
        {
            var list = new List<string>();
            foreach (var name in names)
                if (await CanShowAsync(module, name)) list.Add(name);
            return list.Count == 0 ? null : list;
        }

        async Task<ModuleDesign?> FindVisibleAsync(string? name) => design.Modules.Find(name ?? string.Empty) is { } module && await IsVisibleAsync(module) ? module : null;

        async Task<List<FieldMetadata>> DescribeFieldsAsync(ModuleDesign module, Access can)
        {
            var fields = new List<FieldMetadata>();
            var answers = new Dictionary<string, (bool? Read, bool? Write)>();
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.') && IsDescribable(module, e)))
            {
                var rules = RulesKey(module, field);
                var answer = answers.GetValueOrDefault(rules);
                if (can.CanRead && !(answer.Read ??= rules.Length == 0 || await access.CanReadAsync(module, field)))
                {
                    answers[rules] = answer;
                    continue;
                }
                var canWrite = (can.CanCreate || can.CanUpdate) && (answer.Write ??= rules.Length == 0 || await access.CanWriteAsync(module, field));
                answers[rules] = answer;
                //追加だけできるモジュールでは、書けない項目は使い道が無い
                if (await DescribeFieldAsync(module, field, can, canWrite) is { } described && (can.CanRead || !described.ReadOnly)) fields.Add(described);
            }
            return fields;
        }

        //説明に出ることのある項目か (PermissionField やボタンのように、値も行も持たないものは違う)
        static bool IsDescribable(ModuleDesign module, FieldDesignBase field)
            => field is IdFieldDesign or ModuleFieldDesign or IChildRecordsFieldDesign or SemanticSearchFieldDesign || FieldRules.IsReadable(module, field) || FieldRules.IsWritable(module, field);

        //項目に当たる PermissionField の組。組が同じ項目は権限の判定の結果も同じなので、組ごとに 1 度だけ聞く (1 回が重い)。権限の設定が無いモジュールは空
        static string RulesKey(ModuleDesign module, FieldDesignBase field)
        {
            var rules = module.Fields.OfType<PermissionFieldDesign>().ToList();
            if (rules.Count == 0) return string.Empty;
            if (FieldRules.IsSystem(field.Name)) return field.Name;
            //列を 1 つの値として持たない項目が JSON のノードかは、JsonNodes と本体で読み方が違うことがあるので、まとめずに聞く
            if ((field is FileFieldDesign or ModuleFieldDesign or SemanticSearchFieldDesign or IChildRecordsFieldDesign || FieldRules.IsMultiple(field)) && module.Fields.Any(e => e is JsonFieldDesign)) return field.Name;
            var parent = JsonNodes.Parent(module, field)?.Name;
            return string.Join(",", rules.Select(e => $"{e.TargetFields.Contains(field.Name)}{(parent == null ? null : e.TargetFields.Contains(parent))}"));
        }

        //レコードの fields に出ず、書けもしない項目は null
        async Task<FieldMetadata?> DescribeFieldAsync(ModuleDesign module, FieldDesignBase field, Access can, bool canWrite)
        {
            var (readCondition, writeCondition) = FindRowConditions(module, field);
            if (field is ModuleFieldDesign)
            {
                if (FieldRules.EmbeddedModule(design, field) is not { } target) return null;
                var child = await GetAccessAsync(target);
                if (!child.CanRead) return null;
                return new FieldMetadata
                {
                    Name = field.Name, Label = Label(module, field), Type = FieldTypes.Module, Module = target.Name,
                    ReadOnly = !canWrite || !child.CanCreate && !child.CanUpdate,
                    Conditional = readCondition || canWrite && writeCondition,
                };
            }
            if (ChildRecords.Of(design, field) is { } records)
            {
                var list = await DescribeListAsync(records, canWrite);
                return list == null ? null : new FieldMetadata
                {
                    Name = field.Name, Label = Label(module, field), Type = FieldTypes.List, List = list,
                    ReadOnly = !list.CanCreate && !list.CanUpdate && !list.CanDelete,
                    CreateOnly = records.IsDataOwner && FieldRules.IsUpdateProtected(module, field),
                    Search = can.CanRead && !readCondition && !records.IsDataOwner,
                    Conditional = readCondition || canWrite && writeCondition,
                };
            }
            if (field is SemanticSearchFieldDesign { HasColumns: true })
                return !can.CanRead ? null : new FieldMetadata { Name = field.Name, Label = Label(module, field), Type = FieldTypes.TextSearch, ReadOnly = true, Readable = false, Search = !readCondition, Conditional = readCondition };
            return await DescribeValueAsync(module, field, can, canWrite, readCondition, writeCondition);
        }

        async Task<FieldMetadata?> DescribeValueAsync(ModuleDesign module, FieldDesignBase field, Access can, bool canWrite, bool readCondition, bool writeCondition, bool isOwnedRow = false)
        {
            var isId = field is IdFieldDesign { Name: SystemFieldNames.Id };
            var isReadable = FieldRules.IsReadable(module, field, isOwnedRow);
            canWrite &= isOwnedRow ? field is not FileFieldDesign && !FieldRules.HasHiddenColumn(field) && !JsonNodes.HasUnreadableNode(module, field) : FieldRules.IsWritable(module, field);
            if (!isReadable && !canWrite && !isId) return null;

            List<JsonKeyMetadata>? keys = null;
            if (field is JsonFieldDesign json)
            {
                keys = json.JsonFieldSettings.JsonNodes.Select(e => (e.Key, Field: JsonNodes.Find(module, json, e.Key))).Where(e => e.Field != null && !JsonNodes.HasUnreadableNode(module, e.Field.Field)).Select(e => new JsonKeyMetadata(e.Key, e.Field!.Name)).ToList();
                if (json.UseNodeValueAsJson) keys = null;
            }
            var createOnly = canWrite && !isOwnedRow && FieldRules.IsUpdateProtected(module, field);
            var canChange = canWrite && (isOwnedRow || !createOnly || can.CanCreate);
            var isMultiple = FieldRules.IsMultiple(field);
            var isRequired = canChange && FieldRules.IsRequired(field);
            var search = !isOwnedRow && can.CanRead && !readCondition && FieldRules.HasColumn(field) && (FieldRules.ValueType(field) != null || isMultiple || FieldRules.ConditionMembers(field).Count > 0) && field is not (JsonFieldDesign or PasswordFieldDesign) && !FieldRules.IsOpaque(field);
            var conditional = !isId && (readCondition || canWrite && writeCondition);
            if (isMultiple)
            {
                var members = new List<FieldMetadata>();
                foreach (var member in FieldRules.Members(field))
                    members.Add(member.Name == nameof(TextFieldData.Value) ? await DescribeContentAsync(module, field, member.Name, isRequired, member: member)
                        : new FieldMetadata { Name = member.Name, Type = TypeName(member.Type), Decimals = FieldRules.IsInteger(member.Type) ? 0 : null, Utc = FieldRules.IsUtc(field, member.Type) });
                return new FieldMetadata
                {
                    Name = field.Name, Label = Label(module, field), Type = FieldTypes.Object, Members = members, Required = isRequired, ReadOnly = !canChange, CreateOnly = createOnly && canChange,
                    Readable = isReadable ? null : false, Conditional = conditional, Search = search,
                };
            }
            return await DescribeContentAsync(module, field, field.Name, isRequired, new FieldMetadata
            {
                Label = Label(module, field), ReadOnly = !canChange, CreateOnly = createOnly && canChange, Readable = isReadable || isId ? null : false, Conditional = conditional, Search = search, Keys = keys,
            });
        }

        //値 1 つの型と制約 (値を複数持つ項目では、項目の設定が効く中心の値)
        async Task<FieldMetadata> DescribeContentAsync(ModuleDesign module, FieldDesignBase field, string name, bool isRequired, FieldMetadata? access = null, FieldMember? member = null)
        {
            var type = member != null ? member.Type : FieldRules.ValueType(field);
            var candidates = FieldRules.Candidates(design, module, field).Where(e => e.Value.Length > 0).DistinctBy(e => e.Value).Select(e => new CandidateMetadata(e.Value, string.IsNullOrEmpty(e.Text) ? e.Value : e.Text)).ToList();
            var number = field as NumberFieldDesign;
            return new FieldMetadata
            {
                Name = name,
                Label = access?.Label,
                Type = TypeName(field, type),
                Required = isRequired,
                ReadOnly = access?.ReadOnly == true,
                CreateOnly = access?.CreateOnly == true,
                Readable = access?.Readable,
                Conditional = access?.Conditional == true,
                Search = access?.Search == true,
                MaxLength = FieldRules.MaxLength(field),
                Multiline = field is TextFieldDesign { IsMultiline: true } or RichTextFieldDesign or MarkdownFieldDesign,
                Min = number?.Min,
                Max = number?.Max,
                Decimals = number != null ? number.MaxFractionDigits : FieldRules.IsInteger(type) ? 0 : null,
                Utc = FieldRules.IsUtc(field, type),
                Candidates = candidates.Count == 0 ? null : candidates,
                Link = candidates.Count > 0 ? null : await DescribeLinkAsync(field),
                File = field is FileFieldDesign file ? new FileMetadata(FieldRules.MaxFileSize(file), FileExtensionFilter.Parse(file.AllowedExtensions) is { Count: > 0 } extensions ? extensions.ToList() : null, FieldRules.IsDbContent(file)) : null,
                Keys = access?.Keys,
            };
        }

        async Task<LinkMetadata?> DescribeLinkAsync(FieldDesignBase field)
        {
            var (module, value, display) = field switch
            {
                LinkFieldDesign link => (link.SearchCondition.ModuleName, link.ValueVariable, link.DisplayTextVariable),
                SelectFieldDesign select => (select.SearchCondition.ModuleName, select.ValueVariable, select.DisplayTextVariable),
                _ => (null, null, null),
            };
            if (await FindVisibleAsync(module) is not { } target || !(await GetAccessAsync(target)).CanRead) return null;
            var displayField = string.IsNullOrEmpty(display) ? null : target.Fields.FirstOrDefault(e => e.Name == new VariableName(display).FieldName.FullName);
            if (displayField != null && !await CanShowAsync(target, displayField.Name)) displayField = null;
            var valueField = string.IsNullOrEmpty(value) ? SystemFieldNames.Id : new VariableName(value).FieldName.FullName;
            return new LinkMetadata(target.Name, await CanShowAsync(target, valueField) ? NameIn(target, valueField, value) : null, displayField == null ? null : NameIn(target, displayField.Name, display));

            //相手が値を複数持つ項目なら、中の値まで
            static string NameIn(ModuleDesign target, string name, string? variable)
                => target.Fields.FirstOrDefault(e => e.Name == name) is { } field && FieldRules.IsMultiple(field) && !string.IsNullOrEmpty(variable) ? variable : name;
        }

        async Task<ListMetadata?> DescribeListAsync(ChildRecords records, bool canWrite)
        {
            var target = await FindVisibleAsync(records.Module.Name);
            if (records.IsDataOwner)
            {
                //行は親の列にあるので、行のモジュールの権限は当たらない
                var fields = new List<FieldMetadata>();
                foreach (var field in records.Module.Fields.Where(e => !e.Name.Contains('.') && FieldRules.IsReadable(records.Module, e, isOwnedRow: true)))
                    fields.Add((await DescribeValueAsync(records.Module, field, new Access(true, true, true, true), canWrite, false, false, isOwnedRow: true))!);
                return new ListMetadata { Module = target?.Name, CanCreate = canWrite, CanUpdate = canWrite, CanDelete = canWrite, WholeReplace = true, Fields = fields };
            }

            if (target == null) return null;
            var can = await GetAccessAsync(target);
            if (!can.CanRead) return null;
            return new ListMetadata
            {
                Module = target.Name,
                CanCreate = canWrite && records.CanCreate && can.CanCreate,
                CanUpdate = canWrite && records.CanUpdate && can.CanUpdate,
                CanDelete = canWrite && records.CanDelete && can.CanDelete,
                Paged = includesScreens && records.Condition.LimitCount != null && records.Field is not ListFieldDesignBase { IsInMemoryPaging: true },
                WholeReplace = records.ReplaceMode == ListReplaceMode.All,
                PresetFields = await NamesAsync(target, records.PresetFields()),
            };
        }

        //読み・書きの PermissionField の条件が、行の項目を見るか (見なければ、現在のユーザーだけで決まっている)
        static (bool Read, bool Write) FindRowConditions(ModuleDesign module, FieldDesignBase field)
        {
            var name = JsonNodes.Parent(module, field)?.Name ?? field.Name;
            if (name is SystemFieldNames.Id or SystemFieldNames.OptimisticLocking) return default;
            var rules = module.Fields.OfType<PermissionFieldDesign>().Where(e => e.TargetFields.Contains(name) != e.IsExcludeMode).ToList();
            return (rules.Any(e => SeesRow(e.ReadCondition)), rules.Any(e => SeesRow(e.WriteCondition)));

            static bool SeesRow(ModuleMatchCondition condition)
                => condition.GetFieldValueConditions().Select(e => e.SearchTargetVariable).Concat(condition.GetFieldVariableConditions().Select(e => e.SearchTargetVariable))
                    .Any(e => !e.StartsWith(SystemFieldNames.CurrentUser + ".", StringComparison.Ordinal));
        }

        /// <summary>画面での名前。項目の表示名 → 項目に付けたラベル → チェックボックスの文字。無ければ null。</summary>
        public static string? Label(ModuleDesign module, FieldDesignBase field)
        {
            var text = (field as IDisplayName)?.DisplayName;
            if (string.IsNullOrWhiteSpace(text)) text = module.Fields.OfType<LabelFieldDesign>().FirstOrDefault(e => e.RelativeField == field.Name && !e.IsHtml)?.Text;
            if (string.IsNullOrWhiteSpace(text) && field is BooleanFieldDesign boolean && boolean.Text != _boolean.Text) text = boolean.Text;
            text = text?.Trim();
            return string.IsNullOrEmpty(text) || text == field.Name ? null : text;
        }

        static readonly BooleanFieldDesign _boolean = new();

        /// <summary>1 つの値を持つ項目の型の名前。</summary>
        public static string TypeName(FieldDesignBase field) => TypeName(field, FieldRules.ValueType(field));

        static string TypeName(FieldDesignBase field, Type? type) => field switch
        {
            IdFieldDesign => FieldTypes.Id,
            SelectFieldDesign => FieldTypes.Select,
            RadioGroupFieldDesign => FieldTypes.Radio,
            LinkFieldDesign => FieldTypes.Link,
            RichTextFieldDesign => FieldTypes.Html,
            MarkdownFieldDesign => FieldTypes.Markdown,
            ColorPickerFieldDesign => FieldTypes.Color,
            JsonFieldDesign => FieldTypes.Json,
            PasswordFieldDesign => FieldTypes.Password,
            FileFieldDesign => FieldTypes.File,
            _ when FieldRules.IsOpaque(field) => FieldTypes.Other,
            //アプリが作った値の項目も、値の型で書き方が決まる
            _ => TypeName(type),
        };

        static string TypeName(Type? type) => type switch
        {
            _ when FieldRules.IsNumber(type) => FieldTypes.Number,
            _ when type == typeof(bool) => FieldTypes.Boolean,
            _ when type == typeof(DateOnly) => FieldTypes.Date,
            _ when type == typeof(TimeOnly) => FieldTypes.Time,
            _ when type == typeof(DateTime) => FieldTypes.DateTime,
            _ when type == typeof(DateTimeOffset) => FieldTypes.DateTimeOffset,
            _ => FieldTypes.Text,
        };
    }
}
