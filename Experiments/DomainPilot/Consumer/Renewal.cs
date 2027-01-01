// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Renewals.Generated;

namespace Renewals;

public sealed record RenewalRequest(MembershipId Membership, AccountId Account, DateOnly AsOf,
    DateOnly? ExpiresOn, int? GraceOverrideDays = null);

public sealed record Review(Rejection? Reason, int? DaysLate, int? AppliedGraceDays)
{
    public bool Approved => Reason is null;
}

public static class Renewal
{
    public static async Task<Review> AssessAsync(RenewalRequest request,
        Func<MembershipId, AccountId, CancellationToken, Task<int>> lookupGrace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(lookupGrace);
        var input = new Application(request.Membership, request.Account, request.AsOf.DayNumber,
            request.ExpiresOn?.DayNumber, request.GraceOverrideDays);

        Task<int> Lookup(int membership, int account, CancellationToken token)
        {
            // A primitive call must never redirect the lookup to another account.
            if (membership != request.Membership.Value || account != request.Account.Value)
                throw new InvalidDataException("Mismatched membership or account.");
            return lookupGrace(request.Membership, request.Account, token);
        }

        var decision = await Assessment.InvokeAsync(input, Lookup, cancellationToken).ConfigureAwait(false);
        return decision switch
        {
            Decision.Approved ok => Read(ok.Response, null),
            Decision.Rejected no => Read(no.Response, no.Reason),
            _ => throw new InvalidDataException("Unknown renewal decision.")
        };
    }

    // Verify the receipt's calendar and override fields independently of policy.
    internal static Review Read(Receipt receipt, Rejection? reason)
    {
        var request = receipt.Request;
        int? late = request.ExpiryDay is int end ? Math.Max(0, request.AsOfDay - end) : null;
        if ((reason == Rejection.NoExpiry) != (late is null) ||
            receipt.DaysLate != late.GetValueOrDefault() ||
            (late is not > 0 && receipt.AppliedGrace != 0) ||
            (late > 0 && request.GraceDays is int days && receipt.AppliedGrace != days))
            throw new InvalidDataException("Inconsistent renewal receipt.");
        return new(reason, late, late > 0 ? receipt.AppliedGrace : null);
    }
}
