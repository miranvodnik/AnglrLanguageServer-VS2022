using Anglr.Compiler;
using Anglr.Declarations;
using Anglr.Parser;
using Anglr.Parser.Core;
using Anglr.Parser.SyntaxTree;
using Anglr.Parser.Walker;
using AnglrBreakPointDBLibrary;
using AnglrLibrary;
using AnglrLogLibrary;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.ComponentModel.Design;
using System.Collections;
using System.Runtime.Serialization;

namespace AnglrLibrary
{
    [DataContract]
    public class PdaRhsProduction
    {
        [DataMember (Name = "symbol")] public PdaSymbolToken SymbolToken { get; set; }
        [DataMember (Name = "prodNr")] public int productionNumber { get; set; }
        [DataMember (Name = "nodes")] public List<PdaSymbolToken> Nodes { get; set; }
        [DataMember (Name = "dot")] public int DotPosition { get; set; }
        public override string ToString ()
        {
            StringBuilder sb = new StringBuilder ();
            sb.Append ($"{SymbolToken.Name}:");
            bool reduction = true;
            int rhsPosition = 0;
            foreach (var node in Nodes)
            {
                if (rhsPosition++ == DotPosition)
                {
                    sb.Append ($" .");
                    reduction = false;
                }
                sb.Append ($" {node.Name}");
            }
            if (reduction)
            {
                sb.Append ($" .");
                reduction = false;
            }
            return sb.ToString ();
        }
    }

    [DataContract]
    public class PdaSymbolToken
    {
        [DataMember (Name = "name")] public string Name { get; set; }
        [DataMember (Name = "correctName")] public string CorrectName { get; set; }
        [DataMember (Name = "declarator")] public uint Declarator { get; set; }
        [DataMember (Name = "id")] public int Id { get; set; }
    }

    public class PdaRhsConfiguration : IEnumerable<RhsNode>, IEnumerator<RhsNode>
    {
        public RhsProduction RhsProduction { get; }
        public int DotPosition { get; }

        private rhslist _rhsNodes => RhsProduction.rhsNodes;
        private int _size => _rhsNodes.Count;
        private int _position;

        public bool AtEnd => DotPosition >= _size;
        public RhsNode DotNode => AtEnd ? null : _rhsNodes [DotPosition];
        public RhsNode Current => (_position < _size) ? _rhsNodes [_position] : null;

        object IEnumerator.Current => Current;

        public PdaRhsConfiguration (RhsProduction rhsProduction, int dotPosition)
        {
            RhsProduction = rhsProduction;
            DotPosition = dotPosition;
            _position = -1;
        }

        public PdaRhsConfiguration Next () => new PdaRhsConfiguration (RhsProduction, DotPosition + 1);
        public PdaRhsConfiguration Previous () => new PdaRhsConfiguration (RhsProduction, DotPosition - 1);

        public IEnumerator<RhsNode> GetEnumerator ()
        {
            Reset ();
            return this;
        }

        IEnumerator IEnumerable.GetEnumerator () => GetEnumerator ();

        public bool MoveNext () => ++_position < _size;

        public void Reset () => _position = -1;

        public void Dispose ()
        {
        }
        public PdaRhsProduction Convert () =>
            new PdaRhsProduction ()
            {
                SymbolToken = new PdaSymbolToken ()
                {
                    Name = RhsProduction.symbolToken.name,
                    CorrectName = RhsProduction.symbolToken.correctName,
                    Declarator = RhsProduction.symbolToken.declarator,
                    Id = RhsProduction.symbolToken.id,
                },
                productionNumber = RhsProduction.productionNumber,
                Nodes = RhsProduction.rhsNodes.Select (x => new PdaSymbolToken ()
                {
                    Name = x.symbolToken.name,
                    CorrectName = x.symbolToken.correctName,
                    Declarator = x.symbolToken.declarator,
                    Id = x.symbolToken.id,
                }).ToList (),
                DotPosition = this.DotPosition
            };
    }

    public class PdaRhsConfigurationComparer : IComparer<PdaRhsConfiguration>
    {
        public int Compare (PdaRhsConfiguration x, PdaRhsConfiguration y) =>
            (x == null) ? ((y == null) ? 0 : -1) : ((y == null) ? 1 :
            (x.RhsProduction.productionNumber != y.RhsProduction.productionNumber) ?
                (x.RhsProduction.productionNumber - y.RhsProduction.productionNumber) :
                x.AtEnd ? (y.AtEnd ? 0 : -1) : (y.AtEnd ? 1 : x.DotPosition - y.DotPosition));
    }

    public class PdaRhsStateConfigSet : SortedSet<PdaRhsConfiguration>
    {
        public PdaRhsStateConfigSet () : base (new PdaRhsConfigurationComparer ()) { }
    }

    public class PdaStackConfigSet : Dictionary<int, PdaRhsStateConfigSet> { }
    public class PdaSnapshotConfigSet : Dictionary<int, PdaStackConfigSet> { }
}