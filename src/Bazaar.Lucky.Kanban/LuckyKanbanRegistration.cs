using Bazaar.RyuseiFuda.Kanban;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Lucky.Kanban;

/// <summary>Registers the Kanban-backed <see cref="ILuckyCardWriter"/>. <c>TryAdd</c>, so a host can replace it.</summary>
public static class LuckyKanbanRegistration
{
    /// <summary>
    /// Binds the card writer to <see cref="TaskService"/>. When no task service is registered, the writer resolves to null and the
    /// sink makes no cards (the run still applies).
    /// </summary>
    public static IServiceCollection AddBazaarLuckyKanban(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ILuckyCardWriter>(sp => sp.GetService<TaskService>() is { } tasks ? new TaskLuckyCardWriter(tasks) : null!);
        return services;
    }
}

/// <summary>Creates a Backlog card from an idea message through the Kanban task service (system actor, as before).</summary>
public sealed class TaskLuckyCardWriter(TaskService tasks) : ILuckyCardWriter
{
    /// <inheritdoc />
    public async Task<Guid> CreateCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct)
    {
        var result = await tasks.CreateFromMessageAsync(
            projectId, gcId, messageId, title, TaskActor.SystemActor, ct).ConfigureAwait(false);
        return result.TaskId ?? throw new InvalidOperationException($"The card for message {messageId:D} was refused: {result.Status}.");
    }
}
