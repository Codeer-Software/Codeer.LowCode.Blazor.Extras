using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.SemanticSearch;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess.RecordQuery;

namespace Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess
{
    /// <summary>条件・並び・集計の指定の誤りの種類。文言は使う側が決める (AI 向けは <see cref="RecordQueryTexts"/>、レコード API は resx)。</summary>
    internal enum RecordQueryError
    {
        UnknownField,
        AllAndAny,
        EmptyCondition,
        UnknownComparison,
        InvalidValue,
        ListRequired,
        SemanticLinked,
        SemanticNoColumns,
        SemanticOnlyLike,
        SemanticNoKeywords,
        NotSortable,
        UnknownDateUnit,
        InvalidFiscalMonth,
        DateUnitNotDate,
        CannotGroup,
        NoMeasures,
        UnknownFunction,
        MeasureFieldRequired,
        MeasureNotApplicable,
        HavingIndex,
        HavingComparison,
        UnknownSortTarget,
        SortIndex,
    }

    /// <summary>指定の誤り。Path は指定の中の場所 (filter[0].any[1] など)、Args は文言に入れる値。</summary>
    internal sealed class RecordQueryException(RecordQueryError error, string path, params object?[] args) : Exception(error.ToString())
    {
        public RecordQueryError Error { get; } = error;
        public string Path { get; } = path;
        public object?[] Args { get; } = args;
    }

    /// <summary>
    /// 条件・並び・集計の指定 (<see cref="RecordQuery"/>) を本体の検索条件・集計条件にする。AI の道具とレコード API が使う。
    /// 誤りは <see cref="RecordQueryException"/>。
    /// </summary>
    /// <param name="strict">中身の無い条件・値の無い比較を誤りにする (レコード API)。false なら中身の無い条件は飛ばす (AI の道具)</param>
    internal sealed class RecordQueryBuilder(DesignData design, ModuleDesign module, bool strict = false)
    {
        public SearchCondition BuildCondition(Filter[]? filters, bool matchAny, string path = "filters")
        {
            var condition = new SearchCondition(module.Name);
            var children = ToConditions(filters, path);
            if (children.Count > 0) condition.Condition = new MultiMatchCondition { IsOrMatch = matchAny, Children = children };
            return condition;
        }

        List<MatchConditionBase> ToConditions(Filter[]? filters, string path)
        {
            var list = new List<MatchConditionBase>();
            for (var i = 0; i < (filters?.Length ?? 0); i++)
            {
                var at = $"{path}[{i}]";
                var condition = filters![i] == null ? null : ToCondition(filters[i], at);
                if (condition != null) list.Add(condition);
                else if (strict) throw new RecordQueryException(RecordQueryError.EmptyCondition, at);
            }
            return list;
        }

