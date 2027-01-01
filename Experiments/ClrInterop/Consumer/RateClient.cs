// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;

namespace ClrInterop;

// The C# caller owns the transport, its lifetime and the per-request deadline.
internal sealed class RateClient(HttpClient http, TimeSpan deadline)
{
    public async Task<string> Fetch(int units, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(deadline);
        try
        {
            string path = "rates/" + units.ToString(CultureInfo.InvariantCulture);
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, stop.Token);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException($"Supplier returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);

            var headers = response.Content.Headers;
            var type = headers.ContentType;
            if (!string.Equals(type?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
                type?.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
                headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("Expected uncompressed UTF-8 JSON.");

            // The extra byte detects an oversized body even without Content-Length.
            if (headers.ContentLength > RateJson.MaxBytes) throw TooLarge();
            using var body = await response.Content.ReadAsStreamAsync(stop.Token);
            var bytes = new byte[RateJson.MaxBytes + 1];
            int count = await body.ReadAtLeastAsync(bytes, bytes.Length, false, stop.Token);
            if (count > RateJson.MaxBytes) throw TooLarge();
            return RateJson.Utf8.GetString(bytes, 0, count);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Invalid UTF-8 from supplier.", error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException error) when (stop.IsCancellationRequested)
        {
            throw new TimeoutException("Supplier deadline expired.", error);
        }
    }

    private static InvalidDataException TooLarge() => new("Rate response exceeds 1024 bytes.");
}
