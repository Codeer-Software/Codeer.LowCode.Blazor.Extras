# HttpService のエラーの受け手を、流れごとに持つ修正案

作成: 2026-12-07。`Document/HttpServiceエラー受け手TODO.md` の「案 1」のコードです。

状態: **まだ入れていません。** メンションのレビュー (2026-12-06) で、feature/mention では `HttpService` を変えないと決まっています。コードはこの文書に置くだけです。TODO に着手するときに、このとおりに入れて、ブラウザで確かめます。

経緯: 案 1 は、メンションのレビューのとき (2026-12-04) に一度作られて、取り下げられました。そのときのコードは残っていませんでした (リポジトリの履歴にも枝にも無い)。この文書のコードは、TODO の説明をもとに 2026-12-07 に作り直したものです。前のコードと同じとは限りません。

## 変えること

- 変えるファイルは `Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs` だけです。`IHttpService` の形と、受け手を使う側のコードは変えません。
- 受け手を、サービスに 1 つの一覧で持つのをやめて、`AsyncLocal` で処理の流れごとに持ちます。受け手は、同じ流れで 1 つ前に登録された受け手 (`Parent`) を指します。
- 通信が失敗したら、その流れから見える受け手のうち、外していないものを、登録した順に呼びます。1 つも無ければ、今までどおり画面に知らせます (`_logger.Error`)。
- 外した受け手には印 (`IsDisposed`) を付けて、呼びません。受け手の登録中に、待たずに始めた処理には、外した後も受け手が残って見えるためです。

## 動きの違い

| 場面 | 今 | 修正の後 |
|---|---|---|
| 受け手を登録した処理が、その中で待った通信の失敗 | 受け手に渡る | 同じ |
| 受け手を登録した処理から呼んだ先 (その先の async の処理) の通信の失敗 | 受け手に渡る | 同じ |
| 受け手の登録中に、待たずに始めた処理の通信の失敗 (登録中に失敗) | 受け手に渡る | 同じ |
| 同じ処理が、受け手を外した後に失敗 | 画面に知らせる | 同じ |
| 受け手を重ねて登録 | 登録した順に全部へ渡る | 同じ |
| **受け手の登録中の、ほかの流れ (別のボタン・別のフィールド・保存など) の通信の失敗** | **受け手に渡る (画面に出ない)** | **画面に知らせる** |
| **受け手を登録して応答を待つ流れが 2 つあるとき** | **どちらの失敗も、両方の受け手に渡る** | **それぞれ、自分の流れの失敗だけを受け取る** |

太字の 2 行が、直る所です。

## 受け手を使っている所への影響

受け手を登録している所は 5 つです。どれも、同じ async の処理の中で登録して、その中で通信を待つ書き方なので、そのまま動きます (コードを読んで確かめました)。

- `Api/ExtrasTransport.cs` の `CallAsync` (`onError` を渡したとき)。共通の API を使う機能の全部が通ります: メンションの通知・メールのプレビュー・認証アプリの状態・ジョブの状態・AI チャット・意味検索の再索引。
- `Fields/AIChatConversation.cs` (専用の EndPoint のとき。送信から返事の終わりまで。中断の DELETE)。
- `Fields/SemanticSearchField.cs` (専用の EndPoint のとき。再索引の開始から終わりまで。中断の DELETE)。
- `Fields/JobTriggerField.cs` (専用の EndPoint のとき。状態の問い合わせ)。
- `ScriptObjects/WebApiService.cs` (スクリプトの Web API)。

修正の後は、次の書き方では受け手が効きません。Extras の中には、この書き方はありません。ホストやアプリの独自のコードにあれば、そこは画面に知らせが出るようになります。

- async の処理の中で受け手を登録して、その受け手を呼んだ側に返し、呼んだ側が通信する (async の処理の中で入れた値は、呼んだ側の流れには残りません)。
- ある操作で受け手を登録して、別の操作やタイマーの処理で通信する。

## コード

`Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs` の差分です。

