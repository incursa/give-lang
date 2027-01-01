// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Monad.Web;

internal static class Program
{
    private const string Usage = """
        Monad.Web serve FILE.msf [--port 0..65535] [--max-reads 1..256]
        Monad.Web test
        """;

    internal static (string Path, int Port, int MaxReads) Parse(string[] args)
    {
        if (args is not ["serve", var path, ..]) throw new ArgumentException(Usage);
        int? port = null, limit = null;
        for (int i = 2; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length ||
                !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                throw new ArgumentException(Usage);
            switch (args[i])
            {
                case "--port" when port == null && value <= 65535: port = value; break;
                case "--max-reads" when limit == null && value is >= 1 and <= 256: limit = value; break;
                default: throw new ArgumentException(Usage);
            }
        }
        return (path, port ?? 0, limit ?? 256);
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["test"])
            {
                await WebTests.Test().WaitAsync(TimeSpan.FromSeconds(60));
                return 0;
            }

            var (path, port, maxReads) = Parse(args);
            await using var server = Server.Create(path, port, maxReads);
            await Loopback.Listen(server);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(args is ["test"] ? error.ToString() : error.Message);
            return 1;
        }
    }
}
