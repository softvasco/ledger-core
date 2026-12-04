using LedgerCore.Infrastructure.PersonalData;
using LedgerCore.Infrastructure.Tests.EventStore;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public sealed class PostgresPersonalDataKeysTests(PostgresFixture fixture)
    : PersonalDataKeysContract(() => new PostgresPersonalDataKeys(fixture.DataSource, TimeProvider.System)),
        IClassFixture<PostgresFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() =>
        await ((PostgresPersonalDataKeys)Keys).CreateSchemaAsync(Token);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Concurrent_first_calls_for_a_subject_agree_on_one_key()
    {
        var subject = Guid.CreateVersion7();

        var keys = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Keys.GetOrCreateAsync(subject, Token)));

        Assert.All(keys, key => Assert.Equal(keys[0], key));
    }

    [Fact]
    public async Task Creating_the_schema_twice_is_harmless()
    {
        var keys = (PostgresPersonalDataKeys)Keys;

        await keys.CreateSchemaAsync(Token);

        Assert.Equal(32, (await keys.GetOrCreateAsync(Guid.CreateVersion7(), Token)).Length);
    }
}
