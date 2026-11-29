using Bazaar.Server.PsychWard.Abstractions;

namespace Bazaar.Server.PsychWard;

/// <summary>The snake_case names stored for each trigger (the ward_stay column and the GC entry field). Read by the Postgres store.</summary>
internal static class TriggerNames
{
    public static string ToName(WardTrigger trigger) => trigger switch
    {
        WardTrigger.LoopGuard => "loop_guard",
        WardTrigger.RepeatedFailure => "repeated_failure",
        WardTrigger.DeniedCallOrCanary => "denied_call_or_canary",
        WardTrigger.TokenHardStop => "token_hard_stop",
        WardTrigger.SelfReferral => "self_referral",
        WardTrigger.OwnerReferral => "owner_referral",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, null),
    };

    public static WardTrigger FromName(string name) => name switch
    {
        "loop_guard" => WardTrigger.LoopGuard,
        "repeated_failure" => WardTrigger.RepeatedFailure,
        "denied_call_or_canary" => WardTrigger.DeniedCallOrCanary,
        "token_hard_stop" => WardTrigger.TokenHardStop,
        "self_referral" => WardTrigger.SelfReferral,
        "owner_referral" => WardTrigger.OwnerReferral,
        _ => throw new InvalidOperationException($"Unknown ward trigger '{name}' in ward_stay."),
    };
}