        //1 つの条件を本体の条件に。グループ (All / Any) は MultiMatchCondition の入れ子、Not は IsNot (項目の比較の否定は 1 要素のグループで包む)
        MatchConditionBase? ToCondition(Filter filter, string path)
        {
            var hasAll = filter.All is { Length: > 0 };
            var hasAny = filter.Any is { Length: > 0 };
            if (hasAll && hasAny) throw new RecordQueryException(RecordQueryError.AllAndAny, path);
            if (hasAll || hasAny)
            {
                if (strict && !string.IsNullOrWhiteSpace(filter.Field)) throw new RecordQueryException(RecordQueryError.AllAndAny, path);
                var children = ToConditions(hasAll ? filter.All : filter.Any, path + (hasAll ? ".all" : ".any"));
                if (children.Count == 0) return null;
                return new MultiMatchCondition { IsOrMatch = hasAny, IsNot = filter.Not, Children = children };
            }
            if (string.IsNullOrWhiteSpace(filter.Field)) return null;

            var target = FindOrThrow(filter.Field, path);
            var comparison = ModuleDataConverter.ParseComparison(filter.Comparison);
            if (comparison is null || (strict && comparison is MatchComparison.Exists or MatchComparison.NotExists) || (comparison == MatchComparison.ContainsAll && !target.ThroughRecords))
                throw new RecordQueryException(RecordQueryError.UnknownComparison, path, filter.Comparison);
            if (target.Field is SemanticSearchFieldDesign semanticField)
            {
                //意味検索の項目への Like = キーワード検索 (文章の列が語をすべて含む行。文章にした全項目を横断する。埋め込みは使わない)
                if (target.Name.Contains('.')) throw new RecordQueryException(RecordQueryError.SemanticLinked, path, filter.Field);
                if (!semanticField.HasColumns) throw new RecordQueryException(RecordQueryError.SemanticNoColumns, path, filter.Field);
                if (comparison != MatchComparison.Like) throw new RecordQueryException(RecordQueryError.SemanticOnlyLike, path, filter.Field);
                //品番などは数値で来ることがあるので、数値もそのまま語にする
                var keywords = filter.Value.ValueKind switch { JsonValueKind.String => filter.Value.GetString(), JsonValueKind.Number => filter.Value.GetRawText(), _ => null };
                if (SemanticSearchKeywords.Split(keywords).Count == 0) throw new RecordQueryException(RecordQueryError.SemanticNoKeywords, path, filter.Field);
                var keyword = new SemanticMatchCondition { FieldName = semanticField.Name, Keywords = keywords! };
                return filter.Not ? new MultiMatchCondition { IsNot = true, Children = { keyword } } : keyword;
            }

            if (strict)
            {
                if (filter.Value.ValueKind == JsonValueKind.Undefined) throw new RecordQueryException(RecordQueryError.InvalidValue, path, filter.Field);
                var isList = comparison is MatchComparison.In or MatchComparison.NotIn or MatchComparison.ContainsAll;
                if (isList != (filter.Value.ValueKind == JsonValueKind.Array) || (isList && filter.Value.GetArrayLength() == 0))
                    throw new RecordQueryException(isList ? RecordQueryError.ListRequired : RecordQueryError.InvalidValue, path, filter.Field);
                if (target.Field.CreateData() == null) throw new RecordQueryException(RecordQueryError.UnknownField, path, filter.Field, module.Name);
            }
            var leaf = new FieldValueMatchCondition { SearchTargetVariable = ModuleDataConverter.ToVariable(filter.Field), Comparison = comparison.Value };
            try
            {
                leaf.Value = ModuleDataConverter.ToMatchValue(filter.Value, target.Field);
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException)
            {
                throw new RecordQueryException(RecordQueryError.InvalidValue, path, filter.Field);
            }
            return filter.Not ? new MultiMatchCondition { IsNot = true, Children = { leaf } } : leaf;
        }

        /// <summary>並び。一覧・埋め込みを経由する項目では並べられない。</summary>
        public List<SortCondition> BuildSorts(IEnumerable<Sort>? sort, string path = "sort")
        {
            var list = new List<SortCondition>();
            foreach (var s in (sort ?? []).Where(s => s != null && !string.IsNullOrWhiteSpace(s.Field)))
            {
                var target = FindOrThrow(s.Field, path);
                if (target.ThroughRecords || target.Field.CreateData()?.GetType().GetProperty("Value") == null)
                    throw new RecordQueryException(RecordQueryError.NotSortable, path, s.Field);
                list.Add(new SortCondition { Variable = ModuleDataConverter.ToVariable(s.Field), IsDescending = s.Descending });
            }
            return list;
        }

        public FieldPath FindOrThrow(string field, string path)
            => ModuleDataConverter.FindPath(design, module, field) ?? throw new RecordQueryException(RecordQueryError.UnknownField, path, field, module.Name);

        /// <summary>集計値の名前 (結果の JSON のキー): count / countDistinct_Field / sum_Field ...</summary>
        public static string MeasureName(AggregateMeasure measure)
        {
            var function = char.ToLowerInvariant(measure.Function.ToString()[0]) + measure.Function.ToString()[1..];
            return measure.Function == AggregateFunction.Count ? "count" : function + "_" + ModuleDataConverter.ToFieldName(measure.Variable);
        }

