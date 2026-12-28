using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Extras.SeleniumDrivers
{
    public class ApiClientFieldDriver : ComponentBase
    {
        //発行・作り直し (文字は設計の IssueText / ReissueText)
        public ButtonDriver IssueButton => ByCssSelector("button[data-system='api-client-issue']").Wait();

        //発行の直後に 1 回だけ出るダイアログ
        public string TokenUrl => Value("api-client-token-url");
        public string IssuedClientId => Value("api-client-issued-id");
        public string IssuedSecret => Value("api-client-issued-secret");
        public ButtonDriver DialogCloseButton => ByCssSelector("[data-system='component-dialog'] .modal-footer button.btn-primary").Wait();

        string Value(string name) => ByCssSelector($"input[data-system='{name}']").Wait().Find().GetAttribute("value");

        public ApiClientFieldDriver(IWebElement element) : base(element) { }
        public static implicit operator ApiClientFieldDriver(ElementFinder finder) => finder.Find<ApiClientFieldDriver>();
    }
}
