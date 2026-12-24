namespace Codeer.LowCode.Blazor.Extras.Components
{
    //このパッケージの静的ファイル (wwwroot) のパス。パッケージの版を付けて、版を上げた後にブラウザが前の版のファイルを使い続けないようにする
    //(前の版の JS に無い関数を新しい版の画面が呼ぶと例外になる)。JS の中から別の JS を読む所は、自分の URL に付いた版を引き継ぐ
    internal static class ExtrasContent
    {
        private static readonly string _version = typeof(ExtrasContent).Assembly.GetName().Version?.ToString() ?? string.Empty;

        internal static string Path(string fileName) => $"./_content/Codeer.LowCode.Blazor.Extras/{fileName}?v={_version}";
    }
}
