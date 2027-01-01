using System.Diagnostics;

namespace Uts;

sealed class Worker
{
    internal readonly List<Node> Stack = new(128);
    public Stats Result { get; internal set; }
    public int PeakPending { get; internal set; }
    public int AtDepthLimit { get; internal set; }
    public int Batches { get; internal set; }
    public int Transfers { get; internal set; }
    public int Sent { get; internal set; }
    public double WaitMs { get; internal set; }
}

// Each worker pops the newest nodes from a private stack. An idle worker
// posts a steal request by putting its empty stack in the waiting queue.
// Only the owner may donate, and only between batches.
sealed class Search(Tree tree, Engine engine, int workers, int cutoff)
{
    private readonly Worker[] team = Enumerable.Range(0, workers).Select(_ => new Worker()).ToArray();
    private readonly Queue<Worker> waiting = new();
    private bool done;
    private Exception? failure;

    public Worker[] Run()
    {
        Node root = Node.Root(tree);
        int count = root.Count(tree, engine);
        if (count != (tree == Tree.T1 ? 5 : 2000)) throw new InvalidDataException("Root branching");
        team[0].Result = new(1, 0, 0, root.Tag);
        for (int i = 0; i < count; i++)
            team[i % workers].Stack.Add(root.Child(i));

        var threads = team.Skip(1).Select(w => new Thread(() => Walk(w)) { IsBackground = true }).ToArray();
        foreach (var thread in threads) thread.Start();
        Walk(team[0]);
        foreach (var thread in threads) thread.Join();
        if (failure != null) throw new InvalidOperationException("Traversal failed", failure);
        return team;
    }

    private void Walk(Worker w)
    {
        try
        {
            while (true)
            {
                var stack = w.Stack;
                w.PeakPending = Math.Max(w.PeakPending, stack.Count);
                int batch = 0;
                while (stack.Count > 0 && (cutoff == 0 || batch < cutoff))
                {
                    Node node = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    int children = node.Count(tree, engine);
                    w.Result = w.Result.Add(new(1, children == 0 ? 1 : 0, node.Depth, node.Tag));

                    if (tree == Tree.T1 && node.Depth == 10) w.AtDepthLimit++;
                    if (node.Depth > 1572 || stack.Count + children > 16384 || w.Result.Nodes > 4130071)
                        throw new InvalidDataException("Depth, frontier or worker node budget exceeded");
                    for (int i = 0; i < children; i++) stack.Add(node.Child(i));
                    w.PeakPending = Math.Max(w.PeakPending, stack.Count);
                    batch++;
                }
                if (batch != 0) w.Batches++;
                if (cutoff == 0 || !Rebalance(w)) return;
            }
        }
        catch (Exception error)
        {
            lock (waiting)
            {
                failure ??= error;
                done = true;
                Monitor.PulseAll(waiting);
            }
        }
    }

    private bool Rebalance(Worker w)
    {
        lock (waiting)
        {
            if (done) return false;
            if (w.Stack.Count == 0)
            {
                waiting.Enqueue(w);
                if (waiting.Count == workers)
                {
                    done = true;
                    Monitor.PulseAll(waiting);
                    return false;
                }
                long start = Stopwatch.GetTimestamp();
                while (!done && w.Stack.Count == 0) Monitor.Wait(waiting);
                w.WaitMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                return !done;
            }

            if (w.Stack.Count > 1 && waiting.TryDequeue(out var thief))
            {
                int half = w.Stack.Count / 2;
                for (int i = 0; i < half; i++) thief.Stack.Add(w.Stack[i]);
                w.Stack.RemoveRange(0, half);
                w.Transfers++;
                w.Sent += half;
                Monitor.PulseAll(waiting);
            }
            return true;
        }
    }
}
