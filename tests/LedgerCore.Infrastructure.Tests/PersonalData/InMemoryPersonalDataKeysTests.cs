using LedgerCore.Infrastructure.PersonalData;

namespace LedgerCore.Infrastructure.Tests.PersonalData;

public class InMemoryPersonalDataKeysTests() : PersonalDataKeysContract(() => new InMemoryPersonalDataKeys());
