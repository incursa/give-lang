if (args is ["--fare"])
{
    FareDemo.Run();
    return;
}

Console.WriteLine($"PASS {Adversary.Run()} adversarial observations");
Console.WriteLine($"PASS {NestedChecks.Run()} nested layout checks");
Console.WriteLine($"PASS {CaptureChecks.Run()} capture checks");
Console.WriteLine($"PASS {BudgetChecks.Run()} budget and arithmetic checks");
FareDemo.Run();
BindingChecks.Run();
