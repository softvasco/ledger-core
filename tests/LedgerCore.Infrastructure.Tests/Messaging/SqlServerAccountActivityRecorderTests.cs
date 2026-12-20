using System.Data.Common;
using LedgerCore.Infrastructure.Messaging.Activity;
using LedgerCore.Infrastructure.Tests.EventStore;
using Microsoft.Data.SqlClient;
using OutboxKit.Inbox;

namespace LedgerCore.Infrastructure.Tests.Messaging;

public sealed class SqlServerAccountActivityRecorderTests(SqlServerFixture fixture)
    : AccountActivityRecorderContract(DataSourceFor(fixture), RecorderFor(fixture)), IClassFixture<SqlServerFixture>
{
    private static DbDataSource DataSourceFor(SqlServerFixture fixture) =>
        SqlClientFactory.Instance.CreateDataSource(fixture.ConnectionString);

    private static AccountActivityRecorder RecorderFor(SqlServerFixture fixture) =>
        new(DataSourceFor(fixture), new SqlServerInbox(new InboxTable(), TimeProvider.System));
}
