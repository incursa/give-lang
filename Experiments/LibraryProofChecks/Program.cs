// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

Console.WriteLine($"PASS {ProofModelChecks.Run()} proof wire checks");
Console.WriteLine($"PASS {InferenceChecks.Run()} derivation checks");
Console.WriteLine($"PASS {Applications.Run()} application checks");
Console.WriteLine($"PASS {LimitChecks.Run()} plan limit checks");
Console.WriteLine($"PASS {InferenceSearchChecks.Run()} bounded proof searches");
Console.WriteLine($"PASS {CallbackOpenChecks.Run()} open callback checks");
Console.WriteLine($"PASS {PredicateChecks.Run()} logical predicates");
Console.WriteLine($"PASS {CallbackChecks.Run()} closed callback checks");
Console.WriteLine($"PASS {SearchSourceChecks.Run()} source inference checks");
