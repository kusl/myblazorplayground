using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Web.Bridge;
using Npgsql;

namespace MyBlazorPlayground.Web.Tests.Bridge;

public sealed class BridgeEndpointTests : IAsyncLifetime
{
    private const string Records = "/bridge/v1/app/records/records";
    private const string HiId = "8f434346648f6b96df89dda901c5176b10a6d83961dd3c1ac88b59b2dc327aa4";
    private readonly MemoryRelay _relay = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddOptions<SiteOptions>();
        builder.Services.AddBridge(builder.Configuration);
        builder.Services.AddSingleton<IBridgeRelay>(_relay);
        builder.Services.Configure<BridgeOptions>(options =>
        {
            options.MaxRequestBytes = 64 * 1024;
            options.MaxPushRecords = 5;
            options.MaxPullRecords = 3;
            options.DefaultPullRecords = 2;
            options.UploadBytesPerClient = 64 * 1024;
        });
        _app = builder.Build();
        _app.UseStatusCodePages("text/html", "<p>page</p>");
        _app.UseCors();
        _app.MapBridge();
        await _app.StartAsync(Token);
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private Task<HttpResponseMessage> PushAsync(params string[] texts) =>
        _client.PostAsJsonAsync(Records, new { records = texts.Select(Encode) }, Token);

