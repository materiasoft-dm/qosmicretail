using Mercurius.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Mercurius.Tests.Logging
{
    /// <summary>Which requests are worth a log line, how serious each is, and that a refusal says why.</summary>
    public class RequestLogTests
    {
        private sealed class Lines : ILogger<RequestLogMiddleware>
        {
            public List<(LogLevel Level, string Message)> Written { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => Written.Add((level, format(state, error)));
        }

        private static async Task<List<(LogLevel Level, string Message)>> RequestAsync(string method, string path, Action<HttpContext> answer)
        {
            var lines = new Lines();
            var http = new DefaultHttpContext { Request = { Method = method, Path = path } };
            await new RequestLogMiddleware(context => { answer(context); return Task.CompletedTask; }, lines).InvokeAsync(http);
            return lines.Written;
        }

        [Theory]
        [InlineData("GET", "/api/products", 200, LogLevel.Debug)]
        [InlineData("POST", "/api/sales", 200, LogLevel.Information)]
        [InlineData("DELETE", "/api/purchase-orders/5", 200, LogLevel.Information)]
        [InlineData("GET", "/api/account/me", 401, LogLevel.Information)] // how a page finds out that it is signed out
        [InlineData("POST", "/api/sales", 409, LogLevel.Warning)]
        [InlineData("POST", "/account/login", 429, LogLevel.Warning)]
        [InlineData("GET", "/api/invoice-list/5", 500, LogLevel.Error)]
        [InlineData("GET", "/products", 500, LogLevel.Error)]
        public async Task ALineForWhatMatters(string method, string path, int status, LogLevel expected)
        {
            var line = Assert.Single(await RequestAsync(method, path, http => http.Response.StatusCode = status));
            Assert.Equal(expected, line.Level);
            Assert.StartsWith($"{method} {path} answered {status} in ", line.Message);
        }

        [Fact]
        public async Task StrangersGuessingAddresses_DontFillTheLog() =>
            Assert.Empty(await RequestAsync("GET", "/wp-login.php", http => http.Response.StatusCode = 404));

        [Fact]
        public async Task ARequestSomeoneElseLogged_IsNotLoggedTwice() =>
            Assert.Empty(await RequestAsync("POST", "/api/sales", http => { http.Response.StatusCode = 500; RequestLogMiddleware.AlreadyLogged(http); }));

        [Fact]
        public async Task ARefusal_SaysWhatThePersonWasTold()
        {
            static void Answer(HttpContext http, ObjectResult result)
            {
                http.Response.StatusCode = result.StatusCode!.Value;
                new RequestLogMiddleware.RefusalReasons().OnResultExecuting(new ResultExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], result, new object()));
            }
            var refused = Assert.Single(await RequestAsync("POST", "/api/purchase-orders", http => Answer(http, new BadRequestObjectResult(new { error = "Choose a supplier." }))));
            Assert.EndsWith("ms: {\"error\":\"Choose a supplier.\"}", refused.Message);

            // What was answered to a request that worked is nobody's business here.
            var saved = Assert.Single(await RequestAsync("POST", "/api/customers", http => Answer(http, new OkObjectResult(new { name = "Juan" }))));
            Assert.DoesNotContain("Juan", saved.Message);
        }
    }
}
