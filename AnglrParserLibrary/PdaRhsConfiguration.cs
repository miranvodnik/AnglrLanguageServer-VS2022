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
        public int Slot { get; set; }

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
                    sb.Append ($" ({States [rhsPosition]})");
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

        public void Display (IAnglrLogger logger, int depth)
        {
            int d = depth;
            string indent = "";
            while (d-- > 0)
                indent += '.';
            logger?.InfoLine ($"\t\t{indent}{this}");
            foreach (var child in Children)
                child.Display (logger, depth + 1);
        }
    }

    [DataContract]
    public class PdaSymbolToken
    {
        [DataMember (Name = "name")] public string Name { get; set; }
        [DataMember (Name = "synonym")] public string Synonym { get; set; }
        [DataMember (Name = "correctName")] public string CorrectName { get; set; }
        [DataMember (Name = "declarator")] public uint Declarator { get; set; }
        [DataMember (Name = "id")] public int Id { get; set; }
    }

    public class PdaRhsProductionComparerClass : IComparer<PdaRhsProduction>
    {
        public int Compare (PdaRhsProduction x, PdaRhsProduction y) =>
            (x.Slot != y.Slot) ? (x.Slot - y.Slot) :
            (x.ProductionNumber != y.ProductionNumber) ? (x.ProductionNumber - y.ProductionNumber) :
            0;
    }

    public class PdaRhsProductionSet : SortedSet<PdaRhsProduction>
    {
        public PdaRhsProductionSet () : base (new PdaRhsProductionComparerClass ()) { }
    }

    public class AsnLogger : AnglrLoggerBase
    {
        protected override void Write (AnglrLogLevel level, string message, uint flags = 0)
        {
            try
            {
                if ((flags & WriteOnlyMsg) != 0)
                    System.Diagnostics.Debug.WriteLine ($"{message}");
                else
                    System.Diagnostics.Debug.WriteLine ($"{DateTime.Now.ToString ("yyyy-MM-dd HH:mm:ss.fff")} - {level} - {message}");
            }
            catch (Exception e)
            {
            }
        }

        protected override void WriteLine (AnglrLogLevel level, string message, uint flags = 0) => Write (level, message, flags);
    }

    public class PdaStateListComparer : IComparer<int []>
    {
        public int Compare (int [] x, int [] y)
        {
            for (int i = 0; i < Math.Min (x.Length, y.Length); i++)
            {
                if (x [i] != y [i])
                    return x [i] - y [i];
            }
            return x.Length - y.Length;
        }
    }

    public class PdaWorker
    {
        public IAnglrLogger Logger { get; }
        public string GrammarFileName { get; }
        public anglrCompiler AnglrCompiler { get; private set; }
        public SyntaxTreeBase GrammarSyntaxTree { get; private set; }
        public AnglrParserStatesGenerator GrammarStatesGenerator { get; private set; }
        public int? MagicNr { get; private set; }

        public PdaWorker (string grammarFileName, IAnglrLogger logger)
        {
            Logger = logger;
            GrammarFileName = grammarFileName;
        }

        public PdaWorker (anglrCompiler anglrCompiler, IAnglrLogger logger)
        {
            Logger = logger;
            AnglrCompiler = anglrCompiler;
        }

        public List<PdaRhsProduction> [] TraversePDA (int [] stateStack, int depth, PdaRhsProductionSet stateCfgSet)
        {
            if (depth >= stateStack.Length)
                return null;
            List<PdaRhsProduction> [] cfgSet = TraversePDA (stateStack, depth + 1, stateCfgSet);

            int stateNr = stateStack [depth];
            RhsState rhsState = GrammarStatesGenerator.GetRhsState (stateNr);

            if (cfgSet == null)
            {
                cfgSet = new List<PdaRhsProduction> [depth];
                for (int index = 0; index < depth; ++index)
                    cfgSet [index] = new List<PdaRhsProduction> ();
                foreach (var cfg in rhsState.m_core)
                {
                    RhsConfiguration rhsConfiguration = cfg.Value;
                    rhsenumerator rhsEnumerator = rhsConfiguration.rhsIterator;
                    RhsProduction rhsProduction = rhsConfiguration.rhsProduction;
                    int position = rhsEnumerator.position;
                    PdaRhsProduction pdaRhsConfiguration = CreatePdaRhsProduction (stateStack, depth, position, rhsProduction);
                    if (stateCfgSet.Add (pdaRhsConfiguration))
                    {
                        cfgSet [depth - position].Add (pdaRhsConfiguration);
                        pdaRhsConfiguration.States = stateStack.Select (state => state).Where ((state, index) => (index >= depth - position) && (index <= depth)).ToList ();
                    }
                }
                return cfgSet;
            }

            List<PdaRhsProduction> cfgList = cfgSet [depth];
            if (cfgList.Count <= 0)
                return cfgSet;

            foreach (var cfg in cfgList.ToArray ())
            {
                if (ConnectionToCore (cfg))
                    ;
            }

            bool ConnectionToCore (PdaRhsProduction production)
            {
                int counter = 0;
                PdaSymbolToken syntaxRuleName = production.SymbolToken;
                foreach (var coreCfg in rhsState.m_core)
                {
                    RhsConfiguration rhsConfiguration = coreCfg.Value;
                    rhsenumerator iterator = rhsConfiguration.rhsIterator;
                    if (iterator.atEnd)
                        continue;
                    RhsNode rhsNode = iterator.currentRhsNode;
                    if (syntaxRuleName.Id != rhsNode.symbolToken.id)
                        continue;
                    RhsProduction rhsProduction = rhsConfiguration.rhsProduction;
                    int position = iterator.position;
                    PdaRhsProduction pdaRhsConfiguration = CreatePdaRhsProduction (stateStack, depth, position, rhsProduction);
                    if (stateCfgSet.Add (pdaRhsConfiguration))
                    {
                        cfgSet [depth - position].Add (pdaRhsConfiguration);
                        pdaRhsConfiguration.States = stateStack.Select (state => state).Where ((state, index) => (index >= depth - position) && (index <= depth)).ToList ();
                        pdaRhsConfiguration.Children.Add (production);
                    }
                    counter++;
                }
                if (counter > 0)
                    return true;
                foreach (var closure in rhsState.m_closure)
                {
                    RhsClosureElt rhsClosureElt = closure.Value;
                    RhsProductionNode rhsProductionNode = rhsClosureElt.rhsProductionNode;
                    foreach (var rhsProduction in rhsProductionNode.Productions)
                    {
                        rhslist rhsNodes = rhsProduction.rhsNodes;
                        if (rhsNodes.Count <= 0)
                            continue;
                        RhsNode rhsNode = rhsNodes [0];
                        if (rhsNode.symbolToken.id != syntaxRuleName.Id)
                            continue;
                        bool added = false;
                        PdaRhsProduction clsCfg = CreatePdaRhsProduction (stateStack, depth, 0, rhsProduction);
                        if (stateCfgSet.GetViewBetween (clsCfg, clsCfg).Count <= 0)
                        {
                            stateCfgSet.Add (clsCfg);
                            if (!ConnectionToCore (clsCfg))
                                continue;
                            added = true;
                        }
                        if (added)
                        {
                            cfgSet [depth].Add (clsCfg);
                            clsCfg.States = stateStack.Select (state => state).Where ((state, index) => (index >= depth) && (index <= depth)).ToList ();
                            clsCfg.Children.Add (production);
                        }
                        ++counter;
                    }
                }
                return counter > 0;
            }

            return cfgSet;
        }

        public PdaRhsProduction GetTopProduction (List<PdaRhsProduction> [] cfgSet)
        {
            if (cfgSet == null)
                return null;
            if (cfgSet.Length <= 0)
                return null;
            List<PdaRhsProduction> cfgList = cfgSet [0];
            foreach (var cfg in cfgList)
            {
                if (cfg.SymbolToken.Name == "$start")
                    return cfg;
            }
            return null;
        }

        private static PdaRhsProduction CreatePdaRhsProduction (int [] stateStack, int index, int position, RhsProduction rhsProduction)
        {
            SymbolToken productionNodeName = rhsProduction.symbolToken;
            return new PdaRhsProduction ()
            {
                SymbolToken = new PdaSymbolToken ()
                {
                    Name = productionNodeName.name,
                    CorrectName = productionNodeName.correctName,
                    Declarator = productionNodeName.declarator,
                    Id = productionNodeName.id,
                },
                ProductionNumber = rhsProduction.productionNumber,
                Nodes = rhsProduction.rhsNodes.Select (rhsNode => new PdaSymbolToken ()
                {
                    Name = rhsNode.symbolToken.name,
                    CorrectName = rhsNode.symbolToken.correctName,
                    Declarator = rhsNode.symbolToken.declarator,
                    Id = rhsNode.symbolToken.id,
                }).ToList (),
                DotPosition = position,
                StateOfOrigin = stateStack [index - position],
                Slot = index - position,
                States = stateStack.SkipWhile ((_, i) => i < index - position).ToList (),
                Children = new List<PdaRhsProduction> ()
            };
        }

        public void AnalyzeParserPDAStacks (stackset stackSet)
        {
            Logger?.InfoLine ($"*** DISPLAY PDA ***");
            foreach (var stack in stackSet)
            {
                intstack intstack = stack.stateStack;
                int [] stateStack = intstack.ToArray ().Take (intstack.stackDepth).ToArray ();
                PdaRhsProductionSet prodSet;
                List<PdaRhsProduction> [] cfgSet = TraversePDA (stateStack, 0, prodSet = new PdaRhsProductionSet ());
                Logger?.InfoLine ($"*** PDA {stack.stackCounter} ***");
                foreach (var cfg in cfgSet [0])
                {
                    if (cfg.SymbolToken.Name == "$start")
                        cfg.Display (Logger, 0);
                }
            }
        }

        public void InvokeAnglrCompiler ()
        {
            if (GrammarFileName != null)
            {
                AnglrCompiler = new anglrCompiler (null, Logger)
                {
                    Debug = false,
                    ParseTree = true,
                    Loop = true,
                    Precedence = false,
                    Iterators = true
                };
                AnglrCompiler.Error_Event += (int lineno, int column, int token, string tokenString) =>
                {
                    return true;
                };

                int res = AnglrCompiler.Parse (GrammarFileName, AnglrDeclarations.tokens._anglr_file_terminal_, new object [] { Path.GetFileNameWithoutExtension (GrammarFileName), "File Name", GrammarFileName });
                if (res != 0)
                    return;
            }
            if (AnglrCompiler != null)
            {
                GrammarSyntaxTree = null;
                foreach (SyntaxTreeBase node in AnglrCompiler.parseList)
                {
                    if (node == null)
                        continue;
                    GrammarSyntaxTree = node;
                }
                if (GrammarSyntaxTree == null)
                    return;
                GrammarStatesGenerator = new AnglrParserStatesGenerator (AnglrCompiler);
                GrammarStatesGenerator?.GenerateParserStates ();
                MagicNr = GrammarStatesGenerator?.magicNr;
            }
        }
    }
}