```diff
diff --git a/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs b/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
index be7e7bc..bc43de5 100644
--- a/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
+++ b/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
@@ -12,7 +12,9 @@ namespace Codeer.LowCode.Blazor.Extras.Services
         readonly HttpClient _http;
         readonly Codeer.LowCode.Blazor.RequestInterfaces.ILogger _logger;
         readonly LoadingService _loadingService;
-        readonly List<ErrorCheckerScope> _checkers = new List<ErrorCheckerScope>();
+        //エラーの受け手。登録した処理の流れ (その中で待った通信) にだけ効く。
+        //サービスに 1 つの一覧で持つと、受け手を登録して応答を待っている間の、ほかの流れの通信の失敗まで受け手に渡り、画面に知らされない
+        readonly AsyncLocal<ErrorCheckerScope?> _checker = new AsyncLocal<ErrorCheckerScope?>();
 
         public HttpService(HttpClient http, LoadingService loadingService, Codeer.LowCode.Blazor.RequestInterfaces.ILogger logger)
         {
@@ -133,26 +135,45 @@ namespace Codeer.LowCode.Blazor.Extras.Services
 
         async Task Error(HttpStatusCode code, string message)
         {
-            if (_checkers.Any()) _checkers.ForEach(e => e.Error(code, message));
-            else await _logger.Error(message);
+            //この流れで登録されている受け手 (外したものは除く) を、登録した順に呼ぶ。1 つも無ければ画面に知らせる
+            var checkers = new List<ErrorCheckerScope>();
+            for (var e = _checker.Value; e != null; e = e.Parent)
+            {
+                if (!e.IsDisposed) checkers.Insert(0, e);
+            }
+            if (checkers.Count == 0) await _logger.Error(message);
+            else checkers.ForEach(e => e.Error(code, message));
         }
 
         public IDisposable AddChecker(Action<HttpStatusCode, string> check)
-            => new ErrorCheckerScope(check, _checkers);
+            => new ErrorCheckerScope(check, _checker);
 
         class ErrorCheckerScope : IDisposable
         {
-            List<ErrorCheckerScope> _checkers;
-            Action<HttpStatusCode, string> _check;
+            readonly AsyncLocal<ErrorCheckerScope?> _current;
+            readonly Action<HttpStatusCode, string> _check;
+            volatile bool _isDisposed;
+
+            //同じ流れで 1 つ前に登録された受け手
+            public ErrorCheckerScope? Parent { get; }
 
-            public ErrorCheckerScope(Action<HttpStatusCode, string> check, List<ErrorCheckerScope> checkers)
+            //外した後は呼ばない。登録中に始まった別の流れ (待たずに始めた処理) には、外した受け手が残って見える
+            public bool IsDisposed => _isDisposed;
+
+            public ErrorCheckerScope(Action<HttpStatusCode, string> check, AsyncLocal<ErrorCheckerScope?> current)
             {
                 _check = check;
-                _checkers = checkers;
-                _checkers.Add(this);
+                _current = current;
+                Parent = current.Value;
+                current.Value = this;
             }
 
-            public void Dispose() => _checkers.Remove(this);
+            public void Dispose()
+            {
+                _isDisposed = true;
+                //登録した流れで外したときは、1 つ前の受け手に戻す
+                if (_current.Value == this) _current.Value = Parent;
+            }
 
             public void Error(HttpStatusCode code, string message)
                 => _check(code, message);
```

## テスト

新しいファイル `Source/Codeer.LowCode.Blazor.Extras.Test/Services/HttpServiceCheckerTest.cs` です。本物の `HttpService` に、応答を止められる偽の `HttpMessageHandler` を付けて動かします。

