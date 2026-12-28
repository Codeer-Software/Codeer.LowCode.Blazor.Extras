using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Reflection;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>JSON の項目と、その中の値 (ノード) を持つ項目の対応。列の指定が「JSON の項目名/キー」か、JSON の項目の設定にあるキーだけの書き方 (本体と同じ読み方)。</summary>
    internal static class JsonNodes
    {
        /// <summary>ノードの値を持つ項目なら、その JSON の項目。</summary>
        public static JsonFieldDesign? Parent(ModuleDesign module, FieldDesignBase field)
            => field is JsonFieldDesign ? null : module.Fields.OfType<JsonFieldDesign>().FirstOrDefault(json => Columns(field).Any(e => Key(module, json, e.Column) != null));

        /// <summary>
        /// 本体が読み戻せない型のノードを持つ項目か。JSON の項目のノードに入れた数は decimal の値としてだけ読め、ほかの数の型 (int など) だと、値があるレコードの読み出しが失敗する。書かせない。
        /// </summary>
        public static bool HasUnreadableNode(ModuleDesign module, FieldDesignBase field)
            => field is not (JsonFieldDesign or ListFieldDesignBase) && FieldRules.Columns(field).Any(e => (e.Member == null ? FieldRules.ValueType(field) : e.Member.Type) is { } type && type != typeof(decimal) && FieldRules.IsNumber(type)
                && module.Fields.OfType<JsonFieldDesign>().Any(json => Key(module, json, e.Column) != null));

        /// <summary>JSON の項目のキー → そのノードの値を持つ項目 (値を複数持つ項目なら、その中の値も)。</summary>
        public static JsonNodeField? Find(ModuleDesign module, JsonFieldDesign json, string key)
        {
            foreach (var field in module.Fields.Where(e => !e.Name.Contains('.') && e is not JsonFieldDesign))
                foreach (var (column, member) in Columns(field))
                    if (Key(module, json, column) == key) return new JsonNodeField(field, member);
            return null;
        }

        static string? Key(ModuleDesign module, JsonFieldDesign json, string column)
        {
            if (column.StartsWith(json.Name + "/", StringComparison.Ordinal)) return column.Split('/')[1];
            //「項目名/キー」の書き方の項目がほかにあれば、キーだけの項目は普通の列
            if (module.Fields.SelectMany(Columns).Any(e => e.Column.EndsWith("/" + column, StringComparison.Ordinal))) return null;
            return json.JsonFieldSettings.JsonNodes.Any(e => e.Key == column) ? column : null;
        }

        /// <summary>JSON の項目の値 (ノード) を持つ列の指定。どの列もノードでなければ空。</summary>
        public static string Column(FieldDesignBase field, ModuleDesign module)
            => field.GetType().GetProperties().Where(e => e.GetCustomAttribute<DbColumnAttribute>() != null).Select(e => e.GetValue(field) as string ?? string.Empty)
                .FirstOrDefault(column => module.Fields.OfType<JsonFieldDesign>().Any(e => column.StartsWith(e.Name + "/", StringComparison.Ordinal))) ?? string.Empty;

        static IEnumerable<(string Column, FieldMember? Member)> Columns(FieldDesignBase field)
            => field is ListFieldDesignBase list ? string.IsNullOrEmpty(list.DbColumn) ? [] : [(list.DbColumn, null)] : FieldRules.Columns(field);
    }

    /// <summary>JSON の項目のノードの値を持つ項目。Member = 値を複数持つ項目の中の値。</summary>
    internal sealed record JsonNodeField(FieldDesignBase Field, FieldMember? Member)
    {
        public string Name => Member == null ? Field.Name : Field.Name + "." + Member.Name;
    }
}
