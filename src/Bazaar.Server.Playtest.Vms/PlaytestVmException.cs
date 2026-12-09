namespace Bazaar.Server.Playtest.Vms;

/// <summary>The sandbox guest could not be provided. The message names no host path or guest output; the runner records the run as a host failure.</summary>
public sealed class PlaytestVmException(string message) : InvalidOperationException(message);
