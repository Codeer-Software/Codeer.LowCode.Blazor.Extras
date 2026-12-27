using Codeer.LowCode.Blazor.DataLogic;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text.Json.Nodes;
using JsonObject = System.Text.Json.Nodes.JsonObject;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// 画面のデータを入れる JSON の見本 (<see cref="JsonTransferField"/> の JSON がそのまま受ける形)。値は全部 null。
    /// 入れられる項目だけを書く。説明では書ける項目でも、JSON では入らないものは書かない (Id・添付・JSON の項目 = 同じ値の項目がある・行を親の列に持つ一覧・全部の行を持たない一覧)。
    /// </summary>
    internal static class JsonTemplate
    {
        /// <summary>入れられる項目が無ければ null。</summary>
        public static async Task<JsonObject?> CreateAsync(DesignData design, AppMetadataBuilder builder, ModuleMetadata module)
        {
            if (!module.CanCreate && !module.CanUpdate || design.Modules.Find(module.Name) is not { } moduleDesign) return null;
            var data = new ModuleData { Name = module.Name };
            foreach (var field in module.Fields ?? [])
            {
                if (field.ReadOnly || moduleDesign.Fields.FirstOrDefault(e => e.Name == field.Name) is not { } fieldDesign) continue;
                if (field.Type is FieldTypes.List or FieldTypes.Module)
                {
                    if (await CreateRowsAsync(design, builder, fieldDesign, field) is { } rows) data.Fields[field.Name] = rows;
                }
                else if (CreateValue(fieldDesign) is { } value) data.Fields[field.Name] = value;
            }
            if (data.Fields.Count == 0) return null;
            var json = JsonNode.Parse(JsonConverterEx.SerializeObject(data))!.AsObject();
            ShowValues(design, json);
            return json;
        }

        static FieldDataBase? CreateValue(FieldDesignBase field)
            => OwnedRecordsExtensions.IsSystemOrLinkedField(field.Name) || field is FileFieldDesign or JsonFieldDesign or IEditHistoryExcludedFieldDesign ? null : field.CreateData();

        //行 (埋め込みは中身) を 1 つ持つデータ。行の中の一覧・埋め込みは、足す行には入らないので書かない
        static async Task<FieldDataBase?> CreateRowsAsync(DesignData design, AppMetadataBuilder builder, FieldDesignBase field, FieldMetadata metadata)
        {
            var own = (field as IOwnedRecordsFieldDesign)?.GetOwnedRecords(design.Modules).FirstOrDefault(e => e.Name == field.Name);
            if (own is not { HoldsAllRecords: true } || field.CreateData() is not { } data || data is not IOwnedRecordsData records) return null;
            if (design.Modules.Find(own.Condition.ModuleName) is not { } rowDesign || await builder.DescribeAsync(rowDesign.Name) is not { } rowModule) return null;

            var row = new ModuleData { Name = rowDesign.Name };
            foreach (var item in rowModule.Fields ?? [])
            {
                //書かなければ入る項目 (親への結び付きなど) は書かない。null のまま入れると結び付きが外れる (値を複数持つ項目は丸ごと入るので、一部だけが決まる項目も書かない)
                if (item.ReadOnly || item.Type is FieldTypes.List or FieldTypes.Module || metadata.List?.PresetFields?.Any(e => e == item.Name || e.StartsWith(item.Name + ".", StringComparison.Ordinal)) == true) continue;
                if (rowDesign.Fields.FirstOrDefault(e => e.Name == item.Name) is { } itemDesign && CreateValue(itemDesign) is { } value) row.Fields[item.Name] = value;
            }
            if (row.Fields.Count == 0) return null;
            //今ある行は Id で突き合わせる (埋め込みは、今指しているレコードと決まっている)
            if (!own.IsReferencedByOwner && FieldRules.IdField(rowDesign) != null) row.Fields = new[] { KeyValuePair.Create<string, FieldDataBase>(SystemFieldNames.Id, new IdFieldData()) }.Concat(row.Fields).ToDictionary(e => e.Key, e => e.Value);
            records.SetOwnedRows([row]);
            return data;
        }

        //値の項目を { "Value": null, "TypeFullName": … } (値を複数持つ項目は、その全部) にそろえる (空の値は JSON に出ないので、書く場所が分からない)
        static void ShowValues(DesignData design, JsonObject module)
        {
            var moduleDesign = design.Modules.Find((string?)module["Name"] ?? string.Empty);
            var fields = module["Fields"]!.AsObject();
            foreach (var (name, field) in fields.ToList())
            {
                if (field?["Children"] is JsonArray rows)
                {
                    foreach (var row in rows) ShowValues(design, row!.AsObject());
                    Keep(field.AsObject(), "Children");
                }
                else if (field?["Data"] is JsonObject data)
                {
                    ShowValues(design, data);
                    Keep(field.AsObject(), "Data");
                }
                else
                {
                    var names = moduleDesign?.Fields.FirstOrDefault(e => e.Name == name) is { } fieldDesign && FieldRules.IsMultiple(fieldDesign) ? FieldRules.Members(fieldDesign).Select(e => e.Name) : ["Value"];
                    var value = new JsonObject();
                    foreach (var member in names) value[member] = null;
                    value["TypeFullName"] = field!["TypeFullName"]!.DeepClone();
                    fields[name] = value;
                }
            }

            //読み出しの都合の値 (IsLoaded など) は、書く人には要らない
            static void Keep(JsonObject field, string content)
            {
                foreach (var name in field.Select(e => e.Key).Where(e => e != content && e != "TypeFullName").ToList()) field.Remove(name);
            }
        }
    }
}
