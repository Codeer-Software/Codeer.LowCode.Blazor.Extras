using Codeer.LowCode.Blazor.Repository.Data;

namespace Codeer.LowCode.Blazor.Extras.Data
{
    /// <summary>ApiAccessField の値。秘密そのものは持たない (ハッシュだけ。列は書き込み専用なので、読み込みでは常に空)。</summary>
    public class ApiAccessFieldData : FieldDataBase
    {
        public ApiAccessFieldData() : base(typeof(ApiAccessFieldData).FullName!) { }

        /// <summary>秘密の SHA-256 (16 進の小文字)。発行・作り直しの保存のときだけ入る。</summary>
        public string? SecretHash { get; set; }

        public override bool Equals(object? obj) => obj is ApiAccessFieldData o && SecretHash == o.SecretHash;
        public override int GetHashCode() => SecretHash?.GetHashCode() ?? 0;
        public ApiAccessFieldData Clone() => (ApiAccessFieldData)MemberwiseClone();
    }
}
