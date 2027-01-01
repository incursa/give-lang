# Keep work in arrival order

[Give.Queues](../../examples/collections/Queue.gv) holds a first-in, first-out
sequence of any one element type. Each operation returns a value. The same
queue can feed several independent passes.

~~~give
namespace Work;
import Give.Queues;

private record Job { int node; int depth; }

public int NextNode(int a, int b, int c) {
    var pair = Enqueue(Enqueue(NewQueue<Job>(), Job(a, 0)), Job(b, 0));
    var next = Enqueue(Dequeue(pair), Job(c, 1));
    return Front(next).node;
}
~~~

`NextNode(7, 4, 9)` returns 4. The first job in `pair` is still node 7.

| Operation | Result |
| --- | --- |
| `NewQueue<T>()`, `QueueFrom(items)` | Start empty or keep the array in its original order. |
| `Enqueue(q, value)`, `EnqueueMany(q, items)` | Add at the back, keeping duplicates. |
| `QueueCount(q)`, `QueueItems(q)` | Live length and an array in arrival order. |
| `Front(q)`, `QueueAt(q, position)` | First item or zero-based live item. An absent position gives `Bounds`. |
| `FrontOr(q, fallback)` | Demand the fallback only when empty. |
| `Dequeue(q)` | Remove one item if present. |
| `DropFront(q, amount)` | Remove exactly that many. A negative or excessive request gives `Contract`. |
| `TrimQueue(q)` | Release a consumed prefix in the new queue. Earlier versions still retain their own data. |

The front points into one array. Arrivals go into a second array in the
same order. Crossing the boundary promotes that array without reversing
it. A drop uses no Give loop visits even when it spans both arrays. A batch
can reuse an input array when the destination block is empty. Otherwise
`EnqueueMany` appends each incoming item. Materializing live items can also
visit elements. These are source loop counts, independent of the host's
array representation and memory costs.

## Find a shortest path

[Give.Reachability](../../examples/collections/Reachability.gv) uses a
`Queue<Visit>` for breadth-first traversal of a directed graph. Import it
with its queue dependency. Each node ID is a zero-based position in the
`Neighbors[]` input. Each row holds a list of `NodeId` targets. These
element types belong to the graph library, so a caller can keep its own
integer arrays for quantities, codes or other data.

~~~give
namespace Example;
import Give.Reachability;

public int Hops() {
    var toOne = Neighbors(Append(NodeId[](), NodeId(1)));
    var graph = Append(Append(Neighbors[](), toOne), Neighbors(NodeId[]()));
    var walk = Traverse(graph, Append(NodeId[](), NodeId(0)));
    return DistanceTo(walk, 1);
}
~~~

This walk takes one hop. `Traverse` accepts several starting nodes. It
marks nodes as soon as they enter the queue. Repeated edges, repeated
roots and cycles cannot enqueue a node twice. Equal-length paths follow
the order of the roots, then the order of outgoing edges in each row.
An invalid root or an invalid target in a visited row gives `Bounds`.
An unreachable row's connections need no lookup.

- `VisitCount` and `VisitAt` enumerate the nodes reached. A visit records the
  ID, parent ID and number of edges from its root. The root's parent is -1.
- `VisitPosition` and `DistanceTo` return -1 for an unreachable node.
  A node outside the input graph gives `Bounds`.
- `PathTo` returns a `NodeId[]` from a root to the destination, including
  both endpoints. An unreachable node yields an empty array. For a traversal
  supplied as a record, the lookup checks the requested position and ID.
  Path reconstruction checks decreasing positions, distances and the root
  marker along the requested path. It does not recheck unrelated rows.

[DeliveryPlan.gv](DeliveryPlan.gv) schedules depots in discovery order.
Each requested delivery gets a route in the driver's depot codes and the
number of legs. Unreachable orders stay in the result with no stops.

## Run the checks

Build the [example runner](README.md) and run from the repository root.

~~~sh
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter queue
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter routes
~~~

[QueueChecks.cs](QueueChecks.cs) compares surviving items, older snapshots,
trimmed queues and later arrivals with array slices. It checks failures at
both integer extremes and demands a failing fallback only on an empty queue.
The [rotation example](QueueCases.gv) gets exactly enough visits to build
the queue and replace the oldest job on every turn. One fewer visit must
stop checked, prepared and generated CIL execution.

[ReachabilityChecks.cs](ReachabilityChecks.cs) compares delivery routes
with a separate implementation that extends whole paths one layer at a time.
The checks cover all 512 directed graphs on three nodes from one origin,
multiple origins, ties, disconnected nodes, duplicate destinations and a
96-node cycle. [WalkCases.gv](WalkCases.gv) checks invalid queries and
inconsistent traversal records.