        /// <summary>集計の指定を本体の集計定義に。並びの指定が無ければグループ化した項目の昇順 (DB 任せにすると順が不定)。</summary>
        public AggregateCondition BuildAggregateCondition(Filter[]? filters, bool matchAny, GroupBy[]? groupBy, Measure[]? measures, Having[]? having, AggregateOrder[]? sort,
            int? limit, int maxGroups, int fiscalYearStartMonth, string filterPath = "filters")
        {
            var condition = new AggregateCondition(module.Name) { Condition = BuildCondition(filters, matchAny, filterPath).Condition };

            var groups = (groupBy ?? []).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Field)).ToList();
            for (var i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                var at = $"groupBy[{i}]";
                var target = FindOrThrow(g.Field, at);
                AggregateGroup group;
                if (!string.IsNullOrWhiteSpace(g.DateUnit))
                {
                    var bucket = ModuleDataConverter.ParseBucket(g.DateUnit) ?? throw new RecordQueryException(RecordQueryError.UnknownDateUnit, at, g.DateUnit);
                    var fiscal = g.FiscalYearStartMonth ?? fiscalYearStartMonth;
                    if (fiscal is < 1 or > 12) throw new RecordQueryException(RecordQueryError.InvalidFiscalMonth, at, fiscal);
                    group = new DateGroup { Bucket = bucket, FiscalYearStartMonth = fiscal };
                }
                else
                {
                    group = new ValueGroup();
                }
                group.Variable = ModuleDataConverter.ToVariable(g.Field);
                if (target.ThroughRecords || !group.CanApplyTo(target.Field))
                    throw new RecordQueryException(group is DateGroup ? RecordQueryError.DateUnitNotDate : RecordQueryError.CannotGroup, at, g.Field);
                condition.Groups.Add(group);
            }

            var measureList = (measures ?? []).Where(m => m != null).ToList();
            if (measureList.Count == 0) throw new RecordQueryException(RecordQueryError.NoMeasures, "measures");
            for (var i = 0; i < measureList.Count; i++)
            {
                var m = measureList[i];
                var at = $"measures[{i}]";
                var function = ModuleDataConverter.ParseFunction(m.Function) ?? throw new RecordQueryException(RecordQueryError.UnknownFunction, at, m.Function);
                var measure = new AggregateMeasure { Function = function };
                if (function != AggregateFunction.Count)
                {
                    if (string.IsNullOrWhiteSpace(m.Field)) throw new RecordQueryException(RecordQueryError.MeasureFieldRequired, at, m.Function);
                    var target = FindOrThrow(m.Field, at);
                    if (target.ThroughRecords || !measure.CanApplyTo(target.Field)) throw new RecordQueryException(RecordQueryError.MeasureNotApplicable, at, m.Field, m.Function);
                    measure.Variable = ModuleDataConverter.ToVariable(m.Field);
                }
                condition.Measures.Add(measure);
            }

            var havingList = (having ?? []).Where(h => h != null).ToList();
            for (var i = 0; i < havingList.Count; i++)
            {
                var h = havingList[i];
                var at = $"having[{i}]";
                if (h.MeasureIndex < 0 || h.MeasureIndex >= condition.Measures.Count) throw new RecordQueryException(RecordQueryError.HavingIndex, at, h.MeasureIndex, condition.Measures.Count - 1);
                var comparison = ModuleDataConverter.ParseComparison(h.Comparison);
                if (comparison is not (MatchComparison.Equal or MatchComparison.NotEqual or MatchComparison.LessThan or MatchComparison.LessThanOrEqual or MatchComparison.GreaterThan or MatchComparison.GreaterThanOrEqual))
                    throw new RecordQueryException(RecordQueryError.HavingComparison, at, h.Comparison);
                condition.Having.Add(new AggregateHaving { MeasureIndex = h.MeasureIndex, Comparison = comparison.Value, Value = h.Value });
            }

