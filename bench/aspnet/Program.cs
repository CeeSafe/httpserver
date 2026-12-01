// ASP.NET Core minimal APIs on Kestrel: the routes of conform.py's contract and tools/elixir_bench.py's faults, as
// CeeSafe.Web's comparison server (its benchmarks/servers/kestrel at ce4b659, Web ADR 0015 §6) with TLS left out.
// HTTP/1.1 on 127.0.0.1:CW_PORT and h2c on CW_H2C_PORT (CW_PORT + 1 by default): Kestrel cannot serve both on one
// cleartext endpoint (with Http1AndHttp2 and no TLS it speaks HTTP/1.1 only), so h2c (prior knowledge) needs an
// endpoint whose protocol is Http2 alone. An exception in a handler is left to ASP.NET Core's defaults: in Production
// (no developer exception page) the response is 500 if it has not started, and the connection goes on.
using System.Diagnostics;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Server.Kestrel.Core;

static int Setting(string name, int fallback) =>
    int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v is > 0 and < 65536 ? v : fallback;

var port = Setting("CW_PORT", 8090);
var h2cPort = Setting("CW_H2C_PORT", port + 1);

static byte[] Alphabet(int count)
{
    var b = new byte[count];
    for (var i = 0; i < count; i++) b[i] = (byte)('a' + i % 26);
    return b;
}

var small = "hello, world\n"u8.ToArray();
var fourK = Alphabet(4096);
var sixtyFourK = Alphabet(65536);
var piece = Alphabet(16384);
const int EchoLimit = 1 << 20;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJson.Default));
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = EchoLimit;
    k.Listen(System.Net.IPAddress.Loopback, port, l => l.Protocols = HttpProtocols.Http1);
    k.Listen(System.Net.IPAddress.Loopback, h2cPort, l => l.Protocols = HttpProtocols.Http2);
});
var app = builder.Build();

app.MapGet("/small", () => Results.Bytes(small));
app.MapGet("/4k", () => Results.Bytes(fourK));
app.MapGet("/64k", () => Results.Bytes(sixtyFourK));
app.MapGet("/stream", async (HttpContext ctx) =>
{
    ctx.Response.StatusCode = 200;
    for (var i = 0; i < 64; i++) await ctx.Response.Body.WriteAsync(piece);
});
app.MapGet("/json", () => Results.Json(new Message("Hello, World!"), AppJson.Default.Message));
app.MapPost("/echo", async (HttpContext ctx) =>
{
    using var buffer = new MemoryStream(ctx.Request.ContentLength is long n and <= EchoLimit ? (int)n : 0);
    await ctx.Request.Body.CopyToAsync(buffer);
    ctx.Response.ContentLength = buffer.Length;
    await ctx.Response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
});

// The faults, as httpserver's handlers and Bandit's router have them: an index out of bounds (an
// IndexOutOfRangeException), and computing without waiting, for ms milliseconds (at most a minute) or without end.
int[] three = [1, 2, 3];
app.MapGet("/crash", (HttpContext ctx) => Results.Text(three[ctx.Request.Path.Value!.Length + 100].ToString()));
app.MapGet("/spin/{ms:long}", (long ms) =>
{
    var watch = Stopwatch.StartNew();
    var limit = Math.Clamp(ms, 0, 60_000);
    long n = 0;
    while (watch.ElapsedMilliseconds < limit) n = Volatile.Read(ref n) + 1;
    return Results.Text("spun");
});
app.MapGet("/spin", () =>
{
    long n = 0;
    while (true) n = Volatile.Read(ref n) + 1;
});

app.Run();

record Message(string message);

[JsonSerializable(typeof(Message))]
partial class AppJson : JsonSerializerContext;
