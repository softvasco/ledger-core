using LedgerCore.Infrastructure.Messaging.Activity;
using LedgerCore.Infrastructure.Tests.EventStore;
using OutboxKit.Inbox;

namespace LedgerCore.Infrastructure.Tests.Messaging;

public sealed class PostgresAccountActivityRecorderTests(PostgresFixture fixture)
    : AccountActivityRecorderContract(
        fixture.DataSource,
        new AccountActivityRecorder(fixture.DataSource, new PostgreSqlInbox(new InboxTable(), TimeProvider.System))),
      IClassFixture<PostgresFixture>;
