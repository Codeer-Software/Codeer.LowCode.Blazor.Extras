using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Extras.SeleniumDrivers
{
    public class ApiAccessFieldDriver : ComponentBase
    {
        //発行・作り直し (文字は設計の IssueText / ReissueText)
        public ButtonDriver IssueButton => ByCssSelector("button[data-system='api-access-issue']").Wait();

        //発行の直後に 1 回だけ出るダイアログ
        public string TokenUrl => Value("api-access-token-url");
        public string IssuedClientId => Value("api-access-issued-id");
        public string IssuedSecret => Value("api-access-issued-secret");
        public ButtonDriver DialogCloseButton => ByCssSelector("[data-system='component-dialog'] .modal-footer button.btn-primary").Wait();

        string Value(string name) => ByCssSelector($"input[data-system='{name}']").Wait().Find().GetAttribute("value");

        public ApiAccessFieldDriver(IWebElement element) : base(element) { }
        public static implicit operator ApiAccessFieldDriver(ElementFinder finder) => finder.Find<ApiAccessFieldDriver>();
    }
}
