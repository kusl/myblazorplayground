using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Domain.Bridge;
using Npgsql;

namespace MyBlazorPlayground.Web.Bridge;

internal static class BridgeEndpoints
{
    public const string CorsPolicy = "bridge";
    private const int UploadRetrySeconds = 600;
    private const int UnavailableRetrySeconds = 30;

    public static IEndpointRouteBuilder MapBridge(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<BridgeOptions>>().Value;
        var group = endpoints.MapGroup(BridgeContract.Root)
            .RequireCors(CorsPolicy)
            .DisableAntiforgery()
            .WithMetadata(new SkipStatusCodePagesAttribute())
            .AddEndpointFilter(GuardAsync);
        group.MapGet("", InfoAsync);
        group.MapGet("/{app}/{channel}", ChannelAsync);
        group.MapGet("/{app}/{channel}/records", PullAsync);
        group.MapPost("/{app}/{channel}/records", PushAsync).WithMetadata(new RequestSizeLimitAttribute(options.MaxRequestBytes));
        group.MapMethods("/{app}/{channel}/records/{id}", [HttpMethods.Get, HttpMethods.Head], RecordAsync);
        group.MapFallback("/{**path}", () => Error(StatusCodes.Status404NotFound, "not_found", "There is nothing at this address. Read " + BridgeContract.GuidePath + "."));
        return endpoints;
    }

    private static async ValueTask<object?> GuardAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var response = invocation.HttpContext.Response;
        response.Headers.CacheControl = "no-store";
        try
        {
            return await next(invocation);
        }
        catch (NpgsqlException exception) when (exception.IsTransient || exception is not PostgresException)
        {
            response.Headers.RetryAfter = Seconds(UnavailableRetrySeconds);
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable", "The database is not reachable. Try again later.");
        }
    }

    private static async Task<IResult> InfoAsync(IBridgeRelay relay, IOptions<BridgeOptions> options, IOptions<SiteOptions> site, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var channels = await relay.ListAsync(cancellationToken);
        return Json(new BridgeInfo(
            BridgeContract.Protocol,
            BridgeContract.Version,
            site.Value.Name,
            site.Value.SourceUrl,
            BridgeContract.GuidePath,
            BridgeContract.OpenApiPath,
            new BridgeLimits(limits.MaxRequestBytes, limits.MaxPushRecords, limits.MaxPullRecords, limits.DefaultPullRecords, limits.MaxPullBytes, limits.UploadBytesPerClient, limits.UploadBytesPerClientPerHour),
            channels.Where(channel => channel.Enabled).Select(BridgeContract.Describe).ToList()));
    }

    private static async Task<IResult> ChannelAsync(string app, string channel, IBridgeRelay relay, CancellationToken cancellationToken) =>
        await FindAsync(relay, app, channel, cancellationToken) is { } found ? Json(BridgeContract.Describe(found)) : UnknownChannel();

    private static async Task<IResult> PullAsync(string app, string channel, string? after, string? limit, IBridgeRelay relay, IOptions<BridgeOptions> options, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var count = limits.DefaultPullRecords;
        if (!string.IsNullOrEmpty(limit)
            && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "limit is a positive whole number.");
        }

        if (await FindAsync(relay, app, channel, cancellationToken) is not { } found)
        {
            return UnknownChannel();
        }

        var given = !string.IsNullOrEmpty(after);
        var valid = BridgeCursor.TryParse(after, out var cursor) && cursor.Epoch == found.Epoch && cursor.Seq <= found.LastSeq;
        var start = valid ? cursor.Seq : 0;
        var records = await relay.ReadAsync(found.Id, start, Math.Min(count, limits.MaxPullRecords), limits.MaxPullBytes, cancellationToken);
        var end = records.Count == 0 ? found.LastSeq : records[^1].Seq;
        return Json(new BridgePage(
            found.Epoch,
            given && !valid,
            records.Select(record => new BridgePageRecord(BridgeRules.FormatId(record.Id), record.Data)).ToList(),
            new BridgeCursor(found.Epoch, end).ToString(),
            end < found.LastSeq));
    }

    private static async Task<IResult> PushAsync(string app, string channel, HttpContext context, IBridgeRelay relay, BridgeUploads uploads, IOptions<BridgeOptions> options)
    {
        var limits = options.Value;
        BridgePushRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<BridgePushRequest>(context.Request.Body, BridgeContract.Json, context.RequestAborted);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "request_too_large", $"A request is at most {limits.MaxRequestBytes} bytes. Send fewer records at a time.");
        }
        catch (JsonException)
        {
            return InvalidPush();
        }

        if (request?.Records is not { } records || records.Any(record => record is null))
        {
            return InvalidPush();
        }

        if (records.Count > limits.MaxPushRecords)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "too_many_records", $"A push holds at most {limits.MaxPushRecords} records.");
        }

        if (await FindAsync(relay, app, channel, context.RequestAborted) is not { } found)
        {
            return UnknownChannel();
        }

        if (!uploads.TryTake(ClientAddress.Key(context.Connection.RemoteIpAddress), records.Sum(record => (long)record!.Length)))
        {
            context.Response.Headers.RetryAfter = Seconds(UploadRetrySeconds);
            return Error(StatusCodes.Status429TooManyRequests, "upload_budget", "Your network address has uploaded a lot lately. Try again later.");
        }

        var data = records.Select(record => record!).ToList();
        if (await relay.PushAsync(found.Id, data, context.RequestAborted) is not { } result)
        {
            return UnknownChannel();
        }

        return Json(new BridgePushResponse(
            result.Epoch,
            data.Select((record, index) => new BridgePushItem(BridgeRules.FormatId(BridgeRules.IdOf(record)), BridgeContract.Status(result.Outcomes[index]))).ToList()));
    }

    private static async Task<IResult> RecordAsync(string app, string channel, string id, HttpContext context, IBridgeRelay relay)
    {
        if (!BridgeRules.TryParseId(id, out var key))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "A record id is 64 lowercase hexadecimal digits.");
        }

        if (await FindAsync(relay, app, channel, context.RequestAborted) is not { } found)
        {
            return UnknownChannel();
        }

        if (await relay.OpenAsync(found.Id, key, context.RequestAborted) is not { } data)
        {
            return Error(StatusCodes.Status404NotFound, "unknown_record", "This channel does not hold that record.");
        }

        context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = id + ".bin" }.ToString();
        return Results.Bytes(data, "application/octet-stream");
    }

    private static async Task<BridgeChannel?> FindAsync(IBridgeRelay relay, string app, string channel, CancellationToken cancellationToken) =>
        BridgeRules.IsName(app) && BridgeRules.IsName(channel)
        && await relay.FindAsync(app, channel, cancellationToken) is { Enabled: true } found
            ? found
            : null;

    private static string Seconds(int seconds) => seconds.ToString(CultureInfo.InvariantCulture);

    private static IResult Json<T>(T value) => Results.Json(value, BridgeContract.Json);

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new BridgeError(code, message), BridgeContract.Json, statusCode: status);

    private static IResult InvalidPush() =>
        Error(StatusCodes.Status400BadRequest, "invalid_request", "Send {\"records\":[\"<base64>\", …]} with standard, padded base64.");

    private static IResult UnknownChannel() =>
        Error(StatusCodes.Status404NotFound, "unknown_channel", "This server has no such channel, or it is turned off. GET " + BridgeContract.Root + " lists the channels.");
}
