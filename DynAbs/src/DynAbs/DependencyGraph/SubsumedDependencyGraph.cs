#region Usings
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using QuikGraph;
using QuikGraph.Graphviz;
#endregion

namespace DynAbs;

class SubsumedDependencyGraph : IDependencyGraph
{
    #region Structure
    // Main graph
    AdjacencyGraph<uint, Edge<uint>> graph = new AdjacencyGraph<uint, Edge<uint>>();

    // Approach 4 structures
    // Given a node of the graph, we get every reachable statement
    Dictionary<uint, StmtSet> reachableStmts = new Dictionary<uint, StmtSet>();
    // The only vertex that reaches exactly those statements. A slice only depends on them, so other vertices would be redundant
    Dictionary<StmtSet, uint> vertexByReachableStmts = new Dictionary<StmtSet, uint>();
    Dictionary<Stmt, int> stmtIndexes = new Dictionary<Stmt, int>();
    List<Stmt> stmts = new List<Stmt>();

    // 1 is for EXTERNAL, nextId() begins in 2.
    // External is defined in DependencyGraphStmtDescriptor.
    uint id = 1;
    uint nextId() => ++id;
    Dictionary<uint, string> vtxIdToName = new Dictionary<uint, string>();

    // Auxiliary structures
    DependencyGraphStmtDescriptor dgStmtDescriptor = new DependencyGraphStmtDescriptor();
    IDictionary<string, string> vertexNameToVertexLabel = new Dictionary<string, string>();
    public uint CriteriaVertex { get; set; }
    uint lastVertexAdded;
    #endregion

    #region Slices
    List<ISet<Stmt>> slices = new List<ISet<Stmt>>();
    List<AdjacencyGraph<string, Edge<string>>> slicesGraph = new List<AdjacencyGraph<string, Edge<string>>>();
    #endregion

    public SubsumedDependencyGraph()
    {
        var committingVertex = DependencyGraphStmtDescriptor.VertexIdForExternal;
        var name = DependencyGraphStmtDescriptor.VertexNameForExternal;
        reachableStmts.Add(committingVertex, StmtSet.Empty);
        vertexByReachableStmts.Add(StmtSet.Empty, committingVertex);
        graph.AddVertex(committingVertex);
        vtxIdToName.Add(committingVertex, name);
    }

    #region AddVertex
    public uint AddVertex(Stmt stmtBeingTreated, ISet<uint> dependenciesBeingAdded)
    {
        // Inicialmente se actualiza el contador de la cantidad de apariciones de un statement.
        dgStmtDescriptor.UpdateStmtOcurrence(stmtBeingTreated);

        if (!stmtIndexes.TryGetValue(stmtBeingTreated, out var stmtIndex))
        {
            stmtIndexes.Add(stmtBeingTreated, stmtIndex = stmts.Count);
            stmts.Add(stmtBeingTreated);
        }

        var reachables = StmtSet.Union(stmtIndex, dependenciesBeingAdded.Select(x => reachableStmts[x]));
        if (!vertexByReachableStmts.TryGetValue(reachables, out var committingVertex))
        {
            committingVertex = nextId();
            vtxIdToName.Add(committingVertex, dgStmtDescriptor.VertexNameForStmt(stmtBeingTreated));
            reachableStmts.Add(committingVertex, reachables);
            vertexByReachableStmts.Add(reachables, committingVertex);
            UpdateQuikGraph(stmtBeingTreated, WithoutCovered(dependenciesBeingAdded), committingVertex);
        }

        lastVertexAdded = committingVertex;
        return committingVertex;
    }

    /// <summary>
    /// Discards the dependencies whose reachable statements are all reachable from another one
    /// </summary>
    List<uint> WithoutCovered(ISet<uint> dependencies)
    {
        var result = new List<uint>();
        foreach (var v in dependencies.OrderByDescending(x => reachableStmts[x].Count))
            if (!result.Any(x => reachableStmts[v].IsSubsetOf(reachableStmts[x])))
                result.Add(v);
        return result;
    }

    void UpdateQuikGraph(Stmt stmtBeingTreated, IEnumerable<uint> dependenciesBeingAdded, uint committingVertex)
    {
        // 1: Agregamos el vértice al grafo
        graph.AddVertex(committingVertex);
        // 2: Para cada dependencia agregamos un eje
        // NOTA: Se chequea en una estructura auxiliar que el vértice no exista previamente 
        // ya que según documentaron, puede fallar el QuikGraph
        foreach (var toVertex in dependenciesBeingAdded)
            graph.AddEdge(new Edge<uint>(committingVertex, toVertex));
        
        // Agregamos la descripción del vértice que estamos agregando
        vertexNameToVertexLabel[vtxIdToName[committingVertex]] = dgStmtDescriptor.NodeDescription(stmtBeingTreated) + " " + committingVertex;
    }
    #endregion

    #region Joins
    StmtSet Reach(ICollection<uint> vertices) =>
        vertices.Count == 1 ? reachableStmts[vertices.First()] : StmtSet.Union(vertices.Select(x => reachableStmts[x]));

    public bool ReachSame(ISet<uint> a, ISet<uint> b) => a.SetEquals(b) || Reach(a).Equals(Reach(b));

