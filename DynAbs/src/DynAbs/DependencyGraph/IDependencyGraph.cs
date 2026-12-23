using System.Collections.Generic;

using QuikGraph;

namespace DynAbs
{
    public interface IDependencyGraph
    {
        uint AddVertex(Stmt stmt, ISet<uint> edges);
        uint CriteriaVertex { get; set; }
        /// <summary>
        /// Changes every time that adding a vertex modifies the graph, instead of reusing an existing vertex
        /// </summary>
        ulong Revision { get; }
        
        ISet<Stmt> Slice();
        List<ISet<Stmt>> GetSlices();
        List<AdjacencyGraph<string, Edge<string>>> GetDependenciesGraphs();
        AdjacencyGraph<string, Edge<string>> GetCompleteDependencyGraph();
        IDictionary<string, string> GetVertexLabels();

        uint VertexCount { get; }
        uint EdgeCount { get; }
        void PrintGraph(string writeToFile);
    }
}
