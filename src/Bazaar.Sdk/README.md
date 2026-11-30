# Bazaar.Sdk

A thin typed .NET client for the Bazaar wire protocol (docs/design/95-bazaar-sdk.md, PROPOSED). It connects to a Bazaar server, authenticates, lists and reads GCs, posts messages, subscribes to streams and hands you server events. It depends on `Bazaar.Contracts` only and targets `net10.0` and `net11.0`.

Licence: AGPL-3.0-only.

```csharp
using Bazaar.Sdk;

var options = new BazaarClientOptions
{
    DeviceId = "my-tool-1",          // keep it stable between runs
    ClientBuild = "my-tool 1.0.0",
    Credential = Environment.GetEnvironmentVariable("BAZAAR_TOKEN"),
};

await using var client = await BazaarClient.ConnectAsync(new Uri("wss://bazaar.example/wire"), options);

var gcs = await client.ListGcsAsync();
var gc = gcs.Items[0].GcId;

await client.SubscribeToGcAsync(gc);
await client.SendMessageAsync(gc, "hello from the SDK");

await foreach (var evt in client.Events)
{
    if (evt.AsGcMessage() is { } message) Console.WriteLine(message.Text);
}
```

## What it does

- Runs `hello` and `welcome` and exposes the `Welcome` (limits, capabilities, principal).
- Matches answers to requests by id. A server error becomes `BazaarRequestException`; a closed connection becomes `BazaarConnectionException` with the close code; no shared protocol version becomes `BazaarUpgradeRequiredException`.
- Pings at the server's interval and ends the connection after the server's silence limit.
- Typed methods for GC list, send, edit, history, read, subscribe and unsubscribe. `RequestAsync` and `SendAsync` take any other registered wire payload.

## What it leaves to you

No reconnect, cursors or replay bookkeeping. Keep the last `n` and `ev` you applied, and call `SubscribeAsync` with them after a drop. Other transports and codecs plug in through `ISdkTransport` and `IWireCodec` (doc 90).

## Testing against a fake server

`BazaarClient.ConnectAsync(ISdkTransport, options)` takes any transport. The SDK's own tests use an in-memory transport that plays the server side.
