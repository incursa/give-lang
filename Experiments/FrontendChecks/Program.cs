// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

if (args is ["--allocations"])
{
    FrontendChecks.Allocations();
    return;
}

string[] groups = ["baseline", "lowering", "construction", "editing", "incremental", "semantics", "packages", "regression", "recovery"];
var selected = args switch
{
    [] => groups,
    ["--filter", var filter] => filter.Split(','),
    _ => []
};
if (selected.Length == 0 || selected.Any(name => !groups.Contains(name)))
{
    Console.Error.WriteLine($"Expected --filter with one or more comma-separated groups from {string.Join(", ", groups)}, or --allocations.");
    Environment.ExitCode = 2;
    return;
}

if (selected.Contains("baseline")) FrontendChecks.Run();
if (selected.Contains("lowering")) FrontendChecks.Lowering();
FrontendChecks.Services(selected);
if (selected.Contains("regression"))
{
    NavigationTests.Test();
    TypedNavigationTests.Test();
    TextChangeTests.Test();
    SourceTextTests.Test();
    SemanticModelTests.Test();
    Console.WriteLine("PASS navigation, typed navigation, text changes, source text and semantic model");
}
if (selected.Contains("recovery"))
{
    RecoveryTests.Test();
    GiveBranchRecoveryTests.Test();
    GiveCallTailRecoveryTests.Test();
    GiveDelimiterRecoveryTests.Test();
    GiveForeachRecoveryTests.Test();
    GiveListRecoveryTests.Test();
    GiveNamedRegionRecoveryTests.Test();
    GivePostfixRecoveryTests.Test();
    GiveTrailingCommaTests.Test();
    Console.WriteLine("PASS nine recovery and trailing-comma test classes");
}