    private async Task<JsonElement> GetAsync(string path) => await _client.GetFromJsonAsync<JsonElement>(path, Token);

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Token);

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, (await ReadAsync(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task DescribesItselfAndHidesClosedChannels()
    {
        var info = await GetAsync("/bridge/v1");
        Assert.Equal("opaque-record-bridge", info.GetProperty("protocol").GetString());
        Assert.Equal(1, info.GetProperty("version").GetInt32());
        Assert.Equal(5, info.GetProperty("limits").GetProperty("maxPushRecords").GetInt32());
        Assert.Equal("records", info.GetProperty("channels")[0].GetProperty("channel").GetString());
        _relay.Enabled = false;
        Assert.Equal(0, (await GetAsync("/bridge/v1")).GetProperty("channels").GetArrayLength());
        await AssertErrorAsync(await _client.GetAsync("/bridge/v1/app/records", Token), HttpStatusCode.NotFound, "unknown_channel");
        await AssertErrorAsync(await _client.GetAsync(Records, Token), HttpStatusCode.NotFound, "unknown_channel");
        await AssertErrorAsync(await PushAsync("hi"), HttpStatusCode.NotFound, "unknown_channel");
    }

    [Fact]
    public async Task PushedRecordsComeBackInOrderPageByPage()
    {
        var push = await ReadAsync(await PushAsync("hi", "b", "hi", "c"));
        Assert.Equal(["stored", "stored", "known", "stored"], push.GetProperty("results").EnumerateArray().Select(item => item.GetProperty("status").GetString()));
        Assert.Equal(HiId, push.GetProperty("results")[0].GetProperty("id").GetString());

        var first = await GetAsync(Records);
        Assert.False(first.GetProperty("reset").GetBoolean());
        Assert.True(first.GetProperty("more").GetBoolean());
        Assert.Equal([Encode("hi"), Encode("b")], first.GetProperty("records").EnumerateArray().Select(item => item.GetProperty("data").GetString()));

        var second = await GetAsync($"{Records}?after={first.GetProperty("cursor").GetString()}");
        Assert.False(second.GetProperty("more").GetBoolean());
        Assert.Equal(Encode("c"), Assert.Single(second.GetProperty("records").EnumerateArray()).GetProperty("data").GetString());

        var third = await GetAsync($"{Records}?after={second.GetProperty("cursor").GetString()}");
        Assert.Equal(0, third.GetProperty("records").GetArrayLength());
        Assert.Equal(second.GetProperty("cursor").GetString(), third.GetProperty("cursor").GetString());
        Assert.Equal(third.GetProperty("cursor").GetString(), (await GetAsync("/bridge/v1/app/records")).GetProperty("cursor").GetString());
        Assert.Equal(3, (await GetAsync($"{Records}?limit=1000")).GetProperty("records").GetArrayLength());
    }

    [Fact]
    public async Task CursorsFromAnotherLifeStartOver()
    {
        await PushAsync("hi");
        var cursor = (await GetAsync(Records)).GetProperty("cursor").GetString();
        foreach (var stale in new[] { "garbage", cursor![..^1] + "9" })
        {
            var page = await GetAsync($"{Records}?after={stale}");
            Assert.True(page.GetProperty("reset").GetBoolean());
            Assert.Equal(1, page.GetProperty("records").GetArrayLength());
        }

        _relay.Epoch = Guid.NewGuid();
        var restarted = await GetAsync($"{Records}?after={cursor}");
        Assert.True(restarted.GetProperty("reset").GetBoolean());
        Assert.Equal(_relay.Epoch, restarted.GetProperty("epoch").GetGuid());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"records\":null}")]
    [InlineData("{\"records\":[null]}")]
    [InlineData("{\"records\":[1]}")]
    [InlineData("{\"records\":[\"aGk\"]}")]
    [InlineData("{\"records\":[\"--__\"]}")]
    public async Task MalformedPushesAreRefusedAsJson(string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        await AssertErrorAsync(await _client.PostAsync(Records, content, Token), HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task LimitsAreEnforced()
    {
        await AssertErrorAsync(await PushAsync("1", "2", "3", "4", "5", "6"), HttpStatusCode.RequestEntityTooLarge, "too_many_records");
        await AssertErrorAsync(await PushAsync(new string('x', 70 * 1024)), HttpStatusCode.RequestEntityTooLarge, "request_too_large");
        await AssertErrorAsync(await _client.GetAsync(Records + "?limit=0", Token), HttpStatusCode.BadRequest, "invalid_request");
        await AssertErrorAsync(await _client.GetAsync(Records + "?limit=x", Token), HttpStatusCode.BadRequest, "invalid_request");

        Assert.Equal(HttpStatusCode.OK, (await PushAsync(new string('x', 40 * 1024))).StatusCode);
        var refused = await PushAsync(new string('y', 40 * 1024));
        await AssertErrorAsync(refused, HttpStatusCode.TooManyRequests, "upload_budget");
        Assert.NotNull(refused.Headers.RetryAfter);
    }

    [Fact]
    public async Task OneRecordIsServedAsRawBytes()
    {
        await PushAsync("hi");
        var response = await _client.GetAsync($"{Records}/{HiId}", Token);
        Assert.Equal("hi", await response.Content.ReadAsStringAsync(Token));
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        using var head = new HttpRequestMessage(HttpMethod.Head, $"{Records}/{HiId}");
        Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(head, Token)).StatusCode);
        await AssertErrorAsync(await _client.GetAsync($"{Records}/{new string('0', 64)}", Token), HttpStatusCode.NotFound, "unknown_record");
        await AssertErrorAsync(await _client.GetAsync($"{Records}/{HiId.ToUpperInvariant()}", Token), HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task ErrorsAreNeverHtml()
    {
        await AssertErrorAsync(await _client.GetAsync("/bridge/v1/nope", Token), HttpStatusCode.NotFound, "not_found");
        await AssertErrorAsync(await _client.GetAsync("/bridge/v1/App/records", Token), HttpStatusCode.NotFound, "unknown_channel");
        await AssertErrorAsync(await _client.DeleteAsync(Records, Token), HttpStatusCode.NotFound, "not_found");
        _relay.Failure = new NpgsqlException("down");
        var down = await _client.GetAsync("/bridge/v1", Token);
        await AssertErrorAsync(down, HttpStatusCode.ServiceUnavailable, "unavailable");
        Assert.NotNull(down.Headers.RetryAfter);
    }

    [Fact]
    public async Task BrowsersOnOtherOriginsMayPush()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, Records);
        preflight.Headers.Add("Origin", "https://elsewhere.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
        var response = await _client.SendAsync(preflight, Token);
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public void TheOpenApiDescriptionListsExactlyTheMappedEndpoints()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(BridgeFile("openapi.json")));
        var described = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Where(member => member.Name != "parameters")
                .Select(member => $"{member.Name.ToUpperInvariant()} {path.Name}"));
        var mapped = ((IEndpointRouteBuilder)_app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is not null)
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} /{endpoint.RoutePattern.RawText!.Trim('/')}"));
        Assert.Equal(described.Order(StringComparer.Ordinal), mapped.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheTestVectorsHold()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(BridgeFile("vectors.json")));
        foreach (var vector in document.RootElement.GetProperty("records").EnumerateArray())
        {
            var data = vector.GetProperty("data").GetString();
            Assert.Equal(Convert.FromHexString(vector.GetProperty("hex").GetString()!), Convert.FromBase64String(data!));
            var result = await ReadAsync(await _client.PostAsJsonAsync(Records, new { records = new[] { data } }, Token));
            var id = vector.GetProperty("id").GetString();
            Assert.Equal(id, result.GetProperty("results")[0].GetProperty("id").GetString());
            Assert.Equal(Convert.FromBase64String(data!), await _client.GetByteArrayAsync($"{Records}/{id}", Token));
        }

        foreach (var vector in document.RootElement.GetProperty("invalidData").EnumerateArray())
        {
            await AssertErrorAsync(await _client.PostAsJsonAsync(Records, new { records = new[] { vector.GetProperty("data").GetString() } }, Token), HttpStatusCode.BadRequest, "invalid_request");
        }

        foreach (var id in document.RootElement.GetProperty("invalidIds").EnumerateArray().Select(id => id.GetString()!).Where(id => id.Length > 0))
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"{Records}/{id}", Token)).StatusCode);
        }
    }

    private static string BridgeFile(string name) => Path.Combine(AppContext.BaseDirectory, "bridge", name);
}
