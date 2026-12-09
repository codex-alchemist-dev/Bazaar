# Property test gaps

`Bazaar.Wire.Property.Tests` runs the seeded GC sequence and splice properties (doc 34 L7, work package 10) through the real log writer, stream source,
NOTIFY listener, dispatcher and subscription engine on PostgreSQL. The in-memory versions stay in `Bazaar.Server.Tests/Gc/Property`.

| # | Gap | Stand-in used | Needed from |
|---|---|---|---|
| 1 | In the cloud container, database calls sometimes fail with an Npgsql protocol error under concurrency (see `Bazaar.Server.Recovery.Tests/GAPS.md` row 2). | The tests retry idempotent calls (appends and edits carry client message ids; reads change nothing) on `NpgsqlException`, `IOException` and `InvalidOperationException`, up to 5 times. A subscriber told `lagged` resubscribes from its cursor, which is the documented recovery (doc 02). | Data layer thread |
| 2 | The property runs use the plaintext body codec and one owner principal, so per-person sealed bodies, membership filtering and the viewer filter are not part of the real-database runs. The in-memory simulation covers the viewer filter. | `PlaintextGcBodyCodec`, an owner subscriber. | GC thread |
| 3 | The wire hop (WebSocket framing, the client's own cursor store) is not in the loop: the subscription engine is driven in process with a collecting outbound. The kill rig covers a real client reconnecting. | `CollectingOutbound`. | Wire thread |
| 4 | The per-PR set is small (4 regression seeds plus 6). The large run is `BAZAAR_PROPERTY_SWEEP=<count>` (for example 500) and is not scheduled anywhere: CI is off and the nightly channel has no job for it. | None. | CI thread when CI returns |
