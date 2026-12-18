using System.Reflection;
using LedgerCore.Contracts;
using OutboxKit;

namespace LedgerCore.Infrastructure.Messaging;

public static class LedgerOutbox
{
    /// <summary>Saves every [IntegrationEvent] contract under its wire name, such as ledger.transfer.completed.v1.</summary>
    public static OutboxMessageFactory CreateFactory(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        var registrations = typeof(IntegrationEventAttribute).Assembly.GetTypes()
            .Select(type => (Type: type, Event: type.GetCustomAttribute<IntegrationEventAttribute>()))
            .Where(candidate => candidate.Event is not null)
            .Select(candidate => new MessageTypeRegistration(candidate.Type, candidate.Event!.Type));

        return new OutboxMessageFactory(new MessageTypeRegistry(registrations), new JsonMessageSerializer(), clock);
    }
}
