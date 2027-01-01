// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Web;

try
{
    bool task = args is ["--task"];
    int port = task ? 0 : GiveEndpoint.Port(args);
    await using var server = GiveEndpoint.Create(port, Give.Generated.Numeric.Run);
    if (!task)
    {
        await Loopback.Listen(server);
        return 0;
    }

    // Private pipe from the checkout task, never the user's terminal. The
    // parent checks the source snapshot once more before permitting a bind.
    if (!Console.IsInputRedirected) throw new InvalidDataException("Expected task input.");
    using var owner = Console.OpenStandardInput();
    Console.WriteLine("Ready to bind");
    if (owner.ReadByte() != 'G') return 1;
    await Loopback.Listen(server, owner);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
