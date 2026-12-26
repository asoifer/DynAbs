using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DynAbs.Aliasing.CS
{
    class PtgVertex
    {
        public int ID = Globals.NextPtgVertexID++;
        public TypeKind TypeKind { get; set; }
        public bool IsMinType { get; set; }
        public bool IsMultiple { get; set; }
        public bool IsReadOnly { get; set; }
        public int Rank { get; set; }
        public PtgVertex Parent { get; set; }
        public Cluster Rep { get; set; }

        public PtgVertex(TypeKind typeKind)
        {
            TypeKind = typeKind;
            IsMinType = true;
            IsMultiple = false;
            IsReadOnly = false;
            Parent = this;
            Rank = 0;
            Rep = new Cluster(TypeKind, true) { Birth = ID };
        }

        public PtgVertex(TypeKind typeKind, bool multiple)
        {
            TypeKind = typeKind;
            IsMinType = !multiple;
            IsMultiple = multiple;
            IsReadOnly = false;
            Parent = this;
            Rank = 0;
            Rep = new Cluster(TypeKind, !multiple) { Birth = ID };
        }

        public PtgVertex(PtgVertex other)
        {
            TypeKind = other.TypeKind;
            IsMinType = other.IsMinType;
            IsMultiple = other.IsMultiple;
            IsReadOnly = false;
            Rank = 0;
            Parent = this;
            Rep = new Cluster(TypeKind, !IsMultiple) { Birth = ID };
        }

        public PtgVertex Find()
        {
            if (this != Parent && Parent.Parent != Parent)
                Parent = Parent.Find(); //path compression
            return this.Parent;
        }
    }
}
