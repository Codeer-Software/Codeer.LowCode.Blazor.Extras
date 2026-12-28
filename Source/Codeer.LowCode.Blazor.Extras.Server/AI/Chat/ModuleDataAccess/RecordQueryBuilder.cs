using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.SemanticSearch;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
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
        MemberRequired,
        FieldRequired,
        AndWithOr,
        EmptyCondition,
        UnknownComparison,
        NotComparable,
        InvalidValue,
        ListRequired,
        ValueNotUsed,
        OtherFieldComparison,
        OtherFieldType,
        OtherFieldPlace,
        SemanticLinked,
        SemanticNoColumns,
        SemanticOnlyLike,
        SemanticNoKeywords,
        SemanticSort,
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
        WithinNoGroups,
        InvalidLimit,
        TooManyConditions,
        TooManyValues,
    }

    /// <summary>指定の誤り。Path は指定の中の場所 (filter[0].or[1] など)、Args は文言に入れる値。</summary>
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
    /// <param name="strict">値の無い比較・使われない指定を誤りにし、文章での意味検索 (Similar) を受ける (レコード API)。false なら大目に見る (AI の道具。意味検索は search_records)</param>
    /// <param name="maxConditions">このビルダーで作る条件の全部に書ける、項目の比較の数の上限</param>
    /// <param name="maxValues">このビルダーで作る条件の全部に書ける、値の数の上限 (配列の値 = In / NotIn / ContainsAll と、意味検索の項目のキーワードの語)。値は 1 つずつ SQL のパラメータになり、DB ごとに数の上限がある (SQL Server は 2100)。
    /// ContainsAll があると、名前の先頭の項目 (Tags.Name なら Tags) がそれと同じ条件について、条件の数と値の数の合計を、ContainsAll の値 1 つにつき 1 回ずつ余分に数える (値ごとの条件に展開され、同じ一覧のほかの条件がその数だけ複製される)</param>
    internal sealed class RecordQueryBuilder(DesignData design, ModuleDesign module, bool strict = false, int maxConditions = 100, int maxValues = 1000)
    {
        //ここまでに作った項目の比較の数と、値の数
        int _conditions;
        int _values;
        //ドットで辿る項目 (一覧の行の項目など) の比較を、先頭の項目ごとに数えたもの。ContainsAll は値ごとの「その値の行がある」の条件になり、同じ一覧のほかの条件がその数だけ複製される
        readonly Dictionary<string, (int Conditions, int Values, int ContainsAllValues)> _paths = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>意味検索の項目に、文章で探す比較の名前 (本体の比較には無い。条件は項目の型が作る)。</summary>
        const string Similar = "similar";

        //文章で探している意味検索の項目 (近い順に並べられるのは、これだけ)
        readonly HashSet<string> _similarFields = [];

        /// <summary>項目どうしの比較があるか (列の型が違うと DB が断ることがある)。</summary>
        public bool ComparesFields { get; private set; }

        public SearchCondition BuildCondition(Filter[]? filters, string path = "filter")
        {
            var condition = new SearchCondition(module.Name);
            var children = ToConditions(filters, path);
            //書く順で結果が変わらないように、全部を数えてから見る
            if (_values + _paths.Values.Sum(e => (long)e.ContainsAllValues * (e.Conditions + e.Values)) > maxValues) throw new RecordQueryException(RecordQueryError.TooManyValues, path, maxValues);
            if (children.Count > 0) condition.Condition = new MultiMatchCondition { Children = children };
            return condition;
        }

        //1 つの比較の値の数を数える
        void CountValues(string field, int values, bool isContainsAll, string path)
        {
            if ((_values += values) > maxValues) throw new RecordQueryException(RecordQueryError.TooManyValues, path, maxValues);
            var dot = field.IndexOf('.');
            if (dot < 0) return;
            var key = field[..dot].Trim();
            var (conditions, counted, containsAll) = _paths.GetValueOrDefault(key);
            _paths[key] = (conditions + 1, counted + values, containsAll + (isContainsAll ? values : 0));
        }

        List<MatchConditionBase> ToConditions(Filter[]? filters, string path)
        {
            var list = new List<MatchConditionBase>();
            for (var i = 0; i < (filters?.Length ?? 0); i++)
            {
                var at = $"{path}[{i}]";
                //黙って飛ばすと、絞ったつもりで全部の行が返る
                list.Add(filters![i] == null ? throw new RecordQueryException(RecordQueryError.EmptyCondition, at) : ToCondition(filters[i], at));
            }
            return list;
        }

        //1 つの条件を本体の条件に。グループ (And / Or) は MultiMatchCondition の入れ子、Not は IsNot (項目の比較の否定は 1 要素のグループで包む)
        MatchConditionBase ToCondition(Filter filter, string path)
        {
            var hasAnd = filter.And is { Length: > 0 };
            var hasOr = filter.Or is { Length: > 0 };
            if (hasAnd && hasOr) throw new RecordQueryException(RecordQueryError.AndWithOr, path);
            if (hasAnd || hasOr)
            {
                if (strict && (!string.IsNullOrWhiteSpace(filter.Field) || filter.Value.ValueKind != JsonValueKind.Undefined || filter.OtherField != null)) throw new RecordQueryException(RecordQueryError.AndWithOr, path);
                return new MultiMatchCondition { IsOrMatch = hasOr, IsNot = filter.Not, Children = ToConditions(hasAnd ? filter.And : filter.Or, path + (hasAnd ? ".and" : ".or")) };
            }
            if (string.IsNullOrWhiteSpace(filter.Field)) throw new RecordQueryException(RecordQueryError.EmptyCondition, path);
            if (++_conditions > maxConditions) throw new RecordQueryException(RecordQueryError.TooManyConditions, path, maxConditions);
            var condition = ToComparison(filter, path);
            return filter.Not ? new MultiMatchCondition { IsNot = true, Children = { condition } } : condition;
        }

        MatchConditionBase ToComparison(Filter filter, string path)
        {
            var target = FindValueOrThrow(filter.Field!, path);
            var comparison = ModuleDataConverter.ParseComparison(filter.Comparison);
            var isSimilar = strict && target.Field is SemanticSearchFieldDesign && string.Equals(filter.Comparison?.Trim(), Similar, StringComparison.OrdinalIgnoreCase);
            if (comparison is null && !isSimilar) throw new RecordQueryException(RecordQueryError.UnknownComparison, path, filter.Comparison);
            //一覧そのものに使えるのは 行がある・無い だけ、ほかの項目には使えない
            var isExists = comparison is MatchComparison.Exists or MatchComparison.NotExists;
            if (isExists != target.IsRecords || comparison == MatchComparison.ContainsAll && !target.ThroughRecords || !target.IsRecords && target.ValueType == null && target.Field is not SemanticSearchFieldDesign)
                throw new RecordQueryException(RecordQueryError.NotComparable, path, filter.Field, filter.Comparison ?? "equal");

            var hasOther = !string.IsNullOrWhiteSpace(filter.OtherField);
            var hasValue = filter.Value.ValueKind != JsonValueKind.Undefined && (strict || filter.Value.ValueKind != JsonValueKind.Null);
            if (isExists)
            {
                if (hasOther || strict && hasValue) throw new RecordQueryException(RecordQueryError.ValueNotUsed, path, filter.Field);
                if (!IsSearchableList(target.Name)) throw new RecordQueryException(RecordQueryError.NotComparable, path, filter.Field, filter.Comparison);
                CountValues(filter.Field!, 0, false, path);
                return new FieldValueMatchCondition { SearchTargetVariable = target.Name, Comparison = comparison!.Value };
            }
            if (hasOther)
            {
                if (hasValue) throw new RecordQueryException(RecordQueryError.ValueNotUsed, path, filter.Field);
                CountValues(filter.Field!, 0, false, path);
                return ToFieldComparison(target, comparison, filter.OtherField!, path);
            }
            if (target.Field is SemanticSearchFieldDesign semanticField)
            {
                //意味検索の項目への Like = キーワード検索 (文章の列が語をすべて含む行。文章にした全項目を横断する。埋め込みは使わない)
                if (target.Name.Contains('.')) throw new RecordQueryException(RecordQueryError.SemanticLinked, path, filter.Field);
                if (!semanticField.HasColumns) throw new RecordQueryException(RecordQueryError.SemanticNoColumns, path, filter.Field);
                if (!isSimilar && comparison != MatchComparison.Like) throw new RecordQueryException(RecordQueryError.SemanticOnlyLike, path, filter.Field);
                //品番などは数値で来ることがあるので、数値もそのまま語にする
                var keywords = filter.Value.ValueKind switch { JsonValueKind.String => filter.Value.GetString(), JsonValueKind.Number => filter.Value.GetRawText(), _ => null };
                if (SemanticSearchKeywords.Split(keywords).Count == 0) throw new RecordQueryException(RecordQueryError.SemanticNoKeywords, path, filter.Field);
                //キーワードは語ごとに 1 つの値になる (文章で探すときは、語に分けない)
                CountValues(filter.Field!, isSimilar ? 0 : SemanticSearchKeywords.Split(keywords).Count, false, path);
                if (!isSimilar) return new SemanticMatchCondition { FieldName = semanticField.Name, Keywords = keywords! };
                //画面の検索欄と同じ条件。文章のベクトルは、サーバーの前処理 (SemanticSearchService の Interceptor) が作る
                _similarFields.Add(semanticField.Name);
                return new SemanticMatchCondition { FieldName = semanticField.Name, Text = keywords!.Trim(), MaxDistance = semanticField.SearchMaxDistance };
            }

            if (strict)
            {
                if (filter.Value.ValueKind == JsonValueKind.Undefined) throw new RecordQueryException(RecordQueryError.InvalidValue, path, filter.Field);
                var isList = comparison is MatchComparison.In or MatchComparison.NotIn or MatchComparison.ContainsAll;
                if (isList != (filter.Value.ValueKind == JsonValueKind.Array) || (isList && filter.Value.GetArrayLength() == 0))
                    throw new RecordQueryException(isList ? RecordQueryError.ListRequired : RecordQueryError.InvalidValue, path, filter.Field);
            }
            //値の無い In / NotIn / ContainsAll は、本体が読めない (ContainsAll は条件が消えて全部の行が返る)
            if (comparison is MatchComparison.In or MatchComparison.NotIn or MatchComparison.ContainsAll
                && (filter.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || filter.Value.ValueKind == JsonValueKind.Array && filter.Value.GetArrayLength() == 0))
                throw new RecordQueryException(RecordQueryError.ListRequired, path, filter.Field);
            //配列でない In / NotIn / ContainsAll は、値が 1 つの並び
            var isSingleInList = filter.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Undefined or JsonValueKind.Null) && comparison is MatchComparison.In or MatchComparison.NotIn or MatchComparison.ContainsAll;
            CountValues(filter.Field!, filter.Value.ValueKind == JsonValueKind.Array ? filter.Value.GetArrayLength() : isSingleInList ? 1 : 0, comparison == MatchComparison.ContainsAll, path);
            //配列の中の配列・オブジェクトは、値にならない
            if (filter.Value.ValueKind == JsonValueKind.Array && filter.Value.EnumerateArray().Any(e => e.ValueKind is JsonValueKind.Array or JsonValueKind.Object)) throw new RecordQueryException(RecordQueryError.InvalidValue, path, filter.Field);
            //in の並びの null は、空の行に当たらない。黙って除くと、当たると思われる
            if (filter.Value.ValueKind == JsonValueKind.Array && filter.Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Null)) throw new RecordQueryException(RecordQueryError.ListRequired, path, filter.Field);
            var leaf = new FieldValueMatchCondition { SearchTargetVariable = target.Variable, Comparison = comparison!.Value };
            try
            {
                leaf.Value = ModuleDataConverter.ToMatchValue(filter.Value, target.Field, target.Member);
                //並びにしないと、本体は文字の値を 1 文字ずつの並びとして読む
                if (isSingleInList && leaf.Value.GetValue() is { } single) leaf.Value = MultiTypeValue.Create(new List<object> { single });
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException)
            {
                throw new RecordQueryException(RecordQueryError.InvalidValue, path, filter.Field);
            }
            return leaf;
        }

        /// <summary>
        /// 項目どうしの比較。相手の項目も、このモジュールから見たパスで書く。
        /// 比べられるのは、同じレコードの項目どうし (リンクの先の項目・同じ一覧の行の項目どうしも) と、子の一覧の行の項目とその一覧を持つレコードの項目。
        /// </summary>
        MatchConditionBase ToFieldComparison(FieldPath target, MatchComparison? comparison, string otherField, string path)
        {
            var other = FindValueOrThrow(otherField, path);
            if (comparison is not (MatchComparison.Equal or MatchComparison.NotEqual or MatchComparison.LessThan or MatchComparison.LessThanOrEqual or MatchComparison.GreaterThan or MatchComparison.GreaterThanOrEqual))
                throw new RecordQueryException(RecordQueryError.OtherFieldComparison, path, comparison);
            var (type, otherType) = (target.ValueType, other.ValueType);
            var isComparable = type != null && otherType != null && (type == otherType || FieldRules.IsNumber(type) && FieldRules.IsNumber(otherType))
                //UTC で持つ日時と、そうでない日時は、列の値のままでは比べられない
                && FieldRules.IsUtc(target.Field, type) == FieldRules.IsUtc(other.Field, otherType);
            var (lists, isJsonNode) = Walk(target.Name);
            var (otherLists, isOtherJsonNode) = Walk(other.Name);
            if (!isComparable || isJsonNode || isOtherJsonNode) throw new RecordQueryException(RecordQueryError.OtherFieldType, path, target.FullName, other.FullName);
            ComparesFields = true;
            //どちらも一覧を辿らないか、最後に辿る一覧まで同じ = 同じレコード
            if (lists.Count == otherLists.Count && ListPath(target.Name, lists) == ListPath(other.Name, otherLists))
                return new SameRecordMatchCondition { SearchTargetVariable = target.Variable, Comparison = comparison.Value, OtherVariable = other.Variable };
            //最後に辿る一覧を持つレコードまでのパス ("Items.Details.Amount" なら "Items.")。相手はその先で一覧を辿らない
            var owner = lists.Count == 0 ? string.Empty : target.Name[..lists[^1]];
            if (lists.Count == 0 || !other.Name.StartsWith(owner, StringComparison.Ordinal) || otherLists.Count != lists.Count - 1)
                throw new RecordQueryException(RecordQueryError.OtherFieldPlace, path, target.FullName, other.FullName);
            return new FieldVariableMatchCondition { SearchTargetVariable = target.Variable, Comparison = comparison.Value, Variable = other.Variable[owner.Length..] };

            //最後に辿る一覧までのパス ("Items.Details.Amount" なら "Items.Details")。一覧を辿らなければ空
            static string ListPath(string name, List<int> lists)
                => lists.Count == 0 ? string.Empty : name.IndexOf('.', lists[^1]) is var end && end < 0 ? name : name[..end];
        }

        //項目のパスを辿る。Lists = 一覧の項目が始まる位置、IsJsonNode = 最後の項目が JSON の項目の中の値か
        (List<int> Lists, bool IsJsonNode) Walk(string name)
        {
            var lists = new List<int>();
            var current = module;
            var isJsonNode = false;
            var start = 0;
            foreach (var segment in name.Split('.'))
            {
                if (current?.Fields.FirstOrDefault(e => e.Name == segment) is not { } field) break;
                if (field is IChildRecordsFieldDesign) lists.Add(start);
                isJsonNode = JsonNodes.Parent(current, field) != null;
                current = design.Modules.Find(ModuleDataConverter.TargetModuleName(design, field));
                start += segment.Length + 1;
            }
            return (lists, isJsonNode);
        }

        //行がある・無いを聞ける一覧か。聞けるのは、このモジュールの一覧か、リンクの先の一覧 (本体の規則)。行を列に JSON で持つ一覧は DB で探せない
        bool IsSearchableList(string name)
        {
            var names = name.Split('.');
            var owner = names.Length == 1 ? module : names.Length == 2 && module.Fields.FirstOrDefault(e => e.Name == names[0]) is LinkFieldDesign or SelectFieldDesign ? design.Modules.Find(ModuleDataConverter.TargetModuleName(design, module.Fields.First(e => e.Name == names[0]))) : null;
            return owner?.Fields.FirstOrDefault(e => e.Name == names[^1]) is { } list && ModuleDataConverter.TargetModuleName(design, list).Length > 0;
        }

        /// <summary>並び。一覧・埋め込みを経由する項目では並べられない。</summary>
        public List<SortCondition> BuildSorts(IEnumerable<Sort>? sort, string path = "sort")
        {
            var list = new List<SortCondition>();
            if (strict && sort?.Any(s => string.IsNullOrWhiteSpace(s?.Field)) == true) throw new RecordQueryException(RecordQueryError.FieldRequired, path);
            foreach (var s in (sort ?? []).Where(s => s != null && !string.IsNullOrWhiteSpace(s.Field)))
            {
                var target = FindValueOrThrow(s.Field, path);
                if (target.Field is SemanticSearchFieldDesign && strict)
                {
                    //近い順。探す文章が無ければ、近さも無い
                    if (!_similarFields.Contains(target.Name)) throw new RecordQueryException(RecordQueryError.SemanticSort, path, s.Field);
                }
                else if (target.ThroughRecords || target.Member == null && target.Field.CreateData()?.GetType().GetProperty("Value") == null)
                    throw new RecordQueryException(RecordQueryError.NotSortable, path, s.Field);
                //同じ項目の 2 回目からは除く (順は先に書いた方で決まっている。同じ列を 2 回並べると断る DB がある)
                if (list.All(e => e.Variable != target.Variable)) list.Add(new SortCondition { Variable = target.Variable, IsDescending = s.Descending });
            }
            return list;
        }

        public FieldPath FindOrThrow(string field, string path)
            => ModuleDataConverter.FindPath(design, module, field) ?? throw new RecordQueryException(RecordQueryError.UnknownField, path, field, module.Name);

        /// <summary>1 つの値を指す項目 (条件・並び・集計)。値を複数持つ項目は、中の値まで書く。</summary>
        FieldPath FindValueOrThrow(string field, string path)
        {
            var found = FindOrThrow(field, path);
            if (found.NeedsMember) throw new RecordQueryException(RecordQueryError.MemberRequired, path, field, module.Name);
            //書き込み専用の列を持つ項目は、値の項目ではない (意味検索の項目は、キーワード検索に使う)
            if (FieldRules.HasHiddenColumn(found.Field) && found.Field is not SemanticSearchFieldDesign) throw new RecordQueryException(RecordQueryError.UnknownField, path, field, module.Name);
            return found;
        }

        /// <summary>集計値の名前 (結果の JSON のキー): count / countDistinct_Field / sum_Field / max_Field.Member ...</summary>
        public string MeasureName(AggregateMeasure measure)
        {
            var function = char.ToLowerInvariant(measure.Function.ToString()[0]) + measure.Function.ToString()[1..];
            return measure.Function == AggregateFunction.Count ? "count" : function + "_" + ModuleDataConverter.ToName(design, module, measure.Variable);
        }

        /// <summary>集計の指定を本体の集計定義に。並びの指定が無ければグループ化した項目の昇順 (DB 任せにすると順が不定)。</summary>
        public AggregateCondition BuildAggregateCondition(Filter[]? filters, GroupBy[]? groupBy, Measure[]? measures, Having[]? having, AggregateOrder[]? sort,
            int? limit, int? maxGroups, int fiscalYearStartMonth, string path = "")
        {
            var condition = new AggregateCondition(module.Name) { Condition = BuildCondition(filters, path + "filter").Condition };

            ThrowIfAny(groupBy, g => string.IsNullOrWhiteSpace(g?.Field), "groupBy");
            ThrowIfAny(measures, m => m == null, "measures");
            ThrowIfAny(having, h => h == null, "having");
            ThrowIfAny(sort, s => s == null, "sort");
            var groups = (groupBy ?? []).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Field)).ToList();
            for (var i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                var at = $"{path}groupBy[{i}]";
                var target = FindValueOrThrow(g.Field, at);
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
                group.Variable = target.Variable;
                if (target.ThroughRecords || !target.CanAggregate || !group.CanApplyTo(target.Field))
                    throw new RecordQueryException(group is DateGroup ? RecordQueryError.DateUnitNotDate : RecordQueryError.CannotGroup, at, g.Field);
                condition.Groups.Add(group);
            }

            var measureList = (measures ?? []).Where(m => m != null).ToList();
            if (measureList.Count == 0) throw new RecordQueryException(RecordQueryError.NoMeasures, path + "measures");
            for (var i = 0; i < measureList.Count; i++)
            {
                var m = measureList[i];
                var at = $"{path}measures[{i}]";
                var function = ModuleDataConverter.ParseFunction(m.Function) ?? throw new RecordQueryException(RecordQueryError.UnknownFunction, at, m.Function);
                var measure = new AggregateMeasure { Function = function };
                if (function != AggregateFunction.Count)
                {
                    if (string.IsNullOrWhiteSpace(m.Field)) throw new RecordQueryException(RecordQueryError.MeasureFieldRequired, at, m.Function);
                    var target = FindValueOrThrow(m.Field, at);
                    if (target.ThroughRecords || function != AggregateFunction.CountDistinct && !target.CanAggregate || !measure.CanApplyTo(target.Field)) throw new RecordQueryException(RecordQueryError.MeasureNotApplicable, at, m.Field, m.Function);
                    measure.Variable = target.Variable;
                }
                condition.Measures.Add(measure);
            }

            var havingList = (having ?? []).Where(h => h != null).ToList();
            for (var i = 0; i < havingList.Count; i++)
            {
                var h = havingList[i];
                var at = $"{path}having[{i}]";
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
                var at = $"{path}sort[{i}]";
                var target = (s.Target ?? string.Empty).Trim().ToLowerInvariant() switch
                {
                    "" or "group" or "key" => AggregateSortTarget.Group,
                    "measure" or "value" => AggregateSortTarget.Measure,
                    _ => throw new RecordQueryException(RecordQueryError.UnknownSortTarget, at, s.Target),
                };
                var count = target == AggregateSortTarget.Group ? condition.Groups.Count : condition.Measures.Count;
                if (s.Index < 0 || s.Index >= count) throw new RecordQueryException(RecordQueryError.SortIndex, at, s.Index, target == AggregateSortTarget.Group ? "groupBy" : "measures", count - 1);
                //同じものの 2 回目からは除く (順は先に書いた方で決まっている。同じ列を 2 回並べると断る DB がある)
                if (condition.SortConditions.Any(e => e.Target == target && e.Index == s.Index)) continue;
                condition.SortConditions.Add(new AggregateSort { Target = target, Index = s.Index, IsDescending = s.Descending });
            }
            if (condition.SortConditions.Count == 0)
                for (var i = 0; i < condition.Groups.Count; i++) condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = i });

            condition.LimitCount = maxGroups is { } max ? Math.Clamp(limit ?? max, 1, max) : limit;
            return condition;

            //中身の無い指定。黙って飛ばすと、指定したつもりの結果と違うものが返る
            void ThrowIfAny<T>(T[]? items, Func<T?, bool> isEmpty, string name)
            {
                var index = strict && items != null ? Array.FindIndex(items, e => isEmpty(e)) : -1;
                if (index >= 0) throw new RecordQueryException(RecordQueryError.FieldRequired, $"{path}{name}[{index}]");
            }
        }

        /// <summary>集計する行を選ぶ集計。返すグループではないので、件数の上限は掛けない (黙って切ると、選ばれるはずの行が消える)。</summary>
        public AggregateCondition? BuildGroupSelection(GroupSelection? selection, int fiscalYearStartMonth, string path = "withinGroupsOf")
        {
            if (selection == null) return null;
            if (selection.Limit is <= 0) throw new RecordQueryException(RecordQueryError.InvalidLimit, path + ".limit");
            var condition = BuildAggregateCondition(selection.Filter, selection.GroupBy, selection.Measures, selection.Having, selection.Sort, selection.Limit, null, fiscalYearStartMonth, path + ".");
            return condition.Groups.Count > 0 ? condition : throw new RecordQueryException(RecordQueryError.WithinNoGroups, path + ".groupBy");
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
                RecordQueryError.MemberRequired => $"項目 '{a[0]}' は値を複数持ちます。'{a[0]}.名前' の形で、中の値まで書いてください (名前は describe_module)。",
                RecordQueryError.AndWithOr => "1 つの条件に and と or を同時には指定できません。どちらかを入れ子にしてください。",
                RecordQueryError.EmptyCondition => "中身の無い条件があります。field か、and / or のグループを書いてください。",
                RecordQueryError.UnknownComparison => $"比較 '{a[0]}' は使えません (Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual / Like / In / NotIn / ContainsAll / Exists / NotExists)。",
                RecordQueryError.NotComparable => $"項目 '{a[0]}' に比較 '{a[1]}' は使えません (Exists / NotExists は一覧の項目だけ、ContainsAll は一覧の行の項目だけ)。",
                RecordQueryError.ValueNotUsed => $"項目 '{a[0]}' の条件に、使わない値があります (Exists / NotExists には value も otherField も書かない。otherField と value は片方だけ)。",
                RecordQueryError.OtherFieldComparison => "otherField に使える比較は Equal / NotEqual / LessThan / LessThanOrEqual / GreaterThan / GreaterThanOrEqual だけです。",
                RecordQueryError.OtherFieldType => $"項目 '{a[0]}' と '{a[1]}' は型が違うか、列どうしで比べられない項目です。",
                RecordQueryError.OtherFieldPlace => $"項目 '{a[0]}' と '{a[1]}' は比べられません。比べられるのは、同じレコードの項目どうし (同じ一覧の行の項目どうしも) と、一覧の行の項目 (field に書く) とその一覧を持つレコードの項目 (otherField に書く) です。",
                RecordQueryError.InvalidValue => $"項目 '{a[0]}' の値がその項目の型に合いません (日付は yyyy-MM-dd、日時は yyyy-MM-ddTHH:mm:ss、数値は数)。",
                RecordQueryError.ListRequired => $"項目 '{a[0]}' の In / NotIn / ContainsAll の値は、null を含まない、値が 1 つ以上の配列で指定してください (空の項目を探すなら Equal / NotEqual に null)。",
                RecordQueryError.SemanticLinked => $"項目 '{a[0]}' はリンク先の意味検索の項目なので条件に使えません (自分のモジュールの項目だけ)。",
                RecordQueryError.SemanticNoColumns => $"項目 '{a[0]}' は列が設定されていないので条件に使えません。",
                RecordQueryError.SemanticOnlyLike => $"項目 '{a[0]}' (意味検索) に使える比較は Like だけです (値はスペース区切りのキーワード。すべて含む行に絞ります)。",
                RecordQueryError.SemanticNoKeywords => $"項目 '{a[0]}' の Like にはキーワード (文字列) を指定してください。",
                RecordQueryError.FieldRequired => "中身の無い指定があります。項目名を書いてください。",
                RecordQueryError.WithinNoGroups => "withinGroupsOf には groupBy が 1 つ以上要ります。",
                RecordQueryError.InvalidLimit => "limit は 1 以上で指定してください。",
                RecordQueryError.NotSortable or RecordQueryError.SemanticSort => $"項目 '{a[0]}' では並べられません。",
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
                RecordQueryError.TooManyConditions => $"条件が多すぎます (項目の比較は、合わせて {a[0]} 個まで)。",
                RecordQueryError.TooManyValues => $"条件の値が多すぎます (In / NotIn / ContainsAll の値と、意味検索の項目のキーワードの語を合わせて {a[0]} 個まで。ContainsAll があると、名前の先頭の項目 (Tags.Name なら Tags) がそれと同じ条件について、条件の数と値の数の合計を、ContainsAll の値 1 つにつき 1 回ずつ余分に数えます)。値を減らすか、条件を分けて読んでください。",
                _ => $"sort の index '{a[0]}' は {a[1]} の範囲外です (0〜{a[2]})。",
            };
        }
    }
}
