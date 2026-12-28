using Codeer.LowCode.Blazor.Repository.Data;

namespace Codeer.LowCode.Blazor.Extras.Data
{
    /// <summary>ApiClientField の値。秘密そのものは持たない (ハッシュだけ。列は書き込み専用なので、読み込みでは常に空)。</summary>
    public class ApiClientFieldData : FieldDataBase
    {
        public ApiClientFieldData() : base(typeof(ApiClientFieldData).FullName!) { }

        /// <summary>秘密の SHA-256 (16 進の小文字)。発行・作り直しの保存のときだけ入る。</summary>
        public string? SecretHash { get; set; }

        public override bool Equals(object? obj) => obj is ApiClientFieldData o && SecretHash == o.SecretHash;
        public override int GetHashCode() => SecretHash?.GetHashCode() ?? 0;
        public ApiClientFieldData Clone() => (ApiClientFieldData)MemberwiseClone();
    }
}
