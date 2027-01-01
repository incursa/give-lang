// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Incursa;
using Preview;

static string[] CountryCodes(string[] destinations) =>
    Array.ConvertAll(destinations, name => new CountryCode(name).TwoLetterCode);

static string Charge(string code, int minorUnits)
{
    var currency = new CurrencyCode(code);
    int scale = currency.MinorUnit;
    if (scale is < 0 or > 4) throw new ArgumentException("Unsupported currency scale.");
    decimal amount = minorUnits;
    for (int i = 0; i < scale; i++) amount /= 10m;
    return currency.Code + " " + amount.ToString("F" + scale, CultureInfo.InvariantCulture);
}

static byte[] Render(string[] destinations, string? currency, int amount) =>
    RouteLabels.Render(destinations, currency is null ? 0 : 1, currency ?? "", amount, CountryCodes, Charge);

static void Check(string expected, byte[] bytes)
{
    if (!Encoding.UTF8.GetBytes(expected).SequenceEqual(bytes))
        throw new Exception($"Dispatch sheet mismatch, got {Encoding.UTF8.GetString(bytes)}");
}

static void Test()
{
    string[] route = [" USA ", "ca", "", "US", " CAN ", "jp"];
    Check("USD 12.99\nUS\nCA\nJP", Render(route, "usd", 1299));
    Check("JPY 1299\nUS\nCA\nJP", Render(route, "JPY", 1299));
    Check("KWD 1.299\nUS\nCA\nJP", Render(route, "KWD", 1299));
    Check("USD -21474836.48", Render([], "USD", int.MinValue));
    Check("US\nCA\nJP", RouteLabels.Render(route, 0, "invalid", 0, CountryCodes,
        (_, _) => throw new Exception("Unexpected amount callback")));
    Check("", Render([], null, 0));
    foreach (var invalid in new Action[] { () => Render(["invalid"], null, 0), () => Render(route, "BADCODE", 1) })
    {
        try { invalid(); }
        catch (ArgumentException) { continue; }
        throw new Exception("Invalid domain input accepted");
    }
    Console.WriteLine("PASS Incursa.Types currency precision, country aliases, omitted charge and invalid inputs");
}

try
{
    if (args is ["test"]) Test();
    else if (args is ["route", _, ..]) Console.WriteLine(Encoding.UTF8.GetString(Render(args[1..], null, 0)));
    else if (args is ["sheet", var code, var amount, _, ..] &&
             int.TryParse(amount, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int minor))
        Console.WriteLine(Encoding.UTF8.GetString(Render(args[3..], code, minor)));
    else throw new ArgumentException("Expected test, route COUNTRY... or sheet CURRENCY MINOR_UNITS COUNTRY...");
    return 0;
}
catch (Exception error) when (error is ArgumentException or InvalidDataException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
