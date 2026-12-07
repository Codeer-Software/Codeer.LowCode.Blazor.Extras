# HttpService のエラーの受け手を、流れごとに持つ修正案

作成: 2026-12-07。`Document/HttpServiceエラー受け手TODO.md` の「案 1」のコードです。

状態: **まだ入れていません。** メンションのレビュー (2026-12-06) で、feature/mention では `HttpService` を変えないと決まっています。コードはこの文書に置くだけです。TODO に着手するときに、このとおりに入れて、ブラウザで確かめます。

経緯: 案 1 は、メンションのレビューのとき (2026-12-04) に一度作られて、取り下げられました。そのときのコードはリポジトリの履歴にも枝にも無かったので、この文書のコードは、TODO の説明をもとに 2026-12-07 に作り直したものです。その後、元のコードが作業用の一時フォルダに残っていたので、末尾の「付録」に置きました。仕組みは同じで、元のコードでもこの文書のテストは通ります (違いは付録)。**入れるときに使うのは、この文書の「コード」と「テスト」です。**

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

## 付録: 2026-12-04 に作った元のコード

メンションのレビューのとき (2026-12-04) に作って、取り下げたコードです。作業用の一時フォルダに残っていたので、記録としてここに置きます (2026-12-07)。**入れるときに使うのは、上の「コード」と「テスト」です。** この付録は使いません。

上のコード (作り直したもの) と、仕組みは同じです: 受け手を `AsyncLocal` で流れごとに持つ・1 つ前の受け手 (`Parent`) を指す・外した印 (`IsDisposed`) を見て呼ばない・登録した流れで外したら 1 つ前に戻す。違いは次の 3 つです。

| | 元のコード (この付録) | 作り直したコード (上) |
|---|---|---|
| 流れに受け手を入れる所 | `AddChecker` の中 | 受け手のコンストラクターの中 (どちらも同期の処理なので、動きは同じ) |
| 外した印 | ふつうのプロパティ | `volatile` のフィールド (別のスレッドから読んでも、外したことがすぐ見える) |
| テスト | 4 本 | 9 本 (元の 4 本が見る場面を含む) |

確かめたこと (2026-12-07): 元のコードを今のブランチ (78f0403) に当てて、元のテスト 4 本と、上のテスト 9 本を動かすと、13 本とも通りました。確かめた後に、当てたコードは外しました (feature/mention には入れていません)。

### 元のコード

`Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs` の差分です。

```diff
diff --git a/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs b/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
index be7e7bc..c8c04e8 100644
--- a/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
+++ b/Source/Codeer.LowCode.Blazor.Extras/Services/HttpService.cs
@@ -12,7 +12,10 @@ namespace Codeer.LowCode.Blazor.Extras.Services
         readonly HttpClient _http;
         readonly Codeer.LowCode.Blazor.RequestInterfaces.ILogger _logger;
         readonly LoadingService _loadingService;
-        readonly List<ErrorCheckerScope> _checkers = new List<ErrorCheckerScope>();
+        //エラーの受け手 (AddChecker)。登録した処理の流れ (その中で await した通信) にだけ効くように、流れごとに持つ。
+        //サービスに 1 つの一覧で持つと、応答を待たずに出した要求 (メンションの通知など) が受け手を登録している間、
+        //同じ画面で並行して走るほかの通信 (保存など) のエラーまで受け手に渡り、その通知が出なくなる
+        readonly AsyncLocal<ErrorCheckerScope?> _checkers = new();
 
         public HttpService(HttpClient http, LoadingService loadingService, Codeer.LowCode.Blazor.RequestInterfaces.ILogger logger)
         {
@@ -133,26 +136,46 @@ namespace Codeer.LowCode.Blazor.Extras.Services
 
         async Task Error(HttpStatusCode code, string message)
         {
-            if (_checkers.Any()) _checkers.ForEach(e => e.Error(code, message));
+            //この流れで登録されていて、まだ外されていない受け手 (登録した順)
+            var checkers = new List<ErrorCheckerScope>();
+            for (var e = _checkers.Value; e != null; e = e.Parent)
+            {
+                if (!e.IsDisposed) checkers.Insert(0, e);
+            }
+            if (checkers.Count > 0) checkers.ForEach(e => e.Error(code, message));
             else await _logger.Error(message);
         }
 
         public IDisposable AddChecker(Action<HttpStatusCode, string> check)
-            => new ErrorCheckerScope(check, _checkers);
+        {
+            var scope = new ErrorCheckerScope(check, _checkers);
+            _checkers.Value = scope;
+            return scope;
+        }
 
         class ErrorCheckerScope : IDisposable
         {
-            List<ErrorCheckerScope> _checkers;
-            Action<HttpStatusCode, string> _check;
+            readonly AsyncLocal<ErrorCheckerScope?> _current;
+            readonly Action<HttpStatusCode, string> _check;
 
-            public ErrorCheckerScope(Action<HttpStatusCode, string> check, List<ErrorCheckerScope> checkers)
+            public ErrorCheckerScope(Action<HttpStatusCode, string> check, AsyncLocal<ErrorCheckerScope?> current)
             {
                 _check = check;
-                _checkers = checkers;
-                _checkers.Add(this);
+                _current = current;
+                Parent = current.Value;
             }
 
-            public void Dispose() => _checkers.Remove(this);
+            /// <summary>この受け手を登録したときに、同じ流れで先に登録されていた受け手。</summary>
+            public ErrorCheckerScope? Parent { get; }
+
+            /// <summary>外した後は呼ばない (登録中に始まった別の流れには、外した受け手が残って見える)。</summary>
+            public bool IsDisposed { get; private set; }
+
+            public void Dispose()
+            {
+                IsDisposed = true;
+                if (_current.Value == this) _current.Value = Parent;
+            }
 
             public void Error(HttpStatusCode code, string message)
                 => _check(code, message);
```