```csharp
using Codeer.LowCode.Blazor.Components.AppParts.Loading;
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Test.Services
{
    //エラーの受け手 (AddChecker) は、登録した処理の流れ (その中で待った通信) にだけ効く
    public class HttpServiceCheckerTest
    {
        //"/fail" で始まるパスは 500、ほかは 200 を返す。Gates に入れたパスは、栓を抜くまで応答を返さない
        class GateHandler : HttpMessageHandler
        {
            public Dictionary<string, TaskCompletionSource> Gates { get; } = new();

            public TaskCompletionSource Hold(string path)
                => Gates[path] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (Gates.TryGetValue(path, out var gate)) await gate.Task;
                return path.StartsWith("/fail")
                    ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("failed " + path) }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
            }
        }

        GateHandler _handler = null!;
        ListLogger _logger = null!;
        HttpService _http = null!;

        [SetUp]
        public void SetUp()
        {
            _handler = new GateHandler();
            _logger = new ListLogger();
            _http = new HttpService(new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") }, new LoadingService(), _logger);
        }

        [TearDown]
        public void TearDown() => _handler.Dispose();

        //受け手を登録して通信し、受け手が受け取ったエラーを返す
        async Task<List<string>> CallWithCheckerAsync(string path)
        {
            var errors = new List<string>();
            using var checker = _http.AddChecker((_, message) => errors.Add(message));
            await _http.GetAsync(path, loading: false);
            return errors;
        }

        [Test]
        public async Task 登録した流れの通信の失敗は受け手に渡り画面には知らせない()
        {
            var errors = await CallWithCheckerAsync("/fail");

            Assert.That(errors, Is.EqualTo(new[] { "failed /fail" }));
            Assert.That(_logger.ErrorList, Is.Empty);
        }

        [Test]
        public async Task 受け手が無ければ画面に知らせる()
        {
            await _http.GetAsync("/fail", loading: false);

            Assert.That(_logger.ErrorList, Is.EqualTo(new[] { "failed /fail" }));
        }

        [Test]
        public async Task 受け手を登録して応答を待つ間のほかの流れの失敗は画面に知らせる()
        {
            //受け手を登録した通信が、応答を待っている
            var gate = _handler.Hold("/slow");
            var waiting = CallWithCheckerAsync("/slow");

            //その間に、ほかの流れの通信が失敗する
            await _http.GetAsync("/fail", loading: false);
            Assert.That(_logger.ErrorList, Is.EqualTo(new[] { "failed /fail" }));

            gate.SetResult();
            Assert.That(await waiting, Is.Empty);
        }

        [Test]
        public async Task 受け手を登録して待つ流れが2つあってもそれぞれの失敗だけを受け取る()
        {
            var gate1 = _handler.Hold("/fail/1");
            var gate2 = _handler.Hold("/fail/2");
            var waiting1 = CallWithCheckerAsync("/fail/1");
            var waiting2 = CallWithCheckerAsync("/fail/2");

            gate2.SetResult();
            Assert.That(await waiting2, Is.EqualTo(new[] { "failed /fail/2" }));
            gate1.SetResult();
            Assert.That(await waiting1, Is.EqualTo(new[] { "failed /fail/1" }));
            Assert.That(_logger.ErrorList, Is.Empty);
        }

        [Test]
        public async Task 登録した流れから呼んだ先の通信の失敗も受け手に渡る()
        {
            var errors = new List<string>();
            async Task InnerAsync()
            {
                await Task.Yield();
                await _http.GetAsync("/fail", loading: false);
            }

            using (_http.AddChecker((_, message) => errors.Add(message)))
            {
                await InnerAsync();
            }

            Assert.That(errors, Is.EqualTo(new[] { "failed /fail" }));
            Assert.That(_logger.ErrorList, Is.Empty);
        }

        [Test]
        public async Task 受け手を重ねると登録した順に両方へ渡り内側を外すと外側だけに渡る()
        {
            var calls = new List<string>();
            using (_http.AddChecker((_, _) => calls.Add("outer")))
            {
                using (_http.AddChecker((_, _) => calls.Add("inner")))
                {
                    await _http.GetAsync("/fail", loading: false);
                }
                Assert.That(calls, Is.EqualTo(new[] { "outer", "inner" }));

                await _http.GetAsync("/fail", loading: false);
                Assert.That(calls, Is.EqualTo(new[] { "outer", "inner", "outer" }));
            }

            //全部外した後は、画面に知らせる
            await _http.GetAsync("/fail", loading: false);
            Assert.That(calls, Has.Count.EqualTo(3));
            Assert.That(_logger.ErrorList, Is.EqualTo(new[] { "failed /fail" }));
        }

        [Test]
        public async Task 登録中に始めた待たない処理の失敗は登録中なら受け手に渡る()
        {
            var errors = new List<string>();
            var gate = _handler.Hold("/fail");
            using (_http.AddChecker((_, message) => errors.Add(message)))
            {
                var started = _http.GetAsync("/fail", loading: false);
                gate.SetResult();
                await started;
            }

            Assert.That(errors, Is.EqualTo(new[] { "failed /fail" }));
            Assert.That(_logger.ErrorList, Is.Empty);
        }

        [Test]
        public async Task 外した受け手は登録中に始めた待たない処理の失敗でも呼ばれない()
        {
            var errors = new List<string>();
            var gate = _handler.Hold("/fail");
            Task started;
            using (_http.AddChecker((_, message) => errors.Add(message)))
            {
                //登録中に始まった流れには、外した後も受け手が残って見える
                started = _http.GetAsync("/fail", loading: false);
            }

            gate.SetResult();
            await started;

            Assert.That(errors, Is.Empty);
            Assert.That(_logger.ErrorList, Is.EqualTo(new[] { "failed /fail" }));
        }

        [Test]
        public async Task 受け手を登録した処理を待った後の通信の失敗は画面に知らせる()
        {
            //受け手を登録するのは async の処理の中。呼んだ側の流れには残らない
            Assert.That(await CallWithCheckerAsync("/ok"), Is.Empty);

            await _http.GetAsync("/fail", loading: false);
            Assert.That(_logger.ErrorList, Is.EqualTo(new[] { "failed /fail" }));
        }
    }
}
```

## 確かめたこと (2026-12-07)

- 今のコードのまま上のテストを動かすと、9 本のうち 2 本が失敗します (問題の再現)。
  - 「受け手を登録して応答を待つ間のほかの流れの失敗は画面に知らせる」
  - 「受け手を登録して待つ流れが2つあってもそれぞれの失敗だけを受け取る」
- 修正を入れると、9 本とも通ります。
- 修正を入れた状態で、Extras のテストの全部が通りました (合格 1698・スキップ 4・失敗 0。`dotnet test Source/Codeer.LowCode.Blazor.Extras.Test -m:1`)。
- 確かめた後に、`HttpService.cs` は元に戻し、テストのファイルも外しました (feature/mention には入れていません)。

## 確かめていないこと

- ブラウザでの動き (Blazor WebAssembly・Blazor Server)。入れるときは、受け手を使う機能の全部を動かして確かめます: AI チャット・意味検索の再索引・ジョブ・スクリプトの Web API・認証アプリの状態・メールのプレビュー・メンションの通知。
- ホストやアプリの独自のコード (上の「修正の後は、次の書き方では受け手が効きません」)。
- `IHttpService` を独自に実装したホストには、この修正は効きません。テストの偽物 (`JobTriggerFieldTest` の `FakeHttpService`) も、今の持ち方 (一覧) のままです。
