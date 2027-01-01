// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.Generated;
using Give.Generated.Values;

var request = new Request(start: 2, end: 5, newStart: 8);
int status = Records.Run(request, out Change change);
if (status != 0)
{
    Console.Error.WriteLine($"Move failed with status {status}.");
    return status;
}

Console.WriteLine($"Change({change.oldStart}, {change.oldEnd}, {change.newStart}, {change.newEnd}, {change.shared})");
return 0;
