using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DynAbs.Aliasing.CS
{
    class Cluster
    {
        public int ID = Globals.NextClusterID++;
        public bool IsHavocRegion = false;
        public bool CurrentHavocRegion = false;

        public Dictionary<TypeKind, Dictionary<Field, HashSet<uint>>> LastDefs
            = new Dictionary<TypeKind, Dictionary<Field, HashSet<uint>>>();
        public Dictionary<TypeKind, Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>> Targets
            = new Dictionary<TypeKind, Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>>();
        public bool Single = true;
        // Objects (vertices) merged into this cluster.
        public uint Objects = 1;
        // ID of the oldest vertex merged into this cluster.
        public int Birth;

        public HashSet<TypeKind> TypeKinds = new HashSet<TypeKind>();

        // Operations

        // CreateEmpty
        public Cluster(TypeKind tk, bool Single) { this.Single = Single; this.TypeKinds.Add(tk); }

        // CreateTargetsFromFact (tk :: TypeKind, f :: Field, n :: Set<PtgNode>, t’ :: Type)
        public Cluster(TypeKind t, Field f, Dictionary<TypeKind, HashSet<PtgVertex>> to)
        {
            Targets[t] = new Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>();
            Targets[t][f] = to;
            TypeKinds.Add(t);
        }

        // CreateLastDefFromFact (tk :: TypeKind, f :: Field, s :: Set<DGNode>)
        public Cluster(TypeKind t, Field f, HashSet<uint> s)
        {
            LastDefs[t] = new Dictionary<Field, HashSet<uint>>();
            LastDefs[t][f] = s;
            TypeKinds.Add(t);
        }

        // Invariante: no hace falta unir por tipo compatible porque siempre se traen los niveles que compatibilizan por lo que actualizás y consultás siempre lo que está bien
        /// <returns>True if this cluster changed</returns>
        public bool Union(Cluster other)
        {
            var oneType = Globals.optimize_types && this.IsHavocRegion;
            var changed = false;

            foreach (var ld in other.LastDefs)
            {
                var fields = oneType ? this.LastDefs.Single().Value : GetOrAdd(this.LastDefs, ld.Key, () => new Dictionary<Field, HashSet<uint>>(), ref changed);
                foreach (var fs in ld.Value)
                {
                    var current = GetOrAdd(fields, fs.Key, () => new HashSet<uint>(), ref changed);
                    var count = current.Count;
                    current.UnionWith(fs.Value);
                    changed |= current.Count != count;
                }
            }

            foreach (var t in other.Targets)
            {
                var fields = oneType ? this.Targets.Single().Value : GetOrAdd(this.Targets, t.Key, () => new Dictionary<Field, Dictionary<TypeKind, HashSet<PtgVertex>>>(), ref changed);
                foreach (var f in t.Value)
                {
                    var types = GetOrAdd(fields, f.Key, () => new Dictionary<TypeKind, HashSet<PtgVertex>>(), ref changed);
                    foreach (var t2 in f.Value)
                    {
                        var current = GetOrAdd(types, t2.Key, () => CSUtils.CreateReferenceComparedPTGHashSet(), ref changed);
                        var result = CSUtils.CreateReferenceComparedPTGHashSet(current.Select(x => x.Find()));
                        var count = result.Count;
                        result.UnionWith(t2.Value.Select(x => x.Find()));
                        changed |= result.Count != count;
                        types[t2.Key] = result;
                    }
                }
            }

            if (!oneType)
            {
                this.Single = this.Single && other.Single;
                var count = this.TypeKinds.Count;
                this.TypeKinds.UnionWith(other.TypeKinds);
                changed |= this.TypeKinds.Count != count;
            }
            return changed;
        }

        static V GetOrAdd<K, V>(Dictionary<K, V> values, K key, Func<V> create, ref bool changed)
        {
            if (!values.TryGetValue(key, out var value))
            {
                values[key] = value = create();
                changed = true;
            }
            return value;
        }

        // This is called ONLY in a worst havoc scenario
        public void UnionOPT(Cluster other)
        {
            // Assert ==> this.IsHavocRegion
            // Then: this Cluster will receive everything in one type.

            // LastDefs ==> We don't need this, we've already read these values and we have a new last def

            // Targets ==> Everything for the single type
            var mySingleDictionary = this.Targets.Single().Value.Single().Value;
            foreach (var t in other.Targets)
            {
                foreach (var f in t.Value)
                {
                    foreach (var t2 in f.Value)
                    {
                        if (!mySingleDictionary.ContainsKey(t2.Key))
                            mySingleDictionary[t2.Key] = CSUtils.CreateReferenceComparedPTGHashSet(
                                other.Targets[t.Key][f.Key][t2.Key].Select(x => x.Find()));
                        else
                            mySingleDictionary[t2.Key] = CSUtils.CreateReferenceComparedPTGHashSet(
                                mySingleDictionary[t2.Key].Select(x => x.Find()).Concat(
                                    other.Targets[t.Key][f.Key][t2.Key].Select(x => x.Find())));
                    }
                }
            }
        }

        public HashSet<uint> GetLastDefs(TypeKind t, Field f)
        {
            var toReturn = new HashSet<uint>();
            foreach (var tld in LastDefs)
                if (tld.Key.Compatibles(t))
                    foreach (var ld in tld.Value)
                        if (f == Field.SIGMA_FIELD || ld.Key == Field.SIGMA_FIELD || f.Value == ld.Key.Value)
                            toReturn.UnionWith(ld.Value);
            return toReturn;
        }
    }
}
