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

namespace AnglrLibrary
{

    public class PdaRhsConfiguration : IEnumerable<RhsNode>, IEnumerator<RhsNode>
    {
        public RhsProduction RhsProduction { get; }
        private rhslist RhsNodes { get; }
        private int Size { get; }
        public int Position { get; private set; }
        public int DotPosition { get; }
        public bool AtEnd => DotPosition >= Size;
        public RhsNode DotNode => AtEnd ? null : RhsNodes [DotPosition];

        public RhsNode Current => (Position < Size) ? RhsNodes [Position] : null;

        object IEnumerator.Current => Current;

        public PdaRhsConfiguration (RhsProduction rhsProduction, int dotPosition)
        {
            RhsProduction = rhsProduction;
            RhsNodes = RhsProduction.rhsNodes;
            Size = RhsProduction.rhsNodes.Count;
            DotPosition = Math.Max (0, Math.Min (Size, dotPosition));
            Position = -1;
        }

        public PdaRhsConfiguration Next () => new PdaRhsConfiguration (RhsProduction, DotPosition + 1);
        public PdaRhsConfiguration Previous () => new PdaRhsConfiguration (RhsProduction, DotPosition - 1);

        public IEnumerator<RhsNode> GetEnumerator ()
        {
            Reset ();
            return this;
        }

        IEnumerator IEnumerable.GetEnumerator ()
        {
            return GetEnumerator ();
        }

        public bool MoveNext () => ++Position < Size;

        public void Reset () => Position = -1;

        public void Dispose ()
        {
        }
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