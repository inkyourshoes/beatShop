using System.Globalization;

namespace BlazorApp1.Services;

public static class Money
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static string Format(decimal amount, string currency = "USD") => currency.ToUpperInvariant() switch
    {
        "USD" => amount.ToString("C", Us),
        "EUR" => "€" + amount.ToString("0.00", Us),
        "GBP" => "£" + amount.ToString("0.00", Us),
        _ => $"{amount.ToString("0.00", Us)} {currency}"
    };
}
