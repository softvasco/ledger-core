using LedgerCore.Domain.Ledger;

namespace LedgerCore.Domain.Tests.Ledger;

public class JournalEntryIdTests
{
    [Fact]
    public void Wraps_any_non_empty_guid()
    {
        var value = Guid.CreateVersion7();

        Assert.Equal(value, JournalEntryId.From(value).Value);
    }

    [Fact]
    public void Refuses_an_empty_guid()
    {
        Assert.Throws<ArgumentException>(() => JournalEntryId.From(Guid.Empty));
    }
}
