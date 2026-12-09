using System.Globalization;

namespace LedgerCore.LoadTest;

internal sealed record LoadTestOptions(Uri Api, Uri Authority, int[] Clients, int Transfers, int Warmup, bool Shared)
{
    public static LoadTestOptions Parse(string[] args)
    {
        string Value(string name, string fallback)
        {
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
        }

        return new LoadTestOptions(
            new Uri(Value("--api", "http://localhost:5174/")),
            new Uri(Value("--authority", "http://localhost:8080/realms/ledger/")),
            [.. Value("--clients", "1,8,32").Split(',').Select(c => int.Parse(c, CultureInfo.InvariantCulture))],
            int.Parse(Value("--transfers", "500"), CultureInfo.InvariantCulture),
            int.Parse(Value("--warmup", "50"), CultureInfo.InvariantCulture),
            args.Contains("--shared"));
    }
}
