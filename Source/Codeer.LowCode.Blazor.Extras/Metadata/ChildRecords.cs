using Codeer.LowCode.Blazor.DataLogic;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>子の一覧 (一覧フィールド・タグなど、子レコードを持つ項目) の読み書きに要る設定。</summary>
    internal sealed record ChildRecords(FieldDesignBase Field, ModuleDesign Module, SearchCondition Condition, bool CanCreate, bool CanUpdate, bool CanDelete, bool IsDataOwner, ListReplaceMode ReplaceMode)
    {
        /// <summary>子の一覧でなければ (行のモジュールが無いもの・行がレコードにならない、画面だけの一覧を含めて) null。</summary>
        public static ChildRecords? Of(DesignData design, FieldDesignBase field)
        {
            if (field.Name.Contains('.') || field is not IChildRecordsFieldDesign records) return null;
            //列に JSON で持つ一覧は、子のモジュールを読む条件を持たない (行のモジュール名だけを使う)
            var condition = field is ListFieldDesignBase { DbColumn.Length: > 0 } owner ? owner.SearchCondition : records.GetChildRecordsCondition(design.Modules);
            var module = design.Modules.Find(condition?.ModuleName ?? string.Empty);
            if (condition == null || module == null) return null;
            if (field is not ListFieldDesignBase { DbColumn.Length: > 0 } && !FieldRules.HasRecords(module)) return null;
            var list = field as IListFieldDesign;
            return new ChildRecords(field, module, condition,
                list?.CanCreate ?? true, list?.CanUpdate ?? true, list?.CanDelete ?? true,
                field is ListFieldDesignBase { DbColumn.Length: > 0 }, (field as ListFieldDesignBase)?.ReplaceMode ?? ListReplaceMode.None);
        }

        /// <summary>条件に親のレコードと現在のユーザーの値を入れる (画面が一覧を読むときと同じ)。</summary>
        public ModuleMatchCondition Bind(ModuleDesign parentDesign, ModuleData parent, ModuleDesign? userDesign, ModuleData? user)
        {
            var bound = new SearchCondition(Module.Name) { Condition = Condition.Condition }.JsonClone();
            if (bound.Condition != null) bound.Condition = Convert(bound.Condition);
            return bound;

            MatchConditionBase Convert(MatchConditionBase source)
            {
                if (source is MultiMatchCondition multi)
                {
                    for (var i = 0; i < multi.Children.Count; i++) multi.Children[i] = Convert(multi.Children[i]);
                    return multi;
                }
                if (source is not FieldVariableMatchCondition variable) return source;
                const string userPrefix = SystemFieldNames.CurrentUser + ".";
                var isUser = variable.Variable.StartsWith(userPrefix, StringComparison.Ordinal);
                var value = isUser ? Value(userDesign, user, variable.Variable[userPrefix.Length..]) : Value(parentDesign, parent, variable.Variable);
                return new FieldValueMatchCondition { SearchTargetVariable = variable.SearchTargetVariable, Comparison = variable.Comparison, Value = MultiTypeValue.Create(value) };
            }

            static object? Value(ModuleDesign? design, ModuleData? data, string variable)
            {
                if (data != null && data.TryGetVariableValue(variable, out var value)) return value;
                var name = new VariableName(variable);
                var empty = design?.Fields.FirstOrDefault(e => e.Name == name.FieldName.FullName)?.CreateData();
                return empty?.GetType().GetProperty(name.MemberName)?.GetValue(empty);
            }
        }

        /// <summary>行を足すときに、書かなければ条件の値が入る行の項目 (親への結び付きと固定値)。値を複数持つ項目の一部だけが決まるなら「項目名.名前」。</summary>
        public IEnumerable<string> PresetFields()
        {
            var condition = new SearchCondition(Module.Name) { Condition = Condition.Condition };
            var names = condition.GetFieldValueConditions().Select(e => (e.SearchTargetVariable, e.Comparison)).Concat(condition.GetFieldVariableConditions().Select(e => (e.SearchTargetVariable, e.Comparison)))
                .Where(e => e.Comparison is MatchComparison.Equal or MatchComparison.GreaterThanOrEqual).Select(e => new VariableName(e.SearchTargetVariable))
                .Select(e => (Name: e.FieldName.FullName, Member: e.MemberName))
                .Distinct().ToLookup(e => e.Name, e => e.Member);
            foreach (var name in names.Where(e => !e.Key.Contains('.')))
            {
                if (Module.Fields.FirstOrDefault(e => e.Name == name.Key) is not { } field || !FieldRules.HasColumn(field)) continue;
                var members = FieldRules.Members(field);
                if (FieldRules.IsMultiple(field) ? members.All(e => name.Contains(e.Name)) : name.Contains("Value") && FieldRules.ValueType(field) != null) yield return field.Name;
                else foreach (var member in members.Where(e => name.Contains(e.Name))) yield return field.Name + "." + member.Name;
            }
        }

        /// <summary>条件の右辺に使う親の項目 (親の行と一緒に読んでおく)。</summary>
        public IEnumerable<string> ParentFields()
            => new SearchCondition(Module.Name) { Condition = Condition.Condition }.GetFieldVariableConditions().Select(e => new VariableName(e.Variable).FieldName.FullName)
                .Where(e => !e.StartsWith(SystemFieldNames.CurrentUser + ".", StringComparison.Ordinal));
    }
}
