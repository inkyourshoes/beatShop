using BlazorApp1.Data;

namespace BlazorApp1.Services;

/// <summary>
/// The store keeps it simple: every beat is either leased or bought outright.
/// What each option delivers is defined here, in one place.
/// </summary>
public static class Licensing
{
    public const string LeaseName = "Lease";
    public const string ExclusiveName = "Exclusive Rights";

    public static readonly string[] LeaseTerms =
    [
        "Untagged MP3 + WAV",
        "Release on all streaming platforms",
        "Use in music videos & live shows",
        "Non-exclusive — the beat stays in the store",
    ];

    public static readonly string[] ExclusiveTerms =
    [
        "MP3 + WAV + track stems",
        "Unlimited commercial use",
        "Full ownership — beat comes off the store",
        "Existing leases stay valid",
    ];

    public static decimal LeasePrice(Beat beat, StoreOptions store) => beat.LeasePrice ?? store.DefaultLeasePrice;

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
