using System.Reflection;
using LedgerCore.Application.Accounts;
using LedgerCore.Contracts;
using LedgerCore.Domain.Accounts;
using LedgerCore.Infrastructure.PersonalData;
using NetArchTest.Rules;

namespace LedgerCore.ArchitectureTests;

public sealed class LayerTests
{
    private static readonly Assembly Domain = typeof(Account).Assembly;
    private static readonly Assembly Application = typeof(AccountRepository).Assembly;
    private static readonly Assembly Infrastructure = typeof(PersonalDataCipher).Assembly;
    private static readonly Assembly Contracts = typeof(IntegrationEventAttribute).Assembly;

    private static readonly string[] Storage = ["Microsoft.EntityFrameworkCore", "Microsoft.Data.SqlClient", "Npgsql"];
    private static readonly string[] Web = ["Microsoft.AspNetCore", "LedgerCore.Api"];

    // not the whole Microsoft prefix: coverage on Linux rewrites every type to call its tracker
    [Fact]
    public void The_domain_depends_on_nothing_but_the_base_library()
    {
        var result = InLedgerNamespace(Domain, "LedgerCore.Domain")
            .ShouldNot()
            .HaveDependencyOnAny(["LedgerCore.Application", "LedgerCore.Infrastructure", "LedgerCore.Contracts", "Microsoft.Extensions", "Azure", .. Storage, .. Web])
            .GetResult();

        AssertKept(result);
    }

    [Fact]
    public void The_application_layer_knows_no_database_web_or_broker_library()
    {
        var result = InLedgerNamespace(Application, "LedgerCore.Application")
            .ShouldNot()
            .HaveDependencyOnAny(["LedgerCore.Infrastructure", "Azure", .. Storage, .. Web])
            .GetResult();

        AssertKept(result);
    }

    [Fact]
    public void Infrastructure_does_not_reach_back_into_the_web_layer()
    {
        var result = InLedgerNamespace(Infrastructure, "LedgerCore.Infrastructure")
            .ShouldNot()
            .HaveDependencyOnAny(Web)
            .GetResult();

        AssertKept(result);
    }

    [Fact]
    public void Integration_events_do_not_leak_domain_or_application_types()
    {
        var result = InLedgerNamespace(Contracts, "LedgerCore.Contracts")
            .ShouldNot()
            .HaveDependencyOnAny("LedgerCore.Domain", "LedgerCore.Application", "LedgerCore.Infrastructure")
            .GetResult();

        AssertKept(result);
    }

    // the compiler adds its own attribute types to each assembly, so only our namespaces count
    private static PredicateList InLedgerNamespace(Assembly assembly, string rootNamespace) =>
        Types.InAssembly(assembly).That().ResideInNamespace(rootNamespace);

    private static void AssertKept(NetArchTest.Rules.TestResult result) =>
        Assert.True(result.IsSuccessful, "Broken by: " + string.Join(", ", result.FailingTypeNames ?? []));
}
