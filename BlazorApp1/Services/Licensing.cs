using BlazorApp1.Data;

namespace BlazorApp1.Services;

/// <summary>
/// The store keeps it simple: every beat is either leased or bought outright.
/// What each option delivers is defined here, in one place.
/// </summary>
public static class Licensing
{
    public const string LeaseName = "MP3 Lease";
    public const string ExclusiveName = "Exclusive Rights";

    public static readonly string[] LeaseTerms =
    [
        "Untagged MP3 + WAV",
        "Multiple songs, with 20,000 total streams per song",
        "Two-year term from purchase",
        "$50 renewal for two more years; stream limits do not reset",
        "Exclusive license required to exceed a song’s stream limit",
        "Stop monetizing if someone else buys the exclusive",
    ];

    public static readonly string[] ExclusiveTerms =
    [
        "MP3 + WAV + track stems",
        "Unlimited commercial use",
        "Full ownership — beat is marked Sold",
        "Prior leaseholders must stop monetizing",
    ];

    // One storewide price keeps the catalog, checkout and dashboard consistent,
    // including beats saved with an older per-beat price.
    public static decimal LeasePrice(Beat beat, StoreOptions store) => store.DefaultLeasePrice;

    public static void ApplyLease(Order order)
    {
        order.LicenseName = LeaseName;
        order.IncludesMp3 = order.IncludesWav = true;
    }

    public static void ApplyExclusive(Order order)
    {
        order.LicenseName = ExclusiveName;
        order.IsExclusive = true;
        order.IncludesMp3 = order.IncludesWav = order.IncludesStems = true;
    }
}
