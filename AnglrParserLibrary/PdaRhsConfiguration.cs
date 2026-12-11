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
        [DataMember (Name = "reachable")] public bool Reachable { get; set; }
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
        public int OriginState { get; }
        public PdaRhsConfiguration Parent { get; set; }
        public List<PdaRhsConfiguration> Children { get; private set; }
        public List<int> States { get; set; }

        private rhslist _rhsNodes => RhsProduction.rhsNodes;
        private int _position;

        public int Size => _rhsNodes.Count;
        public bool AtEnd => DotPosition >= Size;
        public RhsNode DotNode => AtEnd ? null : _rhsNodes [DotPosition];
        public RhsNode Current => (_position < Size) ? _rhsNodes [_position] : null;

        object IEnumerator.Current => Current;

        public bool Reachable { get; set; }
        public bool LastState { get; set; }
        public int RecursionCounter { get; set; }
        public static int RecursionCounterControl { get; set; }
        public PdaRhsConfiguration (RhsProduction rhsProduction, int dotPosition, int originState)
        {
            RhsProduction = rhsProduction;
            DotPosition = dotPosition;
            OriginState = originState;
            _position = -1;
            Children = new List<PdaRhsConfiguration> ();
            States = new List<int> ();
        }

        public PdaRhsConfiguration Next ()
        {
            PdaRhsConfiguration configuration = new PdaRhsConfiguration (RhsProduction, DotPosition + 1, OriginState);
            configuration.States = States.Select (x => x).ToList ();
            return configuration;
        }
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
            if (!Reachable)
                return null;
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
                Reachable = this.Reachable,
                States = this.States.Select (x => x).ToList (),
                Children = this.Children.Select (child => child.Convert ()).Where (child => child != null).ToList ()
            };
        }
        public override string ToString ()
        {
            StringBuilder sb = new StringBuilder ();
            sb.Append ($"{RhsProduction.symbolToken.name} ({RhsProduction.productionNumber}):");
            bool reduction = true;
            int rhsPosition = 0;
            foreach (var node in _rhsNodes)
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
                sb.Append ($" {node.symbolToken.name}");
            }
            if (reduction)
            {
                sb.Append ($" .");
                reduction = false;
            }
            return sb.ToString ();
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

        public PdaStackConfigSet GetPdaStackSnapshot (int [] stateStack)
        {
            PdaStackConfigSet configSets = new PdaStackConfigSet ();

            int stackDepth = stateStack.Length;

            var rhsStates = stateStack.Select (state => GrammarStatesGenerator.GetRhsState (state)).ToList ();
            rhsStates.Add (null);

            // *** COLLECT ***
            for (int i = 0; i < stackDepth; ++i)
            {
                int stateNr = stateStack [i];
                PdaRhsStateConfigSet transitions = new PdaRhsStateConfigSet ();
                configSets [i] = transitions;
                RhsState rhsState = rhsStates [i];
                rhscfgset core = rhsState.m_core;
                closurelist closure = rhsState.m_closure;

                foreach (var element in core.Values)
                {
                    RhsProduction production = element.rhsProduction;
                    PdaRhsConfiguration configuration = new PdaRhsConfiguration (production, element.rhsIterator.position, stateStack [i - element.rhsIterator.position]);
                    transitions.Add (configuration);
                    for (int j = i - element.rhsIterator.position; j <= i; ++j)
                        configuration.States.Add (stateStack [j]);
                }
                foreach (var element in closure.Values)
                {
                    RhsProductionNode productionNode = element.rhsProductionNode;
                    foreach (var production in productionNode.Productions)
                    {
                        PdaRhsConfiguration configuration = new PdaRhsConfiguration (production, 0, stateNr);
                        transitions.Add (configuration);
                        configuration.States.Add (stateNr);
                    }
                }
            }

            // *** CONNECT ***
            int index = stackDepth;
            bool lastState = true;
            while (--index > 0)
            {
                int currentStateNr = stateStack [index];
                int previousStateNr = stateStack [index - 1];
                PdaRhsStateConfigSet currentSet = configSets [index];
                PdaRhsStateConfigSet previousSet = configSets [index - 1];
                foreach (var configuration in currentSet)
                {
                    configuration.LastState = lastState;
                    PdaRhsConfiguration previousConfig = configuration.Previous ();
                    SortedSet<PdaRhsConfiguration> resultSet = previousSet.GetViewBetween (previousConfig, previousConfig);
                    if (resultSet.Count <= 0)
                        continue;
                    resultSet.First ().Children.Add (configuration);
                }
                lastState = false;
                List<PdaRhsConfiguration> previousList = previousSet.Select (x => x).ToList ();
                foreach (var configuration in previousList)
                {
                    if (configuration.DotPosition > 0)
                        continue;
                    SymbolToken symbolToken = configuration.RhsProduction.symbolToken;
                    foreach (var previousConfig in previousSet)
                    {
                        if (previousConfig.AtEnd)
                            continue;
                        if (previousConfig.DotNode.symbolToken.id != symbolToken.id)
                            continue;
                        previousConfig.Children.Add (configuration);
                    }
                }
            }

            {
                PdaRhsStateConfigSet transitions = configSets [0];
                foreach (var transition in transitions)
                {
                    if (transition.RhsProduction.symbolToken.index != 0)
                        continue;
                    ++PdaRhsConfiguration.RecursionCounterControl;
                    CheckConfiguration (transition);
                }
            }

            return configSets;
        }

        public bool CheckConfiguration (PdaRhsConfiguration configuration)
        {
            bool success = false;
            if (configuration.RecursionCounter >= PdaRhsConfiguration.RecursionCounterControl)
                return configuration.Reachable;
            configuration.RecursionCounter = PdaRhsConfiguration.RecursionCounterControl;
            if (configuration.Children == null)
                return configuration.Reachable = configuration.LastState;
            success = configuration.LastState;
            foreach (var child in configuration.Children)
                success = success || CheckConfiguration (child);
            return configuration.Reachable = success;
        }

        public void VisitChildren (PdaRhsConfiguration configuration, int depth)
        {
            if (configuration.RecursionCounter >= PdaRhsConfiguration.RecursionCounterControl)
                return;
            configuration.RecursionCounter = PdaRhsConfiguration.RecursionCounterControl;
            DisplayPdaTransition (configuration, depth);
            foreach (var child in configuration.Children)
                VisitChildren (child, depth + 1);
        }

        public List<PdaRhsProduction> GetRootPdaProductions (PdaSnapshotConfigSet cfgset)
        {
            List<PdaRhsProduction> productions = new List<PdaRhsProduction> ();
            Logger.InfoLine ($"*** VISIT ALL CHILDREN - START***");
            foreach (var pdaSet in cfgset)
            {
                Logger.InfoLine ($"PDA {pdaSet.Key}");
                foreach (var stateCfg in pdaSet.Value)
                {
                    foreach (var cfg in stateCfg.Value)
                    {
                        if (cfg.RhsProduction.symbolToken.index != 0)
                            continue;
                        if (false) VisitChildren (cfg, 0);
                        ++PdaRhsConfiguration.RecursionCounterControl;
                        productions.Add (cfg.Convert ());
                    }
                    break;
                }
            }
            Logger.InfoLine ($"*** VISIT ALL CHILDREN - END***");
            return productions;
        }

        public PdaRhsProduction GetRootPdaProductions (PdaStackConfigSet cfgset)
        {
            foreach (var stateCfg in cfgset)
            {
                foreach (var cfg in stateCfg.Value)
                {
                    if (cfg.RhsProduction.symbolToken.index != 0)
                        continue;
                    if (false) VisitChildren (cfg, 0);
                    ++PdaRhsConfiguration.RecursionCounterControl;
                    return cfg.Convert ();
                }
                break;
            }
            Logger.InfoLine ($"*** VISIT ALL CHILDREN - END***");
            return null;
        }

        public List<PdaRhsProduction> AnalyzeParserPDAStacks (stackset stackSet)
        {
            PdaSnapshotConfigSet pdaSnapshot = new PdaSnapshotConfigSet ();
            foreach (var stack in stackSet)
            {
                pdaSnapshot [stack.stackCounter] = /*GrammarStatesGenerator.*/GetPdaStackSnapshot
                        (stack.stateStack.ToArray ().Take (stack.stateStack.stackDepth).ToArray ());
            }

            return GetRootPdaProductions (pdaSnapshot);
        }

        public void DisplayPdaSnapshot (PdaSnapshotConfigSet pdaSnapshot)
        {
            foreach (var pda in pdaSnapshot)
            {
                PdaStackConfigSet cfgset = pda.Value;
                Logger?.InfoLine ($"PDA stack {pda.Key}");
                DisplayPdaStackSnapshot (pda);
            }
        }

        public void DisplayPdaStackSnapshot (KeyValuePair<int, PdaStackConfigSet> pda)
        {
            foreach (var stateInfo in pda.Value)
            {
                Logger?.InfoLine ($"\tstate {stateInfo.Key}");
                PdaRhsStateConfigSet stateCfgSet = stateInfo.Value;
                DisplayPdaStateSnapshot (stateCfgSet);
            }
        }

        public void DisplayPdaStateSnapshot (PdaRhsStateConfigSet stateCfgSet)
        {
            foreach (var transition in stateCfgSet)
            {
                int rhsPosition = transition.DotPosition;
                DisplayPdaTransition (transition, rhsPosition);
            }
        }

        public void DisplayPdaTransition (PdaRhsConfiguration transition, int depth)
        {
            string indent = "";
            while (depth-- > 0)
                indent += ' ';
            Logger?.InfoLine ($"\t\t{indent}{transition}");
        }

        public void DisplayPdaProduction (PdaRhsProduction transition, int depth)
        {
            if ((transition == null) || !transition.Reachable)
                return;
            int d = depth;
            string indent = "";
            while (d-- > 0)
                indent += '.';
            Logger?.InfoLine ($"\t\t{indent}{transition}");
            if (transition.Children == null)
                return;
            foreach (var child in transition.Children)
                DisplayPdaProduction (child, depth + 1);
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