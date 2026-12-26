using Codeer.LowCode.Blazor.Repository.Design;
using System.Reflection;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>JSON の項目と、その中の値 (ノード) を持つ項目の対応。列の指定が「JSON の項目名/キー」か、JSON の項目の設定にあるキーだけの書き方 (本体と同じ読み方)。</summary>
    internal static class JsonNodes
    {
        /// <summary>ノードの値を持つ項目なら、その JSON の項目。</summary>
        public static JsonFieldDesign? Parent(ModuleDesign module, FieldDesignBase field)
            => field is JsonFieldDesign ? null : module.Fields.OfType<JsonFieldDesign>().FirstOrDefault(e => Key(module, e, field) != null);

        /// <summary>JSON の項目のキー → そのノードの値を持つ項目。</summary>
        public static FieldDesignBase? Find(ModuleDesign module, JsonFieldDesign json, string key)
            => module.Fields.FirstOrDefault(e => !e.Name.Contains('.') && Key(module, json, e) == key);

        static string? Key(ModuleDesign module, JsonFieldDesign json, FieldDesignBase field)
        {
            var column = Column(field);
            if (field is JsonFieldDesign || string.IsNullOrEmpty(column)) return null;
            if (column.StartsWith(json.Name + "/", StringComparison.Ordinal)) return column.Split('/')[1];
            //「項目名/キー」の書き方の項目がほかにあれば、キーだけの項目は普通の列
            if (module.Fields.Any(e => Column(e)?.EndsWith("/" + column, StringComparison.Ordinal) == true)) return null;
            return json.JsonFieldSettings.JsonNodes.Any(e => e.Key == column) ? column : null;
        }

        /// <summary>JSON の項目の値 (ノード) を持つ列の指定。どの列もノードでなければ空。</summary>
        public static string Column(FieldDesignBase field, ModuleDesign module)
            => field.GetType().GetProperties().Where(e => e.GetCustomAttribute<DbColumnAttribute>() != null).Select(e => e.GetValue(field) as string ?? string.Empty)
                .FirstOrDefault(column => module.Fields.OfType<JsonFieldDesign>().Any(e => column.StartsWith(e.Name + "/", StringComparison.Ordinal))) ?? string.Empty;

        static string? Column(FieldDesignBase field) => field is ListFieldDesignBase list ? list.DbColumn : FieldRules.ValueColumn(field);
    }
}
