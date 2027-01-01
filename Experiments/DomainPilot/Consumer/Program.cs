// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Renewals;
using Renewals.Generated;

if (args is ["--test"])
{
    await Checks.RunAsync().WaitAsync(TimeSpan.FromSeconds(20));
    return 0;
}

var membership = new MembershipId(801);
var account = new AccountId(42);
int reads = 0;
Task<int> Policy(MembershipId member, AccountId owner, CancellationToken token)
{
    token.ThrowIfCancellationRequested();
    reads++;
    if (member != membership || owner != account) throw new InvalidDataException("Unknown policy.");
    return Task.FromResult(7);
}

async Task Show(DateOnly asOf, DateOnly? expiry, int? grace = null)
{
    int before = reads;
    var request = new RenewalRequest(membership, account, asOf, expiry, grace);
    var review = await Renewal.AssessAsync(request, Policy);
    string outcome = review.Reason?.ToString() ?? "Approved";
    Console.WriteLine(FormattableString.Invariant(
        $"{asOf:yyyy-MM-dd}  {outcome,-12} late={Display(review.DaysLate)} grace={Display(review.AppliedGraceDays)} reads={reads - before}"));
}

if (args.Length == 0)
{
    var today = new DateOnly(2028, 3, 1);
    var expiry = new DateOnly(2028, 2, 29);
    await Show(today, expiry);
    await Show(today, expiry, 0);
    await Show(today, null);
    await Show(today, today.AddDays(31));
    return 0;
}

DateOnly expiryDay = default;
int overrideDays = 0;
if (args is [var asOf, var end, var graceText] && ParseDay(asOf, out var date) &&
    (end == "none" || ParseDay(end, out expiryDay)) &&
    (graceText == "auto" || (int.TryParse(graceText, NumberStyles.None, CultureInfo.InvariantCulture, out overrideDays)
        && overrideDays is >= 0 and <= 365)))
{
    await Show(date, end == "none" ? null : expiryDay, graceText == "auto" ? null : overrideDays);
    return 0;
}

Console.Error.WriteLine("Expected AS_OF EXPIRY|none GRACE_DAYS|auto. Use yyyy-MM-dd and 0..365.");
return 1;

static bool ParseDay(string value, out DateOnly day) =>
    DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

static string Display(int? days) => days?.ToString(CultureInfo.InvariantCulture) ?? "-";
