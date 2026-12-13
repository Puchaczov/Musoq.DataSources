namespace Musoq.DataSources.DotNetDiagnostics.Reader;

// Dense node 0 is the synthetic root. Negative dominators denote unreachable nodes.
internal static class Dominators
{
    internal static int[] Compute(int[][] edges, CancellationToken token)
    {
        int n = edges.Length;
        var order = new int[n];
        var vertex = new int[n + 1];
        var parent = new int[n];
        var next = new int[n];
        var stack = new Stack<int>();
        var incoming = new int[n];
        int count = 1;
        order[0] = 1;
        stack.Push(0);
        while (stack.TryPeek(out var u))
        {
            token.ThrowIfCancellationRequested();
            if (next[u] == edges[u].Length)
            {
                stack.Pop();
                continue;
            }
            int v = edges[u][next[u]++];
            incoming[v]++;
            if (order[v] != 0)
                continue;
            order[v] = ++count;
            vertex[count] = v;
            parent[v] = u;
            stack.Push(v);
        }
        var predecessors = new int[n][];
        for (int i = 0; i < n; i++)
            predecessors[i] = new int[incoming[i]];
        for (int i = 1; i <= count; i++)
            foreach (var target in edges[vertex[i]])
                predecessors[target][--incoming[target]] = vertex[i];

        // Lengauer-Tarjan. Compress ancestor paths iteratively for long retention chains.
        var semi = (int[])order.Clone();
        var label = Enumerable.Range(0, n).ToArray();
        var ancestor = Enumerable.Repeat(-1, n).ToArray();
        var bucket = Enumerable.Repeat(-1, n).ToArray();
        var result = Enumerable.Repeat(-1, n).ToArray();
        int Eval(int v)
        {
            int p = v;
            while (ancestor[p] >= 0 && ancestor[ancestor[p]] >= 0)
            {
                stack.Push(p);
                p = ancestor[p];
            }
            while (stack.TryPop(out int node))
            {
                int a = ancestor[node];
                if (semi[label[a]] < semi[label[node]])
                    label[node] = label[a];
                ancestor[node] = ancestor[a];
            }
            return label[v];
        }
        for (int i = count; i >= 2; i--)
        {
            token.ThrowIfCancellationRequested();
            int w = vertex[i],
                p = parent[w];
            foreach (int v in predecessors[w])
                semi[w] = Math.Min(semi[w], semi[Eval(v)]);
            int s = vertex[semi[w]];
            next[w] = bucket[s];
            bucket[s] = w;
            ancestor[w] = p;
            for (int v = bucket[p]; v >= 0; v = next[v])
            {
                int candidate = Eval(v);
                result[v] = semi[candidate] < semi[v] ? candidate : p;
            }
            bucket[p] = -1;
        }
        result[0] = 0;
        for (int i = 2; i <= count; i++)
        {
            int v = vertex[i];
            if (result[v] != vertex[semi[v]])
                result[v] = result[result[v]];
        }
        return result;
    }
}
