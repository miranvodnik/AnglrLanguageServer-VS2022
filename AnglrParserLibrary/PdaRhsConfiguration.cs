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
using System.Linq.Expressions;

namespace AnglrLibrary
{
    [DataContract]
    public class PdaRhsProduction
    {
        [DataMember (Name = "symbol")] public PdaSymbolToken SymbolToken { get; set; }
        [DataMember (Name = "prodNr")] public int ProductionNumber { get; set; }
        [DataMember (Name = "nodes")] public List<PdaSymbolToken> Nodes { get; set; }
        [DataMember (Name = "dot")] public int DotPosition { get; set; }
        [DataMember (Name = "origin")] public int StateOfOrigin { get; set; }
        [DataMember (Name = "states")] public List<int> States { get; set; }
        [DataMember (Name = "children")] public List<PdaRhsProduction> Children { get; set; }
        public override string ToString ()
        {
            StringBuilder sb = new StringBuilder ();
            sb.Append ($"{SymbolToken.Name} ({ProductionNumber}):");
            bool reduction = true;
            int rhsPosition = 0;
            foreach (var node in Nodes)
            {
                if (rhsPosition < States.Count)
                {
                    sb.Append ($"({States [rhsPosition]})");
                }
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
        public void Visit (Action<PdaRhsProduction, int> f, int depth)
        {
            f (this, depth);
            if (Children == null)
                return;
            foreach (var child in Children)
                child?.Visit (f, depth + 1);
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
        private int _id;
        public int Id { get; }
        public RhsProduction RhsProduction { get; }
        public int DotPosition { get; }
        public int OriginState { get; }
        public PdaRhsConfiguration Parent { get; set; }
        public List<PdaRhsConfiguration> Children { get; private set; }
        public List<int> States { get; private set; }
        public int RecursionCounter { get; set; }
        public static int RecursionCounterControl { get; set; }

        private rhslist _rhsNodes => RhsProduction.rhsNodes;
        private int _position;

        public int Size => _rhsNodes.Count;
        public bool AtEnd => DotPosition >= Size;
        public RhsNode DotNode => AtEnd ? null : _rhsNodes [DotPosition];
        public RhsNode Current => ((_position < Size) && (_position >= 0)) ? _rhsNodes [_position] : null;

        object IEnumerator.Current => Current;

        public PdaRhsConfiguration (RhsProduction rhsProduction, int dotPosition, int originState)
        {
            Id = ++_id;
            RhsProduction = rhsProduction;
            DotPosition = dotPosition;
            OriginState = originState;
            _position = -1;
            Children = new List<PdaRhsConfiguration> ();
            States = new List<int> ();
        }

        public PdaRhsConfiguration Next () => new PdaRhsConfiguration (RhsProduction, DotPosition + 1, OriginState);
        public PdaRhsConfiguration Previous () => new PdaRhsConfiguration (RhsProduction, DotPosition - 1, OriginState);

        public IEnumerator<RhsNode> GetEnumerator ()
        {
            Reset ();
            return this;
        }

        IEnumerator IEnumerable.GetEnumerator () => GetEnumerator ();

        public bool MoveNext () => ++_position < Size;

        public void Reset () => _position = -1;

        public void Dispose ()
        {
        }
        public PdaRhsProduction Convert ()
        {
            if (RecursionCounter >= RecursionCounterControl)
                return null;
            RecursionCounter = RecursionCounterControl;
            return new PdaRhsProduction ()
            {
                SymbolToken = new PdaSymbolToken ()
                {
                    Name = RhsProduction.symbolToken.name,
                    CorrectName = RhsProduction.symbolToken.correctName,
                    Declarator = RhsProduction.symbolToken.declarator,
                    Id = RhsProduction.symbolToken.id,
                },
                ProductionNumber = RhsProduction.productionNumber,
                Nodes = RhsProduction.rhsNodes.Select (rhsNode => new PdaSymbolToken ()
                {
                    Name = rhsNode.symbolToken.name,
                    CorrectName = rhsNode.symbolToken.correctName,
                    Declarator = rhsNode.symbolToken.declarator,
                    Id = rhsNode.symbolToken.id,
                }).ToList (),
                DotPosition = this.DotPosition,
                StateOfOrigin = this.OriginState,
                States = this.States.Select (state => state).ToList (),
                Children = this.Children.Select (child => child.Convert ()).ToList ()
            };
        }

        public int Visit ()
        {
            int counter = 1;
            foreach (var child in Children)
                counter += child.Visit ();
            return counter;
        }
    }

    public class PdaRhsConfigurationComparer : IComparer<PdaRhsConfiguration>
    {
        public int Compare (PdaRhsConfiguration x, PdaRhsConfiguration y) =>
            (x == null) ? ((y == null) ? 0 : -1) : (y == null) ? 1 :
            (x.Size != y.Size) ? (x.Size - y.Size) :
            (x.RhsProduction.productionNumber != y.RhsProduction.productionNumber) ?
                (x.RhsProduction.productionNumber - y.RhsProduction.productionNumber) :
                (x.OriginState != y.OriginState) ? (x.OriginState - y.OriginState) :
                x.AtEnd ? (y.AtEnd ? 0 : -1) : (y.AtEnd ? 1 : x.DotPosition - y.DotPosition);
    }

    public class PdaRhsGlobalConfigurationComparer : IComparer<PdaRhsConfiguration>
    {
        public int Compare (PdaRhsConfiguration x, PdaRhsConfiguration y) =>
            (x == null) ? ((y == null) ? 0 : -1) : (y == null) ? 1 :
            (x.Size != y.Size) ? (x.Size - y.Size) :
            (x.RhsProduction.productionNumber != y.RhsProduction.productionNumber) ?
                (x.RhsProduction.productionNumber - y.RhsProduction.productionNumber) :
                (x.OriginState - y.OriginState);
    }

    public class PdaRhsStateConfigSet : SortedSet<PdaRhsConfiguration>
    {
        public PdaRhsStateConfigSet () : base (new PdaRhsConfigurationComparer ()) { }
    }

    public class PdaStackConfigSet : Dictionary<int, PdaRhsStateConfigSet> { }
    public class PdaSnapshotConfigSet : Dictionary<int, PdaStackConfigSet> { }
}