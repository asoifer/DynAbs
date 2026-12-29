using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DynAbs.Aliasing.CS
{
    class Scope
    {
        /*
        LastDefs :: var → Set<DGNode>
        PointsTo :: var → Set<PtgNode>
        */

        // Shares the numbering of the vertices, to know which of them already existed at a given moment.
        public readonly int Birth = Globals.NextPtgVertexID++;

        public Dictionary<Field, IntSetWithData> LastDefs = new Dictionary<Field, IntSetWithData>();
        public Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>> PointsTo = new Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>();

        public List<Term> Arguments { get; set; }
        public List<Term> Parameters { get; set; }
        public Term ReturnValue { get; set; }
        // Null if the method was entered without joining its state with the previous calls
        public JoinedState JoinedState { get; set; }
    }
}
