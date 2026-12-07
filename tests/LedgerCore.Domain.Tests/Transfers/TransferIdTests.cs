using LedgerCore.Domain.Transfers;

namespace LedgerCore.Domain.Tests.Transfers;

public class TransferIdTests
{
    [Fact]
    public void Wraps_any_non_empty_guid()
    {
        var value = Guid.CreateVersion7();

        Assert.Equal(value, TransferId.From(value).Value);
    }

    [Fact]
    public void Refuses_an_empty_guid()
    {
        Assert.Throws<ArgumentException>(() => TransferId.From(Guid.Empty));
    }
}
