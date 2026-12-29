namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// アクセストークンで守る口。トークンの宛先はこの口の URL に縛る。この口を使えるかは、人ごとの許可 (<see cref="ApiAccessStore"/>) のうち <see cref="Kind"/> のものが決める。
    /// </summary>
    /// <param name="Path">口のパス (アプリのルートから。例: "/mcp"・"/api/v1")。このパスと、その下のパスを守る。</param>
    /// <param name="Kind">口の種類。</param>
    public sealed record OAuthResource(string Path, OAuthResourceKind Kind);

    /// <summary>アクセストークンで守る口の種類。人ごとの許可は、この種類ごとに持つ。</summary>
    public enum OAuthResourceKind
    {
        /// <summary>REST API (ホストが自分で足す HTTP の口もこれ)。</summary>
        Rest,

        /// <summary>MCP。</summary>
        Mcp,
    }

    /// <summary>その要求に今認めている範囲 (使える口の種類と、スコープ)。</summary>
    internal sealed record OAuthGrant(bool AllowRest, bool AllowMcp, IReadOnlyList<string> Scopes)
    {
        static readonly string[] ReadOnly = [OAuthScopes.DataRead];
        static readonly string[] ReadWrite = [OAuthScopes.DataRead, OAuthScopes.DataWrite];

        /// <summary>全部の口で、読み書きできる。</summary>
        public static OAuthGrant All { get; } = new(true, true, ReadWrite);

        /// <summary>全部の口で、設定に書いたスコープだけ (設定で登録したクライアント)。</summary>
        public static OAuthGrant OfScopes(IReadOnlyList<string> scopes) => new(true, true, ReadWrite.Intersect(scopes, StringComparer.Ordinal).ToArray());

        /// <summary>人ごとの許可のとおり。</summary>
        public static OAuthGrant Of(ApiAccess access) => new(access.AllowRest, access.AllowMcp, access.AllowWrite ? ReadWrite : ReadOnly);

        public bool Allows(OAuthResource resource) => resource.Kind == OAuthResourceKind.Mcp ? AllowMcp : AllowRest;

        /// <summary>発行するスコープ。要求に指定が無ければ認めているもの全部、有ればそのうち認めているもの (1 つも無ければ空)。</summary>
        public IReadOnlyList<string> IssuedScopes(IEnumerable<string> requested)
        {
            var list = requested.ToList();
            return list.Count == 0 ? Scopes : Scopes.Intersect(list, StringComparer.Ordinal).ToList();
        }
    }
}
