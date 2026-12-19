using System.Net;
using System.Text;
using System.Text.Json;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// A stand-in for the Anthropic Messages API (POST /v1/messages), so the Claude receipt reader can be
/// tested without a real key. A test sets <see cref="Reply"/> (given the request body, return the JSON
/// text Claude would write) and can inspect <see cref="LastRequest"/>. The app is pointed here with
/// Anthropic__BaseUrl.
/// </summary>
public sealed class FakeAnthropicServer : IDisposable
{
    public const string ApiKey = "e2e-anthropic-key";
    private readonly HttpListener _listener = new();
    public string BaseUrl { get; }
    public Func<string, string> Reply { get; set; } = _ => "{\"lines\":[]}";
    public string? LastRequest { get; private set; }
    public string? LastApiKey { get; private set; }
    public string LastHeaders { get; private set; } = "";
    public string? LastPath { get; private set; }

    public FakeAnthropicServer()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        BaseUrl = $"http://localhost:{port}";
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            try
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                LastRequest = body;
                LastHeaders = string.Join(", ", ctx.Request.Headers.AllKeys);
                LastApiKey = ctx.Request.Headers["x-api-key"]
                    ?? ctx.Request.Headers["Authorization"]?.Replace("Bearer ", "");
                LastPath = ctx.Request.Url?.AbsolutePath;
                var text = Reply(body);
                // Also stands in for NVIDIA NIM's OpenAI-style chat completions (Nvidia:BaseUrl = BaseUrl + "/v1").
                var json = LastPath?.EndsWith("/chat/completions") == true
                    ? JsonSerializer.Serialize(new
                    {
                        id = "chatcmpl-e2e",
                        @object = "chat.completion",
                        choices = new object[] { new { index = 0, message = new { role = "assistant", content = text }, finish_reason = "stop" } },
                    })
                    : JsonSerializer.Serialize(new
                {
                    id = "msg_e2e",
                    type = "message",
                    role = "assistant",
                    model = "claude-haiku-5-5",
                    content = new object[] { new { type = "text", text } },
                    stop_reason = "end_turn",
                    stop_sequence = (string?)null,
                    usage = new { input_tokens = 100, output_tokens = 50 }
                });
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
            }
            catch (Exception ex)
            {
                ctx.Response.StatusCode = 500;
                var bytes = Encoding.UTF8.GetBytes(ex.Message);
                await ctx.Response.OutputStream.WriteAsync(bytes);
            }
            finally
            {
                ctx.Response.Close();
            }
        }
    }

    public void Dispose()
    {
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