            var sortList = (sort ?? []).Where(s => s != null).ToList();
            for (var i = 0; i < sortList.Count; i++)
            {
                var s = sortList[i];
                var at = $"sort[{i}]";
                var target = (s.Target ?? string.Empty).Trim().ToLowerInvariant() switch
                {
                    "" or "group" or "key" => AggregateSortTarget.Group,
                    "measure" or "value" => AggregateSortTarget.Measure,
                    _ => throw new RecordQueryException(RecordQueryError.UnknownSortTarget, at, s.Target),
                };
                var count = target == AggregateSortTarget.Group ? condition.Groups.Count : condition.Measures.Count;
                if (s.Index < 0 || s.Index >= count) throw new RecordQueryException(RecordQueryError.SortIndex, at, s.Index, target == AggregateSortTarget.Group ? "groupBy" : "measures", count - 1);
                condition.SortConditions.Add(new AggregateSort { Target = target, Index = s.Index, IsDescending = s.Descending });
            }
            if (condition.SortConditions.Count == 0)
                for (var i = 0; i < condition.Groups.Count; i++) condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = i });

            condition.LimitCount = Math.Clamp(limit ?? maxGroups, 1, maxGroups);
            return condition;
        }
    }

    /// <summary>指定の誤りを AI に返す文言。</summary>
    internal static class RecordQueryTexts
    {
        public static string ForAI(RecordQueryException e)
        {
            var a = e.Args;
            return e.Error switch
            {
                RecordQueryError.UnknownField => $"項目 '{a[0]}' はモジュール '{a[1]}' にありません。describe_module で項目名を確かめてください。",
                RecordQueryError.AllAndAny => "1 つの条件に all と any を同時には指定できません。どちらかを入れ子にしてください。",
                RecordQueryError.EmptyCondition => "条件に項目名がありません。",
                RecordQueryError.UnknownComparison => $"比較 '{a[0]}' は使えません (Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual / Like / In / NotIn)。",
                RecordQueryError.InvalidValue => $"項目 '{a[0]}' の値がその項目の型に合いません (日付は yyyy-MM-dd、日時は yyyy-MM-ddTHH:mm:ss、数値は数)。",
                RecordQueryError.ListRequired => $"項目 '{a[0]}' の In / NotIn の値は配列で指定してください。",
                RecordQueryError.SemanticLinked => $"項目 '{a[0]}' はリンク先の意味検索の項目なので条件に使えません (自分のモジュールの項目だけ)。",
                RecordQueryError.SemanticNoColumns => $"項目 '{a[0]}' は列が設定されていないので条件に使えません。",
                RecordQueryError.SemanticOnlyLike => $"項目 '{a[0]}' (意味検索) に使える比較は Like だけです (値はスペース区切りのキーワード。すべて含む行に絞ります)。",
                RecordQueryError.SemanticNoKeywords => $"項目 '{a[0]}' の Like にはキーワード (文字列) を指定してください。",
                RecordQueryError.NotSortable => $"項目 '{a[0]}' では並べられません。",
                RecordQueryError.UnknownDateUnit => $"日付の単位 '{a[0]}' は使えません (year / quarter / month / week / day / hour)。",
                RecordQueryError.InvalidFiscalMonth => $"年度の開始月 '{a[0]}' は 1〜12 で指定してください。",
                RecordQueryError.DateUnitNotDate => $"項目 '{a[0]}' は日付・日時ではないので dateUnit は使えません。",
                RecordQueryError.CannotGroup => $"項目 '{a[0]}' ではグループ化できません。",
                RecordQueryError.NoMeasures => "measures を 1 つ以上指定してください (例: count、sum Amount)。",
                RecordQueryError.UnknownFunction => $"集計関数 '{a[0]}' は使えません (count / countDistinct / sum / avg / min / max)。",
                RecordQueryError.MeasureFieldRequired => $"{a[0]} には field が要ります。",
                RecordQueryError.MeasureNotApplicable => $"項目 '{a[0]}' に {a[1]} は使えません (sum / avg は数値項目、min / max は数値・日付・日時・時刻・文字)。",
                RecordQueryError.HavingIndex => $"having の measureIndex '{a[0]}' は measures の範囲外です (0〜{a[1]})。",
                RecordQueryError.HavingComparison => $"having の比較 '{a[0]}' は使えません (Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual)。",
                RecordQueryError.UnknownSortTarget => $"sort の target '{a[0]}' は使えません (group / measure)。",
                _ => $"sort の index '{a[0]}' は {a[1]} の範囲外です (0〜{a[2]})。",
            };
        }
    }
}
