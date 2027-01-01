// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;

const string expected = "db7864cba339ac3fee88929079d0bef1a751c03dd91dbd68dbb45d3095979b82";
var path = Path.Combine(AppContext.BaseDirectory, "adversarial-serial.json");
// Git can check out this fixture with CRLF. Verify the LF content we actually run.
var text = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n");
if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) != expected)
    throw new InvalidDataException("Unexpected serial fixture content");

SerialCase.Verify(text);
