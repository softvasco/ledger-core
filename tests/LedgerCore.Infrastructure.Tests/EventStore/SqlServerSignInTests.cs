using Microsoft.Data.SqlClient;

namespace LedgerCore.Infrastructure.Tests.EventStore;

public class SqlServerSignInTests
{
    [Theory]
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryManagedIdentity)]
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryDefault)]
    public void A_connection_string_can_ask_for_an_entra_identity(SqlAuthenticationMethod method) =>
        Assert.NotNull(SqlAuthenticationProvider.GetProvider(method));
}
