using LedgerCore.Application.PersonalData;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public abstract class PersonalDataKeysContract(Func<IPersonalDataKeys> createKeys)
{
    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected IPersonalDataKeys Keys { get; } = createKeys();

    [Fact]
    public async Task A_new_subject_gets_a_256_bit_key()
    {
        var key = await Keys.GetOrCreateAsync(Guid.CreateVersion7(), Token);

        Assert.Equal(32, key.Length);
    }

    [Fact]
    public async Task The_same_subject_gets_the_same_key_back()
    {
        var subject = Guid.CreateVersion7();
        var first = await Keys.GetOrCreateAsync(subject, Token);

        Assert.Equal(first, await Keys.GetOrCreateAsync(subject, Token));
        Assert.Equal(first, await Keys.FindAsync(subject, Token));
    }

    [Fact]
    public async Task Two_subjects_get_different_keys()
    {
        var first = await Keys.GetOrCreateAsync(Guid.CreateVersion7(), Token);
        var second = await Keys.GetOrCreateAsync(Guid.CreateVersion7(), Token);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_subject_without_a_key_finds_nothing()
    {
        Assert.Null(await Keys.FindAsync(Guid.CreateVersion7(), Token));
    }

    [Fact]
    public async Task A_deleted_key_is_gone()
    {
        var subject = Guid.CreateVersion7();
        await Keys.GetOrCreateAsync(subject, Token);

        await Keys.DeleteAsync(subject, Token);

        Assert.Null(await Keys.FindAsync(subject, Token));
    }

    [Fact]
    public async Task A_forgotten_subject_never_gets_a_new_key()
    {
        var subject = Guid.CreateVersion7();
        await Keys.GetOrCreateAsync(subject, Token);
        await Keys.DeleteAsync(subject, Token);

        await Assert.ThrowsAsync<PersonalDataForgottenException>(() => Keys.GetOrCreateAsync(subject, Token));
    }
}