    /// <summary>
    /// Returns the vertices that reach some statement that the covering ones don't reach
    /// </summary>
    public List<uint> NotCovered(IEnumerable<uint> vertices, ICollection<uint> covering)
    {
        var result = new List<uint>();
        StmtSet reach = null;
        foreach (var vertex in vertices)
        {
            if (covering.Contains(vertex))
                continue;
            reach ??= Reach(covering);
            if (!reachableStmts[vertex].IsSubsetOf(reach))
                result.Add(vertex);
        }
        return result;
    }

    /// <summary>
    /// Returns a vertex that reaches everything that the given ones reach. It's one of them if it's enough, or a new one for the statement.
    /// Zero means that there is no vertex.
    /// </summary>
    public uint Join(Stmt stmt, uint a, uint b)
    {
        if (b == 0 || a == b)
            return a;
        if (a == 0)
            return b;
        if (reachableStmts[b].IsSubsetOf(reachableStmts[a]))
            return a;
        if (reachableStmts[a].IsSubsetOf(reachableStmts[b]))
            return b;

        var lastVertex = lastVertexAdded;
        var result = AddVertex(stmt, new HashSet<uint>() { a, b });
        lastVertexAdded = lastVertex;
        return result;
    }
    #endregion

    #region Results
    public ISet<Stmt> Slice()
    {
        var currentVertex = CriteriaVertex != 0 ? CriteriaVertex : lastVertexAdded;
        var reachables = reachableStmts[currentVertex];
        // Utilizamos el comparador de File & Line porque buscamos eso en lugar de SpanStart/SpanEnd
        var slicedStatements = new HashSet<Stmt>(reachables.Indexes().Select(x => stmts[x]), new StmtFileAndLineEqualityComparer());
        slices.Add(slicedStatements);

        var convertedGraph = TranslateGraph(GraphUtils.GetSubgraph(graph, currentVertex));
        slicesGraph.Add(convertedGraph);

        return slicedStatements;
    }

    public List<ISet<Stmt>> GetSlices()
    {
        return slices;
    }

    public List<AdjacencyGraph<string, Edge<string>>> GetDependenciesGraphs()
    {
        return slicesGraph;
    }

    public AdjacencyGraph<string, Edge<string>> GetCompleteDependencyGraph()
    {
        return TranslateGraph(graph);
    }

    public IDictionary<string, string> GetVertexLabels()
    {
        return vertexNameToVertexLabel;
    }

    public uint VertexCount => (uint)graph.VertexCount;
    public uint EdgeCount => (uint)graph.EdgeCount;
    public void PrintGraph(string writeToFile)
    {
        Console.WriteLine("Cantidad de nodos del DG: " + graph.VertexCount);
        if (File.Exists(writeToFile)) File.Delete(writeToFile);
        var gv = new GraphvizAlgorithm<string, Edge<string>>(TranslateGraph(graph));
        gv.FormatVertex += (s, formatArgs) =>
        {
            formatArgs.VertexFormat.Label = formatArgs.Vertex.Equals(DependencyGraphStmtDescriptor.VertexNameForExternal) ? formatArgs.Vertex : vertexNameToVertexLabel[formatArgs.Vertex];
        };
        File.WriteAllText(writeToFile, gv.Generate());

        Func<string, string> func = x => x.Equals(DependencyGraphStmtDescriptor.VertexNameForExternal) ? x : vertexNameToVertexLabel[x];
        File.WriteAllText(writeToFile.Replace(".dot", ".dgml"), GraphUtils.GenerateDG_DGML(gv, func));
    }

    public void PrintSlicedGraph(string writeToFile)
    {
        if (File.Exists(writeToFile)) File.Delete(writeToFile);
        var gv = new GraphvizAlgorithm<string, Edge<string>>(slicesGraph[0]);
        gv.FormatVertex += (s, formatArgs) =>
        {
            formatArgs.VertexFormat.Label = formatArgs.Vertex.Equals(DependencyGraphStmtDescriptor.VertexNameForExternal) ? formatArgs.Vertex : vertexNameToVertexLabel[formatArgs.Vertex];
        };
        File.WriteAllText(writeToFile, gv.Generate());

        Func<string, string> func = x => x.Equals(DependencyGraphStmtDescriptor.VertexNameForExternal) ? x : vertexNameToVertexLabel[x];
        File.WriteAllText(writeToFile.Replace(".dot", ".dgml"), GraphUtils.GenerateDG_DGML(gv, func));
    }

    public AdjacencyGraph<string, Edge<string>> TranslateGraph(AdjacencyGraph<uint, Edge<uint>> graph)
    {
        AdjacencyGraph<string, Edge<string>> convertedGraph = new AdjacencyGraph<string, Edge<string>>();
        foreach (var vtx in graph.Vertices)
        {
            convertedGraph.AddVertex(vtxIdToName[vtx]);
        }
        foreach (var edge in graph.Edges)
        {
            Edge<string> newEdge = new Edge<string>(vtxIdToName[edge.Source], vtxIdToName[edge.Target]);
            convertedGraph.AddEdge(newEdge);
        }
        return convertedGraph;
    }
    #endregion
}