### 元のテスト

`Source/Codeer.LowCode.Blazor.Extras.Test/Services/HttpServiceCheckerTest.cs` として置いていたものです。今のコードのまま動かすと、「応答を待たずに出した要求の受け手は_並行するほかの通信のエラーを受けない」が失敗します (問題の再現)。

```csharp
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using System.Net;

namespace Codeer.LowCode.Blazor.Extras.Test.Services
{
    /// <summary>
    /// HttpService のエラーの受け手 (AddChecker)。受け手は、登録した処理の流れの中の通信にだけ効く。
    /// 応答を待たずに出した要求 (メンションの通知など) が受け手を登録している間に、同じ画面のほかの通信が失敗しても、その通知は消えない。
    /// </summary>
    public class HttpServiceCheckerTest
    {
        //応答を返す時をテストが決める通信
        class PendingHandler : HttpMessageHandler
        {
            readonly Dictionary<string, TaskCompletionSource<HttpResponseMessage>> _pending = new();

            public TaskCompletionSource<HttpResponseMessage> Add(string path)
                => _pending[path] = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => _pending[request.RequestUri!.AbsolutePath].Task;
        }

        PendingHandler _handler = null!;
        ListLogger _logger = null!;
        HttpService _http = null!;

        [SetUp]
        public void SetUp()
        {
            _handler = new PendingHandler();
            _logger = new ListLogger();
            //loading: false で呼ぶので LoadingService は使わない
            _http = new HttpService(new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") }, null!, _logger);
        }

        [TearDown]
        public void TearDown() => _handler.Dispose();

        static HttpResponseMessage Failure() => new(HttpStatusCode.ServiceUnavailable);

        [Test]
        public async Task 受け手を登録した処理の通信のエラーは受け手に渡り_通知しない()
        {
            var errors = new List<HttpStatusCode>();
            _handler.Add("/a").SetResult(Failure());
            using (_http.AddChecker((code, _) => errors.Add(code)))
            {
                Assert.That(await _http.GetAsync("/a", loading: false), Is.Null);
            }
            Assert.That(errors, Is.EqualTo(new[] { HttpStatusCode.ServiceUnavailable }));
            Assert.That(_logger.ErrorList, Is.Empty);

            //受け手を外した後は通知する
            _handler.Add("/b").SetResult(Failure());
            Assert.That(await _http.GetAsync("/b", loading: false), Is.Null);
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(_logger.ErrorList.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task 重ねて登録した受け手はどちらも呼ばれる()
        {
            var outer = 0;
            var inner = 0;
            _handler.Add("/a").SetResult(Failure());
            using (_http.AddChecker((_, _) => outer++))
            using (_http.AddChecker((_, _) => inner++))
            {
                await _http.GetAsync("/a", loading: false);
            }
            Assert.That((outer, inner), Is.EqualTo((1, 1)));
            Assert.That(_logger.ErrorList, Is.Empty);
        }

        [Test]
        public async Task 応答を待たずに出した要求の受け手は_並行するほかの通信のエラーを受けない()
        {
            var quietErrors = 0;
            var slow = _handler.Add("/slow");
            var other = _handler.Add("/other");

            //応答を待たない要求 (失敗を画面に知らせない)。受け手を登録したまま、応答を待っている
            var quiet = QuietAsync();

            //その間に、同じ画面のほかの通信が失敗する。受け手を登録していないので、通知する
            var normal = _http.GetAsync("/other", loading: false);
            other.SetResult(Failure());
            Assert.That(await normal, Is.Null);
            Assert.That(_logger.ErrorList.Count, Is.EqualTo(1));
            Assert.That(quietErrors, Is.EqualTo(0));

            //待っていた要求の失敗は、自分の受け手に渡る (通知しない)
            slow.SetResult(Failure());
            await quiet;
            Assert.That(quietErrors, Is.EqualTo(1));
            Assert.That(_logger.ErrorList.Count, Is.EqualTo(1));

            async Task QuietAsync()
            {
                using var checker = _http.AddChecker((_, _) => quietErrors++);
                await _http.GetAsync("/slow", loading: false);
            }
        }

        [Test]
        public async Task 外した受け手は_その流れから始まった後の通信のエラーを受けない()
        {
            var errors = 0;
            Task<HttpResponseMessage?> later;
            var slow = _handler.Add("/slow");
            using (_http.AddChecker((_, _) => errors++))
            {
                //受け手を登録している間に始めた通信が、受け手を外した後で失敗する
                later = _http.GetAsync("/slow", loading: false);
            }
            slow.SetResult(Failure());
            Assert.That(await later, Is.Null);
            Assert.That(errors, Is.EqualTo(0));
            Assert.That(_logger.ErrorList.Count, Is.EqualTo(1));
        }
    }
}
```
