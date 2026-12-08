namespace Codeer.LowCode.Blazor.Extras.Designs
{
    /// <summary>
    /// 同じモジュールの MailField を文面のひな型に使い、宛先を自分で入れるフィールドの宣言。
    /// MailField の設計チェックは、宛先 (To / ToVariable) が空のとき、同じモジュールのフィールドにこれを問い合わせる。
    /// 宛先を入れると答えたフィールドがあれば、宛先が空でも指摘しない。
    /// Extras の外のフィールド (アプリ独自のフィールド・ほかのパッケージ) も実装できる。
    /// </summary>
    public interface IMailRecipientSupplierFieldDesign
    {
        /// <summary>その MailField の宛先を、このフィールドが入れるか。</summary>
        /// <param name="mailFieldName">同じモジュールの MailField の名前。</param>
        bool SuppliesMailRecipient(string mailFieldName);
    }
}
