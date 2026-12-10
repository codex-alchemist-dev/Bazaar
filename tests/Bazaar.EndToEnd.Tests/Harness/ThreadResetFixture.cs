namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>One running Bazaar whose loop guard allows only three agent messages in a thread without a person's message in between.</summary>
public sealed class ThreadResetFixture : EndToEndFixture
{
    /// <summary>Agent messages allowed in a thread since the last person's message.</summary>
    public const int ThreadAgentMessages = 3;

    protected override IEnumerable<string> ExtraKeys() => [$"--Bazaar:Runtime:Guard:ThreadAgentMessages={ThreadAgentMessages}"];
}
