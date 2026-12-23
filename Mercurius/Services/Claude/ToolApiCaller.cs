using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;

namespace Mercurius.Services.Claude
{
    /// <summary>
    /// Runs one of this app's own API requests inside the process, as the API key's user, through the same pipeline a
    /// browser's request takes. So a tool can't do anything its user couldn't do on screen: permissions, validation,
    /// tenant isolation, stock rules and the audit trail are the API's own.
    /// </summary>
    public sealed class ToolApiCaller
    {
        private readonly IServiceScopeFactory _scopes;
        // Set once at startup (UseClaudeToolCalls).
        internal RequestDelegate? Pipeline { get; set; }

        public ToolApiCaller(IServiceScopeFactory scopes) => _scopes = scopes;

        public sealed record Answer(int StatusCode, JsonNode? Body)
        {
            public bool Ok => StatusCode is >= 200 and < 300;
        }

        public Task<Answer> SendAsync(HttpContext outer, string method, string path, string query, JsonObject? body, CancellationToken ct)
        {
            var pipeline = Pipeline ?? throw new InvalidOperationException("UseClaudeToolCalls hasn't run.");
            var call = new ApiKeyCall(outer.User, outer.User.FindFirst(ApiKeyAuthenticationHandler.KeyNameClaim)?.Value ?? "Claude");
            var request = outer.Request;
            var (scheme, host, ip, agent) = (request.Scheme, request.Host, outer.Connection.RemoteIpAddress, request.Headers.UserAgent.ToString());
            var forwardedFor = request.Headers["X-Forwarded-For"].ToString();

            // Without this request's ambient context: IHttpContextAccessor is an AsyncLocal, and giving it the inner
            // context would otherwise clear the outer one for the code that is waiting for this answer.
            using (ExecutionContext.SuppressFlow())
            {
                return Task.Run(RunAsync, ct);
            }

            async Task<Answer> RunAsync()
            {
                await using var scope = _scopes.CreateAsyncScope();
                using var output = new MemoryStream();
                var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = ct };
                context.Features.Set(call);
                context.Connection.RemoteIpAddress = ip;
                context.Request.Method = method;
                context.Request.Scheme = scheme;
                context.Request.Host = host;
                context.Request.Path = path;
                context.Request.QueryString = new QueryString(query);
                context.Request.Headers.UserAgent = agent;
                context.Request.Headers.Accept = "application/json";
                if (forwardedFor.Length > 0) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
                if (body != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
                    context.Request.Body = new MemoryStream(bytes);
                    context.Request.ContentType = "application/json";
                    context.Request.ContentLength = bytes.Length;
                }
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(body != null));
                context.Response.Body = output;

                var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
                accessor.HttpContext = context;
                try
                {
                    await pipeline(context);
                    await context.Response.CompleteAsync();
                }
                finally
                {
                    accessor.HttpContext = null;
                }

                JsonNode? json = null;
                if (output.Length > 0)
                {
                    try { json = JsonNode.Parse(output.ToArray()); }
                    catch (System.Text.Json.JsonException) { json = Encoding.UTF8.GetString(output.ToArray()); }
                }
                return new Answer(context.Response.StatusCode, json);
            }
        }

        private sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
    }
}
