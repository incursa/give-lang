using Uts;

if (args is not [var engine, "T1" or "T3"]) return 2;
Deployment.Check(engine);
Tree tree = args[1] == "T1" ? Tree.T1 : Tree.T3;
Worker worker = new Search(tree, Engine.MonadCil, 1, 0).Run().Single();
Stats total = worker.Result;
total.Verify(tree);
Console.WriteLine($"{total.Nodes} {total.Leaves} {total.Depth} {total.Checksum}");
return 0;
