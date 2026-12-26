using System.Text;
using MyBlazorPlayground.Data.Bridge;
using MyBlazorPlayground.Domain.Bridge;

namespace MyBlazorPlayground.Data.Tests;

public sealed class BridgeStoreTests
{
    private const int Overhead = BridgeRules.RecordOverheadBytes;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(BridgeRecord record) => Encoding.UTF8.GetString(record.Data);

    private static async Task<BridgeChannel> OpenAsync(TestDatabase test, BridgeStore store, int maxRecordBytes = 1024, long capacityBytes = 1024 * 1024)
    {
        var actor = await test.PersonAsync("admin");
        Assert.True(await store.CreateAsync(new BridgeChannelEdit("app", "records", "", maxRecordBytes, capacityBytes), TestDatabase.Audit(actor)));
        return (await store.FindAsync("app", "records"))!;
    }

    [Fact]
    public async Task MeshNotesChannelsAreOpenFromTheStart()
    {
        await using var test = await TestDatabase.CreateAsync();
        var channels = await new BridgeStore(test.Database).ListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["mesh-notes/previews", "mesh-notes/records"], channels.Select(channel => channel.Path));
        Assert.All(channels, channel => Assert.Null(BridgeRules.Validate(channel.App, channel.Name, channel.Description, channel.MaxRecordBytes, channel.CapacityBytes)));
        Assert.NotEqual(channels[0].Epoch, channels[1].Epoch);
    }

    [Fact]
    public async Task PushReportsEachRecordAndKeepsCounters()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store);
        var first = await store.PushAsync(channel.Id, [Bytes("one"), Bytes("two"), Bytes("one"), [], new byte[1025]], token);
        Assert.Equal([BridgePushOutcome.Stored, BridgePushOutcome.Stored, BridgePushOutcome.Known, BridgePushOutcome.Empty, BridgePushOutcome.TooLarge], first!.Outcomes);
        Assert.Equal(channel.Epoch, first.Epoch);
        var second = await store.PushAsync(channel.Id, [Bytes("two"), Bytes("three")], token);
        Assert.Equal([BridgePushOutcome.Known, BridgePushOutcome.Stored], second!.Outcomes);

        var records = await store.ReadAsync(channel.Id, 0, 10, 1024, token);
        Assert.Equal([1L, 2L, 3L], records.Select(record => record.Seq));
        Assert.Equal(["one", "two", "three"], records.Select(Text));
        Assert.All(records, record => Assert.Equal(BridgeRules.IdOf(record.Data), record.Id));

        var after = (await store.FindAsync("app", "records", token))!;
        Assert.Equal((3L, 3L, 11L + (3 * Overhead)), (after.LastSeq, after.RecordCount, after.UsedBytes));
        Assert.Null(await store.PushAsync(Guid.NewGuid(), [Bytes("x")], token));
        Assert.Empty((await store.PushAsync(channel.Id, [], token))!.Outcomes);
    }

    [Fact]
    public async Task PagesAreLimitedByCountAndBytesButNeverStall()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store);
        await store.PushAsync(channel.Id, [new byte[600], new byte[500], new byte[400]], token);
        Assert.Equal([1L, 2L], (await store.ReadAsync(channel.Id, 0, 2, 10_000, token)).Select(record => record.Seq));
        Assert.Equal([1L, 2L], (await store.ReadAsync(channel.Id, 0, 10, 1100, token)).Select(record => record.Seq));
        Assert.Equal([1L], (await store.ReadAsync(channel.Id, 0, 10, 100, token)).Select(record => record.Seq));
        Assert.Equal([3L], (await store.ReadAsync(channel.Id, 2, 10, 10_000, token)).Select(record => record.Seq));
        Assert.Empty(await store.ReadAsync(channel.Id, 3, 10, 10_000, token));
    }

    [Fact]
    public async Task AFullChannelDropsItsOldestRecords()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store, 1024, 3 * (100 + Overhead));
        static byte[] Filled(byte value) => Enumerable.Repeat(value, 100).ToArray();
        await store.PushAsync(channel.Id, [Filled(1), Filled(2), Filled(3)], token);
        await store.PushAsync(channel.Id, [Filled(4)], token);
        Assert.Equal([2L, 3L, 4L], (await store.ReadAsync(channel.Id, 0, 10, 10_000, token)).Select(record => record.Seq));
        await store.PushAsync(channel.Id, [new byte[1000]], token);
        var after = (await store.FindAsync("app", "records", token))!;
        Assert.Equal((5L, 0L, 0L), (after.LastSeq, after.RecordCount, after.UsedBytes));
    }

    [Fact]
    public async Task ConcurrentPushesNeverHideARecordFromAReader()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store);
        var writers = Enumerable.Range(0, 8).Select(writer => Task.Run(async () =>
        {
            for (var i = 0; i < 25; i++)
            {
                await store.PushAsync(channel.Id, [Bytes($"{writer}:{i}"), Bytes($"shared:{i}")], token);
            }
        }, token)).ToArray();
        var seen = new List<string>();
        var cursor = 0L;
        async Task DrainAsync()
        {
            foreach (var record in await store.ReadAsync(channel.Id, cursor, 7, 10_000, token))
            {
                Assert.True(record.Seq > cursor);
                cursor = record.Seq;
                seen.Add(Text(record));
            }
        }

        while (!writers.All(writer => writer.IsCompleted))
        {
            await DrainAsync();
        }

        await Task.WhenAll(writers);
        long last;
        do
        {
            last = cursor;
            await DrainAsync();
        }
        while (cursor != last);

        Assert.Equal(225, seen.Count);
        Assert.Equal(225, seen.Distinct().Count());
        var after = (await store.FindAsync("app", "records", token))!;
        Assert.Equal((225L, 225L), (after.LastSeq, after.RecordCount));
        Assert.Equal(await test.ScalarAsync<long>("SELECT sum(size + 256)::bigint FROM bridge_record"), after.UsedBytes);
    }

    [Fact]
    public async Task RemovedRecordsStayOutUntilAllowedAgain()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store);
        var actor = await test.PersonAsync("moderator", administrator: true);
        var id = BridgeRules.IdOf(Bytes("bad"));
        await store.PushAsync(channel.Id, [Bytes("good"), Bytes("bad")], token);
        Assert.Equal(Bytes("bad"), await store.OpenAsync(channel.Id, id, token));

        Assert.True(await store.RemoveAsync(channel.Id, id, actor, TestDatabase.Audit(actor, "removed"), token));
        Assert.False(await store.RemoveAsync(channel.Id, id, actor, TestDatabase.Audit(actor, "removed"), token));
        Assert.Null(await store.OpenAsync(channel.Id, id, token));
        Assert.Equal([BridgePushOutcome.Removed], (await store.PushAsync(channel.Id, [Bytes("bad")], token))!.Outcomes);
        Assert.Equal(id, Assert.Single(await store.RemovalsAsync(channel.Id, 10, token)).Id);
        var after = (await store.FindAsync("app", "records", token))!;
        Assert.Equal((1L, 4L + Overhead), (after.RecordCount, after.UsedBytes));
        Assert.Equal(1, await test.ScalarAsync<long>("SELECT count(*) FROM audit_event WHERE action = 'removed'"));

        Assert.True(await store.AllowAsync(channel.Id, id, TestDatabase.Audit(actor), token));
        Assert.Equal([BridgePushOutcome.Stored], (await store.PushAsync(channel.Id, [Bytes("bad")], token))!.Outcomes);
        Assert.Equal([3L, 1L], (await store.RecentAsync(channel.Id, null, 10, token)).Select(record => record.Seq));
    }

    [Fact]
    public async Task ChannelsCanBeChangedEmptiedTurnedOffAndDeleted()
    {
        var token = TestContext.Current.CancellationToken;
        await using var test = await TestDatabase.CreateAsync();
        var store = new BridgeStore(test.Database);
        var channel = await OpenAsync(test, store);
        var actor = await test.PersonAsync("moderator", administrator: true);
        var audit = TestDatabase.Audit(actor);
        Assert.False(await store.CreateAsync(new BridgeChannelEdit("app", "records", "", 1024, 4096), audit, token));
        await store.PushAsync(channel.Id, [new byte[700], new byte[701], new byte[702]], token);

        Assert.True(await store.UpdateAsync(channel.Id, new BridgeChannelEdit("app", "records", "smaller", 1024, 2000), audit, token));
        Assert.Equal([2L, 3L], (await store.ReadAsync(channel.Id, 0, 10, 10_000, token)).Select(record => record.Seq));

        Assert.True(await store.EmptyAsync(channel.Id, audit, token));
        var empty = (await store.FindAsync("app", "records", token))!;
        Assert.Equal((channel.Epoch, 3L, 0L, 0L), (empty.Epoch, empty.LastSeq, empty.RecordCount, empty.UsedBytes));

        Assert.False(await store.DeleteAsync(channel.Id, audit, token));
        Assert.True(await store.SetEnabledAsync(channel.Id, false, audit, token));
        Assert.False(await store.SetEnabledAsync(channel.Id, false, audit, token));
        Assert.Null(await store.PushAsync(channel.Id, [Bytes("x")], token));
        Assert.True(await store.DeleteAsync(channel.Id, audit, token));
        Assert.Null(await store.FindAsync("app", "records", token));
    }
}